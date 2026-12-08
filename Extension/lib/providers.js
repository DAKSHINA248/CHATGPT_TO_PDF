import { PROVIDERS } from "./constants.js";

/** Parse an absolute http(s) URL, or return null. */
export function parseUrl(value) {
  try {
    const url = new URL(String(value ?? "").trim());
    if (url.protocol !== "http:" && url.protocol !== "https:") return null;
    return url;
  } catch {
    return null;
  }
}

function hostMatches(host, domain) {
  const h = host.toLowerCase();
  const d = domain.toLowerCase();
  return h === d || h.endsWith(`.${d}`);
}

function providerForHost(host) {
  return (
    PROVIDERS.find((provider) =>
      provider.hosts.some((domain) => hostMatches(host, domain)),
    ) || null
  );
}

/** Provider for a URL's host (ignores whether the path is a share link). */
export function detectProvider(value) {
  const url = parseUrl(value);
  return url ? providerForHost(url.host) : null;
}

/**
 * Full validation, mirroring the API's ConversationProviders.TryDetect.
 * Returns { ok: true, provider, url } or { ok: false, error }.
 */
export function validateShareLink(value) {
  const raw = String(value ?? "").trim();
  if (!raw) {
    return { ok: false, error: "Paste a shared ChatGPT, Gemini or Grok conversation link." };
  }

  const url = parseUrl(raw);
  if (!url) {
    return { ok: false, error: "That isn't a full http(s) link. Paste the whole shared URL." };
  }

  const provider = providerForHost(url.host);
  if (!provider) {
    return {
      ok: false,
      error: "Unsupported link. Use a shared chatgpt.com, gemini.google.com or grok.com conversation.",
    };
  }

  const path = url.pathname;
  if (path.replace(/\//g, "").length === 0) {
    return { ok: false, error: `That ${provider.label} link doesn't point to a conversation.` };
  }

  let pathOk = true;
  if (provider.shareTokens) {
    const lower = path.toLowerCase();
    pathOk = provider.shareTokens.some((token) => lower.includes(token));
  }

  if (!pathOk) {
    return {
      ok: false,
      error: `That ${provider.label} link doesn't point to a shared conversation. Open the chat's Share menu and copy that link.`,
    };
  }

  return { ok: true, provider, url: url.toString() };
}

/**
 * Stricter check used for auto-detection and the on-page button: only public
 * /share/ URLs, so we never offer to export a private chat that the API's
 * anonymous Chromium session cannot read.
 */
export function looksShareable(value) {
  const result = validateShareLink(value);
  if (!result.ok) return result;

  const path = new URL(result.url).pathname.toLowerCase();
  if (!path.includes(result.provider.strictShareToken)) {
    return {
      ok: false,
      error: `This ${result.provider.label} page isn't a public share link. Use Share to create one first.`,
    };
  }

  return result;
}

/** Human label for a provider id, e.g. "chatgpt" -> "ChatGPT". */
export function providerLabel(id) {
  return PROVIDERS.find((provider) => provider.id === id)?.label || "Conversation";
}
