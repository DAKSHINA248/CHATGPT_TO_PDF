import { providerById } from "./lib/constants.js";
import { addRecent, clearRecents, getRecents, getSettings, onSettingsChanged, removeRecent, saveSettings } from "./lib/storage.js";
import { applyTheme } from "./lib/theme.js";
import { detectProvider, looksShareable, validateShareLink } from "./lib/providers.js";
import { defaultFileName, formatBytes, formatRelative, sanitizeFileName, truncate } from "./lib/format.js";
import { Converter } from "./lib/convert.js";
import { showInFolder } from "./lib/download.js";
import {
  $,
  debounce,
  messageCountLabel,
  setButtonBusy,
  setHidden,
  showToast,
} from "./lib/ui.js";

const el = {
  apiStatus: $("#apiStatus"),
  apiStatusText: $("#apiStatusText"),
  apiNotice: $("#apiNotice"),
  apiNoticeText: $("#apiNoticeText"),
  apiRetryBtn: $("#apiRetryBtn"),
  apiSettingsBtn: $("#apiSettingsBtn"),

  detectedBanner: $("#detectedBanner"),
  detectedText: $("#detectedText"),
  detectedProvider: $("#detectedProvider"),
  detectedProviderGlyph: $("#detectedProvider .provider-glyph"),
  detectedProviderName: $("#detectedProvider .provider-name"),

  form: $("#convertForm"),
  linkInput: $("#linkInput"),
  linkHint: $("#linkHint"),
  nameInput: $("#nameInput"),
  nameCounter: $("#nameCounter"),
  notesInput: $("#notesInput"),
  notesDetails: $("#notesDetails"),
  previewBtn: $("#previewBtn"),
  generateBtn: $("#generateBtn"),
  runHint: $("#runHint"),

  progressCard: $("#progressCard"),
  progressLabel: $("#progressLabel"),
  progressPct: $("#progressPct"),
  progressFill: $("#progressFill"),
  progressSub: $("#progressSub"),

  errorCard: $("#errorCard"),
  errorText: $("#errorText"),
  errorHint: $("#errorHint"),
  dismissErrorBtn: $("#dismissErrorBtn"),
  retryBtn: $("#retryBtn"),
  errorSettingsBtn: $("#errorSettingsBtn"),

  previewCard: $("#previewCard"),
  previewTitle: $("#previewTitle"),
  previewCount: $("#previewCount"),
  previewList: $("#previewList"),

  resultCard: $("#resultCard"),
  resultKicker: $("#resultKicker"),
  resultName: $("#resultName"),
  resultMeta: $("#resultMeta"),
  downloadBtn: $("#downloadBtn"),
  showFolderBtn: $("#showFolderBtn"),
  convertAnotherBtn: $("#convertAnotherBtn"),

  recentsList: $("#recentsList"),
  recentsEmpty: $("#recentsEmpty"),
  clearRecentsBtn: $("#clearRecentsBtn"),

  themeBtn: $("#themeBtn"),
  settingsBtn: $("#settingsBtn"),
  brandLink: $(".topbar .brand"),
  openConverterBtn: $("#openConverterBtn"),
  apiDocsLink: $("#apiDocsLink"),
  toast: $("#toast"),
};

const state = {
  settings: null,
  converter: null,
  link: "",
  provider: null,
  messages: null,
  messagesLink: "",
  chatName: "",
  busy: false,
  autoPreviewedLink: "",
  previewSeq: 0,
  progress: 0,
  progressTimer: null,
  stageTimers: [],
  result: null,
  downloadId: null,
  lastAutoName: "",
  clearArmed: false,
  clearTimer: null,
};

init().catch((error) => {
  console.error("chat2pdf popup failed to start", error);
  toast("Something went wrong while starting the extension.", "error", 6000);
});

async function init() {
  state.settings = await getSettings();
  applyTheme(state.settings.theme);
  state.converter = new Converter(state.settings);
  updateDocsLink();
  renderNameCounter();
  bindEvents();

  renderRecents(await getRecents());

  await Promise.all([checkHealth(), detectActiveTab()]);
  maybeAutoPreview();
}

/* ------------------------------------------------------------------ */
/* Events                                                              */
/* ------------------------------------------------------------------ */

function bindEvents() {
  el.form.addEventListener("submit", (event) => {
    event.preventDefault();
    generate();
  });

  el.linkInput.addEventListener("input", debounce(onLinkInput, 420));
  el.nameInput.addEventListener("input", renderNameCounter);

  el.previewBtn.addEventListener("click", () => runPreview({ silent: false }));

  el.themeBtn.addEventListener("click", toggleTheme);
  el.settingsBtn.addEventListener("click", openSettings);
  el.apiSettingsBtn.addEventListener("click", openSettings);
  el.errorSettingsBtn.addEventListener("click", openSettings);
  el.apiRetryBtn.addEventListener("click", async () => {
    state.autoPreviewedLink = "";
    await checkHealth();
    maybeAutoPreview();
  });

  el.dismissErrorBtn.addEventListener("click", hideError);
  el.retryBtn.addEventListener("click", generate);
  el.downloadBtn.addEventListener("click", downloadResult);
  el.showFolderBtn.addEventListener("click", () => showInFolder(state.downloadId));
  el.convertAnotherBtn.addEventListener("click", resetForm);
  el.clearRecentsBtn.addEventListener("click", onClearRecents);

  el.openConverterBtn.addEventListener("click", () => openConverterPage(state.link || el.linkInput.value.trim()));
  el.brandLink.addEventListener("click", (event) => {
    event.preventDefault();
    openConverterPage(state.link || el.linkInput.value.trim());
  });

  onSettingsChanged((settings) => {
    const previousBaseUrl = state.converter.api.baseUrl;
    state.settings = settings;
    state.converter.updateSettings(settings);
    applyTheme(settings.theme);
    updateDocsLink();
    if (previousBaseUrl !== state.converter.api.baseUrl) {
      state.autoPreviewedLink = "";
      checkHealth();
    }
  });
}

/* ------------------------------------------------------------------ */
/* API status                                                          */
/* ------------------------------------------------------------------ */

function updateApiStatus(stateName, label) {
  el.apiStatus.dataset.state = stateName;
  el.apiStatusText.textContent = label;
}

async function checkHealth() {
  updateApiStatus("checking", "checking");
  const health = await state.converter.health();
  const baseUrl = state.converter.api.baseUrl;

  if (!health.reachable) {
    updateApiStatus("offline", "offline");
    el.apiNoticeText.textContent = `Nothing answered at ${baseUrl}. Start the backend or change the URL in settings.`;
    setHidden(el.apiNotice, false);
    el.apiStatus.title = `${baseUrl} — unreachable`;
    return;
  }

  if (!health.ok) {
    updateApiStatus("degraded", "api up");
    el.apiNoticeText.textContent =
      health.status === 503
        ? "The API is running but its database is unavailable."
        : `The API answered HTTP ${health.status}.`;
    setHidden(el.apiNotice, false);
    el.apiStatus.title = `${baseUrl} — HTTP ${health.status} in ${health.ms} ms`;
    return;
  }

  updateApiStatus("online", "online");
  setHidden(el.apiNotice, true);
  el.apiStatus.title = `${baseUrl} — healthy in ${health.ms} ms`;
}

function updateDocsLink() {
  el.apiDocsLink.href = `${state.converter.api.baseUrl}/swagger`;
}

/* ------------------------------------------------------------------ */
/* Active tab detection                                                */
/* ------------------------------------------------------------------ */

async function detectActiveTab() {
  let tab;
  try {
    [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  } catch {
    return;
  }

  const url = tab?.url || "";
  if (!url) return;

  const share = looksShareable(url);
  if (share.ok) {
    prefill(share.url, share.provider, true);
    return;
  }

  const provider = detectProvider(url);
  if (provider) {
    setLinkHint(`This ${provider.label} page isn't a public share link. Use Share, then paste the link here.`, "");
  }
}

function prefill(url, provider, fromTab) {
  el.linkInput.value = url;
  state.link = url;
  state.provider = provider;
  showProvider(provider);
  el.detectedText.textContent = fromTab ? "Detected from this tab" : `Detected ${provider.label} share link`;
  setHidden(el.detectedBanner, false);
  setLinkHint(`Ready to export this ${provider.label} conversation.`, "ok");
  el.linkInput.classList.remove("is-invalid");

  if (!el.nameInput.value.trim()) {
    const name = defaultFileName(provider);
    el.nameInput.value = name;
    state.lastAutoName = name;
  }
  renderNameCounter();
}

/* ------------------------------------------------------------------ */
/* Link + provider state                                               */
/* ------------------------------------------------------------------ */

function onLinkInput() {
  const raw = el.linkInput.value.trim();

  if (!raw) {
    state.link = "";
    state.provider = null;
    state.autoPreviewedLink = "";
    setProvider(null);
    setHidden(el.detectedBanner, true);
    setLinkHint("Paste a public share link from ChatGPT, Gemini or Grok.", "");
    el.linkInput.classList.remove("is-invalid");
    clearPreview();
    hideError();
    return;
  }

  const result = validateShareLink(raw);

  if (!result.ok) {
    setProvider(null);
    setHidden(el.detectedBanner, true);
    clearPreview();
    if (raw.length >= 12) {
      setLinkHint(result.error, "error");
      el.linkInput.classList.add("is-invalid");
    } else {
      setLinkHint("Paste a public share link from ChatGPT, Gemini or Grok.", "");
      el.linkInput.classList.remove("is-invalid");
    }
    return;
  }

  el.linkInput.classList.remove("is-invalid");
  state.provider = result.provider;
  setProvider(result.provider);
  el.detectedText.textContent = `Detected ${result.provider.label} share link`;
  setHidden(el.detectedBanner, false);
  setLinkHint(`Ready to export this ${result.provider.label} conversation.`, "ok");

  if (state.link !== result.url) {
    state.link = result.url;
    state.messages = null;
    state.messagesLink = "";
    state.chatName = "";
    state.autoPreviewedLink = "";
    clearPreview();
    hideError();
    hideResult();
  }

  if (state.settings.autoName && isAutoNameField()) {
    const name = defaultFileName(result.provider);
    el.nameInput.value = name;
    state.lastAutoName = name;
    renderNameCounter();
  }

  maybeAutoPreview();
}

function showProvider(provider) {
  if (!provider) {
    setProvider(null);
    return;
  }
  el.detectedProvider.hidden = false;
  el.detectedProvider.className = `provider-chip provider-${provider.id}`;
  el.detectedProviderGlyph.textContent = provider.glyph;
  el.detectedProviderName.textContent = provider.label;
}

function setProvider(provider) {
  state.provider = provider;
  if (!provider) {
    el.detectedProvider.hidden = true;
    el.detectedProvider.className = "provider-chip";
    el.detectedProviderGlyph.textContent = "";
    el.detectedProviderName.textContent = "";
    return;
  }
  showProvider(provider);
}

function setLinkHint(text, tone = "") {
  el.linkHint.textContent = text;
  el.linkHint.classList.toggle("is-error", tone === "error");
  el.linkHint.classList.toggle("is-ok", tone === "ok");
}

function isAutoNameField() {
  const value = el.nameInput.value.trim();
  return !value || value === state.lastAutoName;
}

function renderNameCounter() {
  el.nameCounter.textContent = `${el.nameInput.value.length}/100`;
}

/* ------------------------------------------------------------------ */
/* Preview                                                             */
/* ------------------------------------------------------------------ */

function maybeAutoPreview() {
  if (!state.settings?.autoName || state.busy) return;

  const raw = el.linkInput.value.trim();
  const result = looksShareable(raw);
  if (!result.ok) return;
  if (state.autoPreviewedLink === result.url) return;

  state.autoPreviewedLink = result.url;
  runPreview({ silent: true });
}

async function runPreview({ silent }) {
  if (state.busy) return;

  const raw = el.linkInput.value.trim();
  const check = silent ? looksShareable(raw) : validateShareLink(raw);

  if (!check.ok) {
    if (!silent) {
      setLinkHint(check.error, "error");
      el.linkInput.focus();
    }
    return;
  }

  if (!silent && state.messagesLink === check.url && state.messages?.length) {
    renderPreview();
    return;
  }

  if (!silent) setButtonBusy(el.previewBtn, true, "Loading…");

  const seq = ++state.previewSeq;

  try {
    const data = await state.converter.preview(check.url);
    if (seq !== state.previewSeq) return;
    if (el.linkInput.value.trim() !== raw) return;

    if (!data.messages.length) {
      throw new Error("No messages were found in that conversation.");
    }

    state.link = check.url;
    state.provider = check.provider;
    state.messages = data.messages;
    state.messagesLink = check.url;
    state.chatName = data.chatName || "";

    renderPreview();
    setLinkHint(`Ready to export this ${check.provider.label} conversation.`, "ok");

    if (data.chatName && state.settings.autoName && isAutoNameField()) {
      const name = sanitizeFileName(data.chatName) || defaultFileName(check.provider);
      el.nameInput.value = name;
      state.lastAutoName = name;
      renderNameCounter();
    }

    if (!silent) toast(`Loaded ${messageCountLabel(data.messages.length)}`, "success");
  } catch (error) {
    if (seq !== state.previewSeq) return;
    if (!silent) {
      showError(error);
    } else {
      setLinkHint("Couldn't preload the conversation — Generate will try again.", "");
    }
  } finally {
    if (!silent && !state.busy) setButtonBusy(el.previewBtn, false);
  }
}

function renderPreview() {
  const messages = state.messages || [];
  el.previewList.replaceChildren();
  el.previewCount.textContent = messageCountLabel(messages.length);
  el.previewTitle.textContent = state.chatName
    ? truncate(state.chatName, 42)
    : `${state.provider?.label || "Conversation"} preview`;

  for (const message of messages) {
    const role = String(message.sender || "").toLowerCase() === "user" ? "user" : "assistant";

    const item = document.createElement("div");
    item.className = "msg";
    item.dataset.role = role;

    const head = document.createElement("div");
    head.className = "msg-head";

    const author = document.createElement("span");
    author.className = "msg-author";
    author.textContent = role === "user" ? "You" : state.provider?.label || "Assistant";

    const time = document.createElement("span");
    time.className = "msg-time";
    time.textContent = message.timestamp ? formatRelative(message.timestamp) : "";

    head.append(author, time);

    const text = document.createElement("p");
    text.className = "msg-text";
    text.textContent = message.content;

    item.append(head, text);
    el.previewList.append(item);
  }

  setHidden(el.previewCard, false);
}

function clearPreview() {
  state.messages = null;
  state.messagesLink = "";
  state.chatName = "";
  el.previewList.replaceChildren();
  el.previewCount.textContent = "0 messages";
  setHidden(el.previewCard, true);
}

/* ------------------------------------------------------------------ */
/* Generate                                                            */
/* ------------------------------------------------------------------ */

async function generate() {
  if (state.busy) return;

  hideError();
  hideResult();

  const raw = el.linkInput.value.trim();
  const check = validateShareLink(raw);

  if (!check.ok) {
    setLinkHint(check.error, "error");
    el.linkInput.classList.add("is-invalid");
    el.linkInput.focus();
    return;
  }

  el.linkInput.classList.remove("is-invalid");
  state.link = check.url;
  state.provider = check.provider;
  showProvider(check.provider);

  const name = sanitizeFileName(el.nameInput.value) || defaultFileName(check.provider);
  el.nameInput.value = name;
  renderNameCounter();

  const notes = el.notesInput.value.trim();
  const messages = state.messagesLink === check.url ? state.messages : null;

  // Any preview still in flight must not overwrite the state while generating.
  state.previewSeq += 1;

  state.busy = true;
  setBusy(true);
  startProgress();

  try {
    if (!messages) {
      setStage("Contacting the API…", "Sending the share link — Chromium will extract every turn.", 8);
    }

    const result = await state.converter.generate({
      link: check.url,
      pdfName: name,
      userNotes: notes,
      messages,
    });

    state.result = result;

    setStage("Downloading the PDF…", "Fetching the rendered file from the API.", 90);

    let saved = null;
    if (state.settings.autoDownload) {
      saved = await state.converter.save(result);
      state.downloadId = saved.downloadId;
    }

    stopProgress();
    setProgress(100, "Done", "Your PDF is ready.");

    await recordRecent(result, check.provider.id);
    showResult(result, saved);

    toast(
      saved ? "PDF saved to your Downloads folder." : "PDF ready — download it below.",
      "success",
    );
  } catch (error) {
    stopProgress();
    showError(error);
    toast(error?.message || "Conversion failed.", "error", 6000);
  } finally {
    state.busy = false;
    setBusy(false);
  }
}

function setBusy(busy) {
  setButtonBusy(el.generateBtn, busy, "Converting…");
  el.previewBtn.disabled = busy;
  el.linkInput.readOnly = busy;
  el.nameInput.readOnly = busy;
  el.notesInput.disabled = busy;
  el.form.setAttribute("aria-busy", String(busy));
  setHidden(el.runHint, !busy);
}

/* ------------------------------------------------------------------ */
/* Progress                                                            */
/* ------------------------------------------------------------------ */

function startProgress() {
  stopProgress();
  state.progress = 0;
  setHidden(el.progressCard, false);
  setStage("Starting…", "Waking up the renderer.", 4);

  state.progressTimer = window.setInterval(() => {
    if (state.progress < 82) {
      state.progress += Math.max(0.6, (85 - state.progress) * 0.035);
      setProgressValue(state.progress);
    }
  }, 650);

  state.stageTimers = [
    window.setTimeout(
      () => setStage("Extracting the conversation…", "Chromium is reading every message, code block and table.", 22),
      1600,
    ),
    window.setTimeout(
      () => setStage("Rendering the PDF…", "Typesetting headings, code and page numbers.", 48),
      5200,
    ),
    window.setTimeout(
      () => setStage("Still rendering…", "Long conversations take a little longer.", 68),
      14_000,
    ),
  ];
}

function setStage(label, sub, progress) {
  el.progressLabel.textContent = label;
  el.progressSub.textContent = sub || "";
  if (Number.isFinite(progress)) {
    state.progress = Math.max(state.progress, progress);
    setProgressValue(state.progress);
  }
}

function setProgress(progress, label, sub) {
  if (label) el.progressLabel.textContent = label;
  if (sub) el.progressSub.textContent = sub;
  setProgressValue(progress);
}

function setProgressValue(progress) {
  const value = Math.max(0, Math.min(100, progress));
  state.progress = value;
  el.progressFill.style.width = `${value}%`;
  el.progressPct.textContent = `${Math.round(value)}%`;
}

function stopProgress() {
  if (state.progressTimer) {
    clearInterval(state.progressTimer);
    state.progressTimer = null;
  }
  for (const timer of state.stageTimers) clearTimeout(timer);
  state.stageTimers = [];
}

/* ------------------------------------------------------------------ */
/* Result                                                              */
/* ------------------------------------------------------------------ */

async function recordRecent(result, providerId) {
  const next = await addRecent({
    conversationId: result.conversationId,
    pdfName: result.pdfName,
    providerId,
    link: state.link,
    createdAt: result.createdAt,
    fileSize: result.fileSize,
    totalMessages: result.totalMessages,
  });
  renderRecents(next);
}

function showResult(result, saved) {
  el.resultKicker.textContent = saved ? "Saved to Downloads" : "PDF ready";
  el.resultName.textContent = result.pdfName || "conversation";
  el.resultName.title = result.pdfName || "";
  el.resultMeta.textContent = `${messageCountLabel(result.totalMessages)} · ${formatBytes(result.fileSize)} · ${formatRelative(result.createdAt)}`;

  const label = el.downloadBtn.querySelector(".btn-label");
  if (label) label.textContent = saved ? "Download again" : "Download";

  setHidden(el.showFolderBtn, !saved?.downloadId);
  setHidden(el.resultCard, false);
  el.resultCard.scrollIntoView({ block: "nearest", behavior: "smooth" });
}

function hideResult() {
  setHidden(el.resultCard, true);
  state.result = null;
  state.downloadId = null;
}

async function downloadResult() {
  if (!state.result) return;

  el.downloadBtn.disabled = true;
  try {
    const saved = await state.converter.save(state.result);
    state.downloadId = saved.downloadId;
    setHidden(el.showFolderBtn, !saved.downloadId);
    toast("PDF saved to your Downloads folder.", "success");
  } catch (error) {
    toast(error?.message || "Couldn't download the PDF.", "error", 6000);
  } finally {
    el.downloadBtn.disabled = false;
  }
}

function resetForm() {
  hideResult();
  hideError();
  clearPreview();
  stopProgress();

  el.linkInput.value = "";
  el.nameInput.value = "";
  el.notesInput.value = "";
  el.notesDetails.open = false;
  el.linkInput.readOnly = false;
  el.nameInput.readOnly = false;
  el.notesInput.disabled = false;

  state.link = "";
  state.provider = null;
  state.autoPreviewedLink = "";
  state.lastAutoName = "";
  state.result = null;
  state.downloadId = null;

  setProvider(null);
  setHidden(el.detectedBanner, true);
  setLinkHint("Paste a public share link from ChatGPT, Gemini or Grok.", "");
  el.linkInput.classList.remove("is-invalid");
  renderNameCounter();
  el.linkInput.focus();
}

/* ------------------------------------------------------------------ */
/* Errors                                                              */
/* ------------------------------------------------------------------ */

function showError(error) {
  const message = error?.message || "Something went wrong.";
  el.errorText.textContent = message;
  el.errorHint.textContent = error?.hint || "";
  el.errorHint.hidden = !error?.hint;

  if (error?.kind === "network") {
    updateApiStatus("offline", "offline");
    setHidden(el.apiNotice, false);
    el.apiNoticeText.textContent = `Nothing answered at ${state.converter.api.baseUrl}.`;
  }

  setHidden(el.progressCard, true);
  setHidden(el.errorCard, false);
  el.errorCard.scrollIntoView({ block: "nearest", behavior: "smooth" });
}

function hideError() {
  setHidden(el.errorCard, true);
  el.errorText.textContent = "";
  el.errorHint.textContent = "";
}

/* ------------------------------------------------------------------ */
/* Recents                                                             */
/* ------------------------------------------------------------------ */

function renderRecents(items) {
  el.recentsList.replaceChildren();
  setHidden(el.recentsEmpty, items.length > 0);
  setHidden(el.clearRecentsBtn, items.length === 0);

  for (const item of items) {
    const provider = providerById(item.providerId);

    const row = document.createElement("li");
    row.className = "recent";

    const glyph = document.createElement("span");
    glyph.className = `recent-glyph provider-${item.providerId}`;
    glyph.textContent = provider?.glyph || "·";
    glyph.setAttribute("aria-hidden", "true");

    const main = document.createElement("div");
    main.className = "recent-main";

    const name = document.createElement("span");
    name.className = "recent-name";
    name.textContent = item.pdfName;
    name.title = item.pdfName;

    const meta = document.createElement("span");
    meta.className = "recent-meta";
    meta.textContent = [
      formatRelative(item.createdAt),
      item.totalMessages ? messageCountLabel(item.totalMessages) : "",
      item.fileSize ? formatBytes(item.fileSize) : "",
    ]
      .filter(Boolean)
      .join(" · ");

    main.append(name, meta);

    const download = document.createElement("button");
    download.type = "button";
    download.className = "recent-action";
    download.title = "Download again";
    download.setAttribute("aria-label", `Download ${item.pdfName} again`);
    download.innerHTML = '<svg class="icon" aria-hidden="true"><use href="#i-download"></use></svg>';
    download.addEventListener("click", () => redownload(item, download));

    const remove = document.createElement("button");
    remove.type = "button";
    remove.className = "recent-remove";
    remove.title = "Remove from recents";
    remove.setAttribute("aria-label", `Remove ${item.pdfName} from recents`);
    remove.innerHTML = '<svg class="icon" aria-hidden="true"><use href="#i-x"></use></svg>';
    remove.addEventListener("click", async () => {
      renderRecents(await removeRecent(item.conversationId));
      toast("Removed from recents.", "info", 2000);
    });

    row.append(glyph, main, download, remove);
    el.recentsList.append(row);
  }
}

async function redownload(item, button) {
  button.disabled = true;
  try {
    await state.converter.saveById(item.conversationId, item.pdfName);
    toast("PDF saved to your Downloads folder.", "success");
  } catch (error) {
    toast(error?.message || "Couldn't download that PDF.", "error", 6000);
  } finally {
    button.disabled = false;
  }
}

async function onClearRecents() {
  if (!state.clearArmed) {
    state.clearArmed = true;
    el.clearRecentsBtn.textContent = "Sure?";
    clearTimeout(state.clearTimer);
    state.clearTimer = window.setTimeout(() => {
      state.clearArmed = false;
      el.clearRecentsBtn.textContent = "Clear";
    }, 3000);
    return;
  }

  clearTimeout(state.clearTimer);
  state.clearArmed = false;
  el.clearRecentsBtn.textContent = "Clear";
  renderRecents(await clearRecents());
  toast("Recents cleared.", "info", 2000);
}

/* ------------------------------------------------------------------ */
/* Misc actions                                                        */
/* ------------------------------------------------------------------ */

async function toggleTheme() {
  const current = document.documentElement.dataset.theme === "light" ? "light" : "dark";
  const next = current === "dark" ? "light" : "dark";
  applyTheme(next);
  state.settings = await saveSettings({ theme: next });
}

function openSettings() {
  chrome.runtime.openOptionsPage();
}

function openConverterPage(url) {
  const params = new URLSearchParams();
  if (url) params.set("url", url);
  const query = params.toString();
  chrome.tabs.create({
    url: chrome.runtime.getURL(`converter.html${query ? `?${query}` : ""}`),
  });
  window.close();
}

function toast(message, type = "info", duration = 4200) {
  showToast(el.toast, message, type, duration);
}
