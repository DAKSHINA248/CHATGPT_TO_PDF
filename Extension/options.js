import { DEFAULT_SETTINGS, EXTENSION_VERSION } from "./lib/constants.js";
import {
  clearRecents,
  getRecents,
  getSettings,
  resetSettings,
  saveSettings,
} from "./lib/storage.js";
import { applyTheme } from "./lib/theme.js";
import { Converter } from "./lib/convert.js";
import { originPattern } from "./lib/api.js";
import { $ } from "./lib/ui.js";
import { showToast, setHidden, setButtonBusy } from "./lib/ui.js";

const el = {
  apiStatus: $("#apiStatus"),
  apiStatusText: $("#apiStatusText"),
  connectionCard: $("#connectionCard"),
  baseUrlInput: $("#baseUrlInput"),
  testBtn: $("#testBtn"),
  baseUrlError: $("#baseUrlError"),
  permissionNotice: $("#permissionNotice"),
  grantBtn: $("#grantBtn"),
  testResult: $("#testResult"),
  testIcon: $("#testIcon"),
  testTitle: $("#testTitle"),
  testDetail: $("#testDetail"),
  autoDownload: $("#autoDownload"),
  autoName: $("#autoName"),
  floatingButton: $("#floatingButton"),
  notify: $("#notify"),
  themeRadios: Array.from(document.querySelectorAll('input[name="theme"]')),
  recentsCount: $("#recentsCount"),
  clearRecentsBtn: $("#clearRecentsBtn"),
  resetBtn: $("#resetBtn"),
  revertBtn: $("#revertBtn"),
  saveBtn: $("#saveBtn"),
  saveNote: $("#saveNote"),
  cmdRun: $("#cmdRun"),
  cmdChromium: $("#cmdChromium"),
  swaggerLink: $("#swaggerLink"),
  versionPill: $("#versionPill"),
  aboutVersion: $("#aboutVersion"),
  toast: $("#toast"),
};

const state = {
  settings: null,
  original: null,
  dirty: false,
};

init().catch((error) => {
  console.error("chat2pdf options failed to start", error);
  toast("Something went wrong while starting the settings page.", "error", 6000);
});

async function init() {
  state.settings = await getSettings();
  state.original = { ...state.settings };

  applyTheme(state.settings.theme);
  bindEvents();
  renderAll();

  checkHealth();
  updateRecentsCount(await getRecents());
}

/* ------------------------------------------------------------------ */
/* Rendering                                                           */
/* ------------------------------------------------------------------ */

function renderAll() {
  const settings = state.settings;

  el.baseUrlInput.value = settings.baseUrl;
  el.autoDownload.checked = Boolean(settings.autoDownload);
  el.autoName.checked = Boolean(settings.autoName);
  el.floatingButton.checked = Boolean(settings.floatingButton);
  el.notify.checked = Boolean(settings.notify);

  for (const radio of el.themeRadios) {
    radio.checked = radio.value === settings.theme;
  }

  el.versionPill.textContent = `v${EXTENSION_VERSION}`;
  el.aboutVersion.textContent = `v${EXTENSION_VERSION}`;
  updateSwaggerLink();
}

function updateSwaggerLink() {
  if (el.swaggerLink) {
    el.swaggerLink.href = `${state.settings.baseUrl}/swagger`;
  }
}

function updateRecentsCount(items) {
  const count = Array.isArray(items) ? items.length : 0;
  el.recentsCount.textContent = count
    ? `${count} saved locally.`
    : "Nothing saved locally yet.";
}

/* ------------------------------------------------------------------ */
/* Events                                                             */
/* ------------------------------------------------------------------ */

function bindEvents() {
  el.testBtn.addEventListener("click", () => void runTest());
  el.grantBtn.addEventListener("click", () => void grantPermission());
  el.clearRecentsBtn.addEventListener("click", () => void clearLocalRecents());
  el.resetBtn.addEventListener("click", () => void doReset());
  el.revertBtn.addEventListener("click", () => void doRevert());
  el.saveBtn.addEventListener("click", () => void doSave());

  for (const radio of el.themeRadios) {
    radio.addEventListener("change", () => {
      state.dirty = true;
      el.saveNote.textContent = "You have unsaved changes.";
      el.saveNote.classList.add("is-dirty");
    });
  }

  for (const id of [
    "autoDownload",
    "autoName",
    "floatingButton",
    "notify",
    "baseUrlInput",
  ]) {
    el[`${id}`]?.addEventListener?.("change", () => markDirty());
  }
  el.baseUrlInput?.addEventListener?.("input", markDirty);

  for (const button of Array.from(document.querySelectorAll("[data-copy-target]"))) {
    button.addEventListener("click", async () => {
      const target = document.getElementById(button.dataset.copyTarget || "");
      const text = target?.textContent?.trim() || "";
      try {
        await navigator.clipboard.writeText(text);
        showToast("Command copied to clipboard.", "success", 2200);
      } catch {
        showToast("Couldn't copy that command.", "error", 2200);
      }
    });
  }
}

function markDirty() {
  state.dirty = true;
  el.saveNote.textContent = "You have unsaved changes.";
  el.saveNote.classList.add("is-dirty");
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
  const converter = new Converter(state.settings);
  const health = await converter.health();

  if (!health.reachable) {
    updateApiStatus("offline", "offline");
    setHidden(el.permissionNotice, true);
    return;
  }

  if (!health.ok) {
    updateApiStatus("degraded", "api up");
    return;
  }

  updateApiStatus("online", "online");
}

async function runTest() {
  const baseUrl = el.baseUrlInput.value.trim();
  const normalized = baseUrl || state.settings.baseUrl;
  const converter = new Converter(normalized);

  el.testBtn.disabled = true;
  setButtonBusy(el.testBtn, true, "Testing…");
  el.baseUrlError.hidden = true;
  setHidden(el.testResult, true);
  el.testTitle.textContent = "Testing…";
  el.testDetail.textContent = "Asking the API for /api/health.";

  try {
    const health = await converter.health();
    if (!health.reachable) {
      throw new Error(`Nothing answered at ${normalized}.`);
    }
    if (!health.ok) {
      throw new Error(
        health.status === 503
          ? "The API is running but its database is unavailable."
          : `The API answered HTTP ${health.status}.`,
      );
    }

    el.testIcon.textContent = "✓";
    el.testTitle.textContent = "API reachable.";
    el.testDetail.textContent = `Healthy in ${health.ms} ms — /api/chat/preview and /api/chat/process are ready.`;
    el.testResult.dataset.state = "ok";
  } catch (error) {
    el.testIcon.textContent = "!";
    el.testTitle.textContent = "Couldn't reach the API.";
    el.testDetail.textContent = error?.message || "The API didn't answer.";
    el.testResult.dataset.state = "error";
  } finally {
    setButtonBusy(el.testBtn, false);
    el.testBtn.disabled = false;
  }
}

async function grantPermission() {
  const baseUrl = el.baseUrlInput.value.trim() || state.settings.baseUrl;
  const pattern = originPattern(baseUrl);

  el.grantBtn.disabled = true;
  try {
    if (chrome.permissions?.request) {
      await chrome.permissions.request({ origins: [pattern] });
    }
    el.permissionNotice.hidden = true;
    showToast("Permission granted.", "success", 2400);
  } catch (error) {
    showToast(error?.message || "Couldn't grant access.", "error", 4000);
  } finally {
    el.grantBtn.disabled = false;
  }
}

/* ------------------------------------------------------------------ */
/* Local data                                                          */
/* ------------------------------------------------------------------ */

async function clearLocalRecents() {
  await clearRecents();
  updateRecentsCount([]);
  showToast("Recents cleared.", "info", 2200);
}

async function doReset() {
  const defaults = await resetSettings();
  state.settings = { ...DEFAULT_SETTINGS, ...defaults };
  state.original = { ...state.settings };
  applyTheme(state.settings.theme);
  renderAll();
  checkHealth();
  showToast("Settings reset to defaults.", "info", 2600);
}

function doRevert() {
  state.settings = { ...DEFAULT_SETTINGS, ...state.original };
  applyTheme(state.settings.theme);
  renderAll();
  markClean();
}

async function doSave() {
  const patch = {
    baseUrl: el.baseUrlInput.value.trim() || DEFAULT_SETTINGS.baseUrl,
    theme: el.themeRadios.find((radio) => radio.checked)?.value || "dark",
    autoDownload: el.autoDownload.checked,
    autoName: el.autoName.checked,
    floatingButton: el.floatingButton.checked,
    notify: el.notify.checked,
  };

  state.settings = await saveSettings(patch);
  state.original = { ...state.settings };
  state.dirty = false;
  markClean();
  applyTheme(state.settings.theme);
  renderAll();
  updateSwaggerLink();

  try {
    await chrome.runtime.sendMessage({ type: "CHAT2PDF_SETTINGS_UPDATED" });
  } catch {
    /* content scripts re-read settings when they mount */
  }

  showToast("Settings saved.", "success", 2400);
}

function markClean() {
  el.saveNote.textContent = "Saved.";
  el.saveNote.classList.remove("is-dirty");
}

/* ------------------------------------------------------------------ */
/* Toast                                                              */
/* ------------------------------------------------------------------ */

function toast(message, type = "info", duration = 4200) {
  showToast(el.toast, message, type, duration);
}
