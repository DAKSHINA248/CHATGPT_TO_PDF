/**
 * chat2pdf — background service worker.
 *
 * Owns the pieces every surface needs but no single page should wait for:
 *  - context menus (right-click a provider chat → chat2pdf → Convert to PDF)
 *  - the `Alt+Shift+P` keyboard command
 *  - the `CHAT2PDF_OPEN_CONVERTER` message from the on-page button / action
 */

import { PROVIDERS } from "./lib/constants.js";
import { looksShareable, validateShareLink } from "./lib/providers.js";

const CONVERTER_PAGE = "converter.html";

function converterUrl({ url = "", autostart = true } = {}) {
  const params = new URLSearchParams();
  if (url) params.set("url", url);
  if (autostart) params.set("autostart", "1");
  const suffix = params.toString();
  return `${chrome.runtime.getURL(`${CONVERTER_PAGE}${suffix ? `?${suffix}` : ""}`)}`;
}

async function openConverter({ url = "" } = {}) {
  const tab = await chrome.tabs.create({
    url: converterUrl({ url }),
  });
  return tab;
}

async function openForUrl(url) {
  const check = validateShareLink(url);
  const tab = await openConverter({ url: check.ok ? check.url : url });
  return { ok: check.ok, tabId: tab?.id, error: check.ok ? "" : check.error };
}

/* ------------------------------------------------------------------ */
/* Context menus                                                       */
/* ------------------------------------------------------------------ */

const PROVIDER_HOST_PATTERNS = [
  "https://chatgpt.com/*",
  "https://chat.openai.com/*",
  "https://openai.com/*",
  "https://gemini.google.com/*",
  "https://share.gemini.google/*",
  "https://grok.com/*",
];

function registerContextMenus() {
  chrome.contextMenus.removeAll().catch?.(() => {});

  chrome.contextMenus.create({
    id: "chat2pdf.root",
    title: "chat2pdf",
    contexts: ["page"],
    documentUrlPatterns: PROVIDER_HOST_PATTERNS,
  });

  for (const provider of PROVIDERS) {
    const patterns = provider.hosts.flatMap((host) => [
      `https://${host}/*`,
      `https://*.${host}/*`,
    ]);
    chrome.contextMenus.create({
      id: `chat2pdf.convert.${provider.id}`,
      parentId: "chat2pdf.root",
      title: `Convert to PDF`,
      contexts: ["page"],
      documentUrlPatterns: patterns,
    });
  }
}

chrome.contextMenus.onClicked.addListener(async (info, tab) => {
  const url = info.linkUrl || tab?.url || "";
  const result = await openForUrl(url);

  if (result.ok) {
    // The converter was already opened with the validated link.
    return;
  }

  // Unsupported / private link — open the converter so it can surface the error.
  await openConverter({ url });
});

/* ------------------------------------------------------------------ */
/* Messages (content script floating button, toolbar fallbacks)        */
/* ------------------------------------------------------------------ */

chrome.runtime.onMessage.addListener((message, _sender, sendResponse) => {
  if (!message || message.type !== "CHAT2PDF_OPEN_CONVERTER") {
    return false;
  }

  void (async () => {
    const url = String(message.url || "");
    const check = looksShareable(url);

    if (!check.ok) {
      sendResponse({ ok: false, error: check.error });
      return;
    }

    const tab = await openConverter({ url: check.url });
    sendResponse({ ok: true, tabId: tab?.id, url: check.url, provider: check.provider.id });
  })();

  // Async response — keep the message channel open.
  return true;
});

/* ------------------------------------------------------------------ */
/* Keyboard command                                                    */
/* ------------------------------------------------------------------ */

chrome.commands.onCommand.addListener((command) => {
  if (command !== "open-converter") return;

  void (async () => {
    const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
    const check = looksShareable(tab?.url || "");

    const created = await openConverter({ url: check.ok ? check.url : "" });
    void created;
  })();
});
/* ------------------------------------------------------------------ */
/* Startup                                                             */
/* ------------------------------------------------------------------ */

chrome.runtime.onInstalled.addListener(() => {
  void registerContextMenus();
});

void registerContextMenus();
