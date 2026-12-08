/**
 * Content script: floating "Save as PDF" button for public share pages.
 *
 * Injected by the manifest on ChatGPT / Gemini / Grok `/share/` URLs. The button
 * asks the background service worker to open the full converter with the current
 * URL, which pre-fills the form and auto-starts the conversion.
 */

const HOST_ID = "chat2pdf-fab-host";
const SETTINGS_KEY = "chat2pdf.settings.v1";

let mounted = false;
let watchTimer = null;

async function isFloatingEnabled() {
  try {
    const stored = await chrome.storage.local.get(SETTINGS_KEY);
    const settings = stored?.[SETTINGS_KEY];
    if (settings && typeof settings.floatingButton === "boolean") {
      return settings.floatingButton;
    }
  } catch {
    /* fall through to enabled */
  }
  return true;
}

function mount() {
  if (mounted || document.getElementById(HOST_ID)) return;
  mounted = true;

  const host = document.createElement("div");
  host.id = HOST_ID;
  host.style.position = "fixed";
  host.style.right = "18px";
  host.style.bottom = "18px";
  host.style.zIndex = "2147483647";
  host.style.display = "flex";
  document.body.appendChild(host);

  const root = host.attachShadow({ mode: "open" });

  const sheet = new CSSStyleSheet();
  sheet.replaceSync(`
    button.fab {
      display: inline-flex;
      align-items: center;
      gap: 8px;
      height: 42px;
      padding: 0 16px 0 13px;
      border: 0;
      border-radius: 999px;
      background: #d9ff4b;
      color: #0b0b0e;
      font-family: "Space Grotesk", "Bricolage Grotesque", system-ui, sans-serif;
      font-size: 13px;
      font-weight: 700;
      letter-spacing: -0.01em;
      text-decoration: none;
      cursor: pointer;
      box-shadow: 0 18px 44px -14px rgba(217, 255, 75, 0.55);
      transition: transform 0.16s ease, box-shadow 0.16s ease, background 0.16s ease;
    }
    button.fab:hover {
      transform: translateY(-2px);
      background: #e3ff77;
      box-shadow: 0 24px 54px -14px rgba(217, 255, 75, 0.7);
    }
    button.fab:active { transform: translateY(0); }
    button.fab:focus-visible {
      outline: 2px solid #0b0b0e;
      outline-offset: 2px;
    }
    button.fab .fab-glyph {
      display: inline-grid;
      place-items: center;
      width: 20px;
      height: 20px;
      border-radius: 50%;
      background: rgba(11, 11, 14, 0.14);
      font-size: 11px;
      line-height: 1;
    }
    button.fab svg {
      width: 15px;
      height: 15px;
      stroke-width: 2.4;
    }
    @media (prefers-reduced-motion: reduce) {
      button.fab { transition: none; }
    }
  `);
  root.adoptedStyleSheets = [sheet];

  const button = document.createElement("button");
  button.type = "button";
  button.className = "fab";
  button.setAttribute("aria-label", "Save this conversation as PDF");
  button.textContent = "Save as PDF";

  const glyph = document.createElement("span");
  glyph.className = "fab-glyph";
  glyph.setAttribute("aria-hidden", "true");
  glyph.textContent = "✳";
  button.appendChild(glyph);

  button.addEventListener("click", () => {
    void startConversion();
  });

  root.appendChild(button);
}

function stopWatching() {
  if (watchTimer) {
    clearInterval(watchTimer);
    watchTimer = null;
  }
}

function watchHref() {
  stopWatching();
  const check = () => {
    const key = `${location.pathname}${location.hash}`;
    if (key !== window.__chat2pdfFabKey) {
      window.__chat2pdfFabKey = key;
      const button = document.getElementById(HOST_ID)?.shadowRoot?.querySelector("button");
      if (button) {
        button.setAttribute("aria-label", `Save ${location.pathname} as PDF`);
      }
    }
  };
  check();
  watchTimer = window.setInterval(check, 4000);
}

async function startConversion() {
  const url = String(location.href || "");
  try {
    await new Promise((resolve) => {
      chrome.runtime.sendMessage(
        { type: "CHAT2PDF_OPEN_CONVERTER", source: "floating-button", url },
        resolve,
      );
    });
  } catch {
    /* background unreachable — nothing else we can do from a content script */
  }
}

async function refreshMount() {
  const enabled = await isFloatingEnabled();
  if (enabled) {
    mount();
    watchHref();
  } else {
    const host = document.getElementById(HOST_ID);
    if (host) host.remove();
    mounted = false;
  }
  return enabled;
}

chrome.runtime.onMessage.addListener((message, _sender, sendResponse) => {
  if (message?.type === "CHAT2PDF_SETTINGS_UPDATED") {
    void (async () => {
      const enabled = await refreshMount();
      sendResponse({ floatingEnabled: enabled });
    })();
    return true;
  }
  return false;
});

void (async () => {
  await refreshMount();
});
