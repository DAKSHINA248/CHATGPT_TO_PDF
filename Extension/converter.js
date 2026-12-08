import { providerById } from "./lib/constants.js";
import {
  addRecent,
  getRecents,
  getSettings,
  onSettingsChanged,
  saveSettings,
} from "./lib/storage.js";
import { applyTheme } from "./lib/theme.js";
import { detectProvider, looksShareable, validateShareLink } from "./lib/providers.js";
import {
  defaultFileName,
  formatBytes,
  formatRelative,
  sanitizeFileName,
  truncate,
} from "./lib/format.js";
import { Converter } from "./lib/convert.js";
import { showInFolder } from "./lib/download.js";
import { notifyReady } from "./lib/notify.js";
import {
  $,
  copyText,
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

  providerChip: $("#providerChip"),
  providerGlyph: $("#providerChip .provider-glyph"),
  providerName: $("#providerChip .provider-name"),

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

  panelTitle: $("#panelTitle"),
  panelCount: $("#panelCount"),
  panelEmpty: $("#panelEmpty"),
  panelLoading: $("#panelLoading"),
  panelLoadingTitle: $("#panelLoadingTitle"),
  panelLoadingSub: $("#panelLoadingSub"),
  panelPreview: $("#panelPreview"),
  panelResult: $("#panelResult"),

  resultKicker: $("#resultKicker"),
  resultTitle: $("#resultTitle"),
  resultMeta: $("#resultMeta"),
  downloadBtn: $("#downloadBtn"),
  showFolderBtn: $("#showFolderBtn"),
  viewPreviewBtn: $("#viewPreviewBtn"),

  libraryGrid: $("#libraryGrid"),
  libraryEmpty: $("#libraryEmpty"),
  refreshLibraryBtn: $("#refreshLibraryBtn"),

  themeBtn: $("#themeBtn"),
  settingsBtn: $("#settingsBtn"),
  footerSettingsBtn: $("#footerSettingsBtn"),
  brandLink: $("#brandLink"),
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
  serverItems: [],
  autoStarted: false,
};

init().catch((error) => {
  console.error("chat2pdf converter failed to start", error);
  toast("Something went wrong while starting the converter.", "error", 6000);
});

async function init() {
  state.settings = await getSettings();
  applyTheme(state.settings.theme);
  state.converter = new Converter(state.settings);
  updateDocsLink();
  renderNameCounter();
  bindEvents();
  setPanel("empty");

  checkHealth();
  loadLibrary({ quiet: true });
  handleQuery();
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
  el.footerSettingsBtn.addEventListener("click", openSettings);
  el.apiSettingsBtn.addEventListener("click", openSettings);
  el.errorSettingsBtn.addEventListener("click", openSettings);

  el.apiRetryBtn.addEventListener("click", async () => {
    state.autoPreviewedLink = "";
    await checkHealth();
    loadLibrary({ quiet: true });
    maybeAutoPreview();
  });

  el.dismissErrorBtn.addEventListener("click", hideError);
  el.retryBtn.addEventListener("click", () => generate());

  el.downloadBtn.addEventListener("click", downloadResult);
  el.showFolderBtn.addEventListener("click", () => showInFolder(state.downloadId));
  el.viewPreviewBtn.addEventListener("click", () => {
    if (state.messages?.length) renderPreview();
  });

  el.refreshLibraryBtn.addEventListener("click", () => loadLibrary({ quiet: false, spin: true }));

  el.brandLink.addEventListener("click", (event) => {
    event.preventDefault();
    window.scrollTo({ top: 0, behavior: "smooth" });
    el.linkInput.focus();
  });

  onSettingsChanged((settings) => {
    const previousBaseUrl = state.converter.api.baseUrl;
    state.settings = settings;
    state.converter.updateSettings(settings);
    applyTheme(settings.theme);
    updateDocsLink();

    if (previousBaseUrl !== state.converter.api.baseUrl) {
      state.autoPreviewedLink = "";
      state.serverItems = [];
      checkHealth();
      loadLibrary({ quiet: true });
    }
  });
}

/* ------------------------------------------------------------------ */
/* Query string / auto-export                                          */
/* ------------------------------------------------------------------ */

function handleQuery() {
  const params = new URLSearchParams(location.search);
  const rawUrl = params.get("url");
  const rawName = params.get("name");
  const autostart = params.get("autostart") === "1";

  if (rawName) {
    const name = sanitizeFileName(rawName);
    el.nameInput.value = name;
    state.lastAutoName = name;
    renderNameCounter();
  }

  if (!rawUrl) return;

  const strict = looksShareable(rawUrl);
  const check = strict.ok ? strict : validateShareLink(rawUrl);

  if (!check.ok) {
    setLinkHint(check.error, "error");
    el.linkInput.classList.add("is-invalid");
    return;
  }

  prefill(check.url, check.provider);

  if (autostart) {
    autoExport();
  } else {
    maybeAutoPreview();
  }
}

async function autoExport() {
  if (state.autoStarted) return;
  state.autoStarted = true;

  setPanelLoading("Starting your export…", "Reading the conversation, then rendering the PDF.");
  await runPreview({ silent: true, force: true });

  if (!state.busy) {
    await generate();
  }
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
/* Link + provider state                                               */
/* ------------------------------------------------------------------ */

function prefill(url, provider) {
  el.linkInput.value = url;
  state.link = url;
  state.provider = provider;
  showProvider(provider);
  setLinkHint(`Ready to export this ${provider.label} conversation.`, "ok");
  el.linkInput.classList.remove("is-invalid");

  if (!el.nameInput.value.trim()) {
    const name = defaultFileName(provider);
    el.nameInput.value = name;
    state.lastAutoName = name;
  }
  renderNameCounter();
}

function onLinkInput() {
  const raw = el.linkInput.value.trim();

  if (!raw) {
    state.link = "";
    state.provider = null;
    state.autoPreviewedLink = "";
    setProvider(null);
    setLinkHint("Paste a public share link from ChatGPT, Gemini or Grok.", "");
    el.linkInput.classList.remove("is-invalid");
    clearConversation();
    hideError();
    return;
  }

  const result = validateShareLink(raw);

  if (!result.ok) {
    setProvider(null);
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
  showProvider(result.provider);
  setLinkHint(`Ready to export this ${result.provider.label} conversation.`, "ok");

  if (state.link !== result.url) {
    state.link = result.url;
    state.autoPreviewedLink = "";
    clearConversation();
    hideError();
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
  el.providerChip.hidden = false;
  el.providerChip.className = `provider-chip provider-${provider.id}`;
  el.providerGlyph.textContent = provider.glyph;
  el.providerName.textContent = provider.label;
}

function setProvider(provider) {
  state.provider = provider;
  if (!provider) {
    el.providerChip.hidden = true;
    el.providerChip.className = "provider-chip";
    el.providerGlyph.textContent = "";
    el.providerName.textContent = "";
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

async function runPreview({ silent, force = false }) {
  if (state.busy) return false;

  const raw = el.linkInput.value.trim();
  const check = silent ? looksShareable(raw) : validateShareLink(raw);

  if (!check.ok) {
    if (!silent) {
      setLinkHint(check.error, "error");
      el.linkInput.focus();
    }
    return false;
  }

  if (!force && state.messagesLink === check.url && state.messages?.length) {
    renderPreview();
    return true;
  }

  if (!silent) setButtonBusy(el.previewBtn, true, "Loading…");
  setPanelLoading("Reading the conversation…", "Scrolling the share page and extracting every message.");

  const seq = ++state.previewSeq;

  try {
    const data = await state.converter.preview(check.url);
    if (seq !== state.previewSeq) return false;
    if (el.linkInput.value.trim() !== raw) return false;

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
    return true;
  } catch (error) {
    if (seq !== state.previewSeq) return false;
    if (!silent) {
      showError(error);
      setPanel("empty");
    } else if (!state.autoStarted) {
      setPanel("empty");
    }
    return false;
  } finally {
    if (!silent && !state.busy) setButtonBusy(el.previewBtn, false);
  }
}

function renderPreview() {
  const messages = state.messages || [];
  const provider = state.provider;
  const assistantName = provider?.label || "Assistant";

  el.panelPreview.replaceChildren();

  for (const message of messages) {
    const role = String(message.sender || "").toLowerCase() === "user" ? "user" : "assistant";

    const article = document.createElement("article");
    article.className = "message";
    article.dataset.role = role;

    const avatar = document.createElement("span");
    avatar.className = "message-avatar";
    avatar.setAttribute("aria-hidden", "true");
    avatar.textContent = role === "user" ? "Y" : provider?.glyph || "✳";

    const body = document.createElement("div");
    body.className = "message-body";

    const head = document.createElement("div");
    head.className = "message-head";

    const author = document.createElement("span");
    author.className = "message-author";
    author.textContent = role === "user" ? "You" : assistantName;

    const time = document.createElement("span");
    time.className = "message-time";
    time.textContent = message.timestamp ? formatRelative(message.timestamp) : "";

    const copy = document.createElement("button");
    copy.type = "button";
    copy.className = "message-copy";
    copy.title = "Copy message";
    copy.setAttribute("aria-label", "Copy message");
    copy.innerHTML = '<svg class="icon" aria-hidden="true"><use href="#i-copy"></use></svg>';
    copy.addEventListener("click", async () => {
      const copied = await copyText(message.content);
      toast(copied ? "Message copied." : "Couldn't access the clipboard.", copied ? "success" : "error", 2000);
    });

    head.append(author, time, copy);

    const text = document.createElement("p");
    text.className = "message-text";
    text.textContent = message.content;

    body.append(head, text);
    article.append(avatar, body);
    el.panelPreview.append(article);
  }

  el.panelTitle.textContent = state.chatName
    ? truncate(state.chatName, 64)
    : `${assistantName} conversation`;
  el.panelTitle.title = state.chatName || "";
  el.panelCount.textContent = messageCountLabel(messages.length);
  el.panelCount.hidden = false;

  setPanel("preview");
  el.panelPreview.scrollTop = 0;
}

function clearConversation() {
  state.messages = null;
  state.messagesLink = "";
  state.chatName = "";
  el.panelPreview.replaceChildren();
  setPanel("empty");
}

/* ------------------------------------------------------------------ */
/* Generate                                                            */
/* ------------------------------------------------------------------ */

async function generate() {
  if (state.busy) return;

  hideError();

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

  state.previewSeq += 1;
  state.busy = true;
  setBusy(true);
  startProgress();
  setPanelLoading("Rendering your PDF…", "Chromium is typesetting the document. Long chats can take a minute.");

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

    if (document.hidden && state.settings.notify) {
      notifyReady({
        title: "Your PDF is ready",
        body: `${result.pdfName} · ${formatBytes(result.fileSize)}`,
      });
    }

    toast(
      saved ? "PDF saved to your Downloads folder." : "PDF ready — download it below.",
      "success",
    );
  } catch (error) {
    stopProgress();
    showError(error);
    if (state.messages?.length) renderPreview();
    else setPanel("empty");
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
      () => setStage("Rendering the PDF…", "Typesetting headings, code and page numbers.", 5200),
    ),
    window.setTimeout(
      () => setStage("Still rendering…", "Long conversations take a little longer.", 14_000),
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
/* Panels                                                              */
/* ------------------------------------------------------------------ */

function setPanel(mode) {
  setHidden(el.panelEmpty, mode !== "empty");
  setHidden(el.panelLoading, mode !== "loading");
  setHidden(el.panelPreview, mode !== "preview");
  setHidden(el.panelResult, mode !== "result");

  if (mode === "empty") {
    el.panelTitle.textContent = "Conversation preview";
    el.panelTitle.title = "";
    el.panelCount.textContent = "0 messages";
    el.panelCount.hidden = false;
  }

  if (mode === "result") {
    el.panelTitle.textContent = "Export complete";
    el.panelTitle.title = "";
    el.panelCount.hidden = true;
  }
}

function setPanelLoading(title, sub) {
  el.panelLoadingTitle.textContent = title;
  el.panelLoadingSub.textContent = sub || "";
  el.panelTitle.textContent = "Working…";
  el.panelTitle.title = "";
  el.panelCount.hidden = true;
  setPanel("loading");
}

/* ------------------------------------------------------------------ */
/* Result                                                              */
/* ------------------------------------------------------------------ */

async function recordRecent(result, providerId) {
  await addRecent({
    conversationId: result.conversationId,
    pdfName: result.pdfName,
    providerId,
    link: state.link,
    createdAt: result.createdAt,
    fileSize: result.fileSize,
    totalMessages: result.totalMessages,
  });
  await loadLibrary({ quiet: true });
}

function showResult(result, saved) {
  el.resultKicker.textContent = saved ? "Saved to Downloads" : "PDF ready";
  el.resultTitle.textContent = result.pdfName || "conversation";
  el.resultMeta.textContent = `${messageCountLabel(result.totalMessages)} · ${formatBytes(result.fileSize)} · ${formatRelative(result.createdAt)}`;

  const label = el.downloadBtn.querySelector(".btn-label");
  if (label) label.textContent = saved ? "Download again" : "Download";

  setHidden(el.showFolderBtn, !saved?.downloadId);
  setHidden(el.viewPreviewBtn, !state.messages?.length);
  setPanel("result");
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

/* ------------------------------------------------------------------ */
/* Library                                                             */
/* ------------------------------------------------------------------ */

async function loadLibrary({ quiet = false, spin = false } = {}) {
  if (spin) setButtonBusy(el.refreshLibraryBtn, true, "Refreshing…");

  try {
    const local = await getRecents();
    renderLibrary(local, state.serverItems);

    try {
      const history = await state.converter.history(1, 24);
      state.serverItems = history.items;
    } catch {
      if (!quiet) toast("Couldn't load the server library.", "warn", 3500);
    }

    renderLibrary(local, state.serverItems);
  } finally {
    if (spin) setButtonBusy(el.refreshLibraryBtn, false);
  }
}

function renderLibrary(local, server) {
  const seen = new Set(local.map((item) => item.conversationId));
  const merged = [
    ...local,
    ...server.filter((item) => !seen.has(item.conversationId)),
  ].slice(0, 24);

  el.libraryGrid.replaceChildren();
  setHidden(el.libraryEmpty, merged.length > 0);

  for (const item of merged) {
    const provider = providerById(item.providerId) || detectProvider(item.link) || null;

    const card = document.createElement("article");
    card.className = "lib-card";

    const glyph = document.createElement("span");
    glyph.className = `lib-glyph provider-${provider?.id || "chatgpt"}`;
    glyph.textContent = provider?.glyph || "·";
    glyph.setAttribute("aria-hidden", "true");

    const main = document.createElement("div");
    main.className = "lib-main";

    const name = document.createElement("span");
    name.className = "lib-name";
    name.textContent = item.pdfName;
    name.title = item.pdfName;

    const meta = document.createElement("span");
    meta.className = "lib-meta";
    meta.textContent = [
      provider?.label || "Conversation",
      formatRelative(item.createdAt),
      item.totalMessages ? messageCountLabel(item.totalMessages) : "",
      item.fileSize ? formatBytes(item.fileSize) : "",
    ]
      .filter(Boolean)
      .join(" · ");

    main.append(name, meta);

    const actions = document.createElement("div");
    actions.className = "lib-actions";

    if (item.link) {
      const open = document.createElement("button");
      open.type = "button";
      open.className = "lib-action";
      open.title = "Open the original conversation";
      open.setAttribute("aria-label", "Open the original conversation");
      open.innerHTML = '<svg class="icon" aria-hidden="true"><use href="#i-external"></use></svg>';
      open.addEventListener("click", () => {
        chrome.tabs.create({ url: item.link });
      });
      actions.append(open);
    }

    const download = document.createElement("button");
    download.type = "button";
    download.className = "lib-action";
    download.title = "Download PDF";
    download.setAttribute("aria-label", `Download ${item.pdfName}`);
    download.innerHTML = '<svg class="icon" aria-hidden="true"><use href="#i-download"></use></svg>';
    download.addEventListener("click", () => downloadLibraryItem(item, download));
    actions.append(download);

    card.append(glyph, main, actions);
    el.libraryGrid.append(card);
  }
}

async function downloadLibraryItem(item, button) {
  button.disabled = true;
  button.classList.add("is-loading");
  try {
    await state.converter.saveById(item.conversationId, item.pdfName);
    toast("PDF saved to your Downloads folder.", "success");
  } catch (error) {
    toast(error?.message || "Couldn't download that PDF.", "error", 6000);
  } finally {
    button.disabled = false;
    button.classList.remove("is-loading");
  }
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
/* Misc                                                                */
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

function toast(message, type = "info", duration = 4200) {
  showToast(el.toast, message, type, duration);
}
