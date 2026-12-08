import {
  DEFAULT_SETTINGS,
  MAX_RECENTS,
  RECENTS_KEY,
  SETTINGS_KEY,
} from "./constants.js";

/* ------------------------------------------------------------------ */
/* Settings (synced across the user's Chrome profile)                  */
/* ------------------------------------------------------------------ */

export async function getSettings() {
  try {
    const stored = await chrome.storage.sync.get(SETTINGS_KEY);
    return { ...DEFAULT_SETTINGS, ...(stored?.[SETTINGS_KEY] || {}) };
  } catch {
    return { ...DEFAULT_SETTINGS };
  }
}

export async function saveSettings(patch) {
  const current = await getSettings();
  const next = { ...current, ...patch };
  try {
    await chrome.storage.sync.set({ [SETTINGS_KEY]: next });
  } catch {
    // Sync can fail when the profile is offline; keep the local value usable.
    await chrome.storage.local.set({ [SETTINGS_KEY]: next });
  }
  return next;
}

export async function resetSettings() {
  try {
    await chrome.storage.sync.remove(SETTINGS_KEY);
  } catch {
    /* ignore */
  }
  await chrome.storage.local.remove(SETTINGS_KEY).catch(() => {});
  return { ...DEFAULT_SETTINGS };
}

/** Subscribe to settings changes from any extension surface. */
export function onSettingsChanged(callback) {
  const listener = (changes, area) => {
    if ((area === "sync" || area === "local") && changes[SETTINGS_KEY]) {
      callback({ ...DEFAULT_SETTINGS, ...(changes[SETTINGS_KEY].newValue || {}) });
    }
  };
  chrome.storage.onChanged.addListener(listener);
  return () => chrome.storage.onChanged.removeListener(listener);
}

/* ------------------------------------------------------------------ */
/* Recent conversions (local to this browser)                          */
/* ------------------------------------------------------------------ */

export async function getRecents() {
  try {
    const stored = await chrome.storage.local.get(RECENTS_KEY);
    const items = stored?.[RECENTS_KEY];
    return Array.isArray(items) ? items.filter(isRecent) : [];
  } catch {
    return [];
  }
}

export async function addRecent(entry) {
  if (!entry || !Number.isFinite(Number(entry.conversationId))) return getRecents();

  const item = {
    conversationId: Number(entry.conversationId),
    pdfName: String(entry.pdfName || "conversation"),
    providerId: String(entry.providerId || "chatgpt"),
    link: String(entry.link || ""),
    createdAt: entry.createdAt || new Date().toISOString(),
    fileSize: Number(entry.fileSize) || 0,
    totalMessages: Number(entry.totalMessages) || 0,
  };

  const existing = await getRecents();
  const next = [
    item,
    ...existing.filter((recent) => recent.conversationId !== item.conversationId),
  ].slice(0, MAX_RECENTS);

  try {
    await chrome.storage.local.set({ [RECENTS_KEY]: next });
  } catch {
    /* storage full / unavailable: recents are a convenience only */
  }
  return next;
}

export async function removeRecent(conversationId) {
  const next = (await getRecents()).filter(
    (recent) => recent.conversationId !== Number(conversationId),
  );
  await chrome.storage.local.set({ [RECENTS_KEY]: next }).catch(() => {});
  return next;
}

export async function clearRecents() {
  await chrome.storage.local.remove(RECENTS_KEY).catch(() => {});
  return [];
}

function isRecent(item) {
  return (
    item &&
    typeof item === "object" &&
    Number.isFinite(Number(item.conversationId)) &&
    typeof item.pdfName === "string"
  );
}
