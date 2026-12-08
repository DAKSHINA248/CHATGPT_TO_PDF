/**
 * Shared constants for every extension surface (popup, converter, options,
 * content script, service worker).
 */

export const EXTENSION_VERSION = "1.0.0";

/** The API's development URL (Backend/ChatGptToPdf.API/Properties/launchSettings.json). */
export const DEFAULT_BASE_URL = "http://localhost:5195";

export const SETTINGS_KEY = "chat2pdf.settings.v1";
export const RECENTS_KEY = "chat2pdf.recents.v1";
export const MAX_RECENTS = 12;

/** Request budgets. PDF generation is a single long request on the API side. */
export const TIMEOUTS = Object.freeze({
  health: 8_000,
  preview: 180_000,
  process: 360_000,
  download: 180_000,
  history: 20_000,
});

/**
 * Provider rules mirror Backend/ChatGptToPdf.API/Services/Extraction/ConversationProvider.cs
 * so the extension never offers a link the API will reject.
 */
export const PROVIDERS = Object.freeze([
  Object.freeze({
    id: "chatgpt",
    label: "ChatGPT",
    vendor: "OpenAI",
    glyph: "✳",
    accent: "#10a37f",
    hosts: ["chatgpt.com", "chat.openai.com", "openai.com"],
    shareTokens: ["/share/", "/c/", "/chat/"],
    strictShareToken: "/share/",
    namePrefix: "ChatGPT_Conversation_",
  }),
  Object.freeze({
    id: "gemini",
    label: "Gemini",
    vendor: "Google",
    glyph: "✦",
    accent: "#8ab4f8",
    hosts: ["gemini.google.com", "share.gemini.google"],
    shareTokens: null, // Gemini accepts any non-empty path (share ids are the whole path)
    strictShareToken: "/share/",
    namePrefix: "Gemini_Conversation_",
  }),
  Object.freeze({
    id: "grok",
    label: "Grok",
    vendor: "xAI",
    glyph: "✕",
    accent: "#e7e7ea",
    hosts: ["grok.com"],
    shareTokens: ["/share/", "/c/"],
    strictShareToken: "/share/",
    namePrefix: "Grok_Conversation_",
  }),
]);

export const DEFAULT_SETTINGS = Object.freeze({
  baseUrl: DEFAULT_BASE_URL,
  theme: "dark", // dark | light | system
  autoDownload: true,
  autoName: true,
  floatingButton: true,
  notify: true,
});

export function providerById(id) {
  return PROVIDERS.find((provider) => provider.id === id) || null;
}
