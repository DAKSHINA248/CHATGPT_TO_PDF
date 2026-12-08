import { DEFAULT_BASE_URL, TIMEOUTS } from "./constants.js";

export class ApiError extends Error {
  constructor(message, options = {}) {
    super(message);
    this.name = "ApiError";
    this.kind = options.kind || "api"; // api | network | timeout | aborted | parse
    this.status = options.status || 0;
    this.details = options.details || "";
    this.hint = options.hint || "";
  }
}

/* ------------------------------------------------------------------ */
/* URL helpers                                                         */
/* ------------------------------------------------------------------ */

export function normalizeBaseUrl(value) {
  let raw = String(value ?? "").trim();
  if (!raw) return DEFAULT_BASE_URL;
  if (!/^[a-z][a-z0-9+.-]*:\/\//i.test(raw)) raw = `http://${raw}`;

  try {
    const url = new URL(raw);
    if (url.protocol !== "http:" && url.protocol !== "https:") return DEFAULT_BASE_URL;
    url.search = "";
    url.hash = "";
    const path = url.pathname.replace(/\/+$/, "");
    return `${url.origin}${path === "/" ? "" : path}`;
  } catch {
    return DEFAULT_BASE_URL;
  }
}

/** The origin pattern needed in host permissions for a given base URL. */
export function originPattern(baseUrl) {
  try {
    return `${new URL(normalizeBaseUrl(baseUrl)).origin}/*`;
  } catch {
    return "";
  }
}

export function isLoopbackBaseUrl(baseUrl) {
  try {
    const host = new URL(normalizeBaseUrl(baseUrl)).hostname;
    return host === "localhost" || host === "127.0.0.1" || host === "::1" || host === "[::1]";
  } catch {
    return false;
  }
}

/* ------------------------------------------------------------------ */
/* Response helpers                                                    */
/* ------------------------------------------------------------------ */

async function readPayload(response) {
  const text = await response.text().catch(() => "");
  if (!text) return null;
  try {
    return JSON.parse(text);
  } catch {
    return text;
  }
}

function flattenValidationErrors(errors) {
  if (!errors || typeof errors !== "object") return "";
  const messages = [];
  for (const value of Object.values(errors)) {
    if (Array.isArray(value)) {
      for (const entry of value) if (entry) messages.push(String(entry));
    } else if (value) {
      messages.push(String(value));
    }
  }
  return messages.join(" ");
}

function messageFromPayload(payload, response) {
  if (!payload) return `The API returned HTTP ${response.status}.`;
  if (typeof payload === "string") return payload.slice(0, 400);

  const validation = flattenValidationErrors(payload.errors);
  if (validation) return validation;
  if (payload.error) return String(payload.error);
  if (payload.detail) return String(payload.detail);
  if (payload.title) return String(payload.title);
  if (payload.message) return String(payload.message);
  return `The API returned HTTP ${response.status}.`;
}

function detailsFromPayload(payload) {
  if (!payload || typeof payload !== "object") return "";
  const detail = payload.details || payload.detail || payload.stack;
  return detail ? String(detail) : "";
}

function hintForStatus(status) {
  switch (status) {
    case 400:
      return "Check that the link is a public share link and the file name is under 200 characters.";
    case 401:
    case 403:
      return "The API refused the request. Check its configuration.";
    case 404:
      return "The endpoint wasn't found. Confirm the API URL in Settings points at the backend root.";
    case 413:
      return "The conversation is too large for the API's configured limit.";
    case 429:
      return "Too many exports are running at once. Wait a moment and try again.";
    case 500:
    case 502:
    case 504:
      return "The API hit an unexpected error. Its console log has the details.";
    case 503:
      return "The API is running but a dependency (usually SQL Server) is unavailable.";
    default:
      return "";
  }
}

function hintForNetwork(baseUrl) {
  const base = normalizeBaseUrl(baseUrl);
  const hints = [
    "Start the backend with: dotnet run --project Backend/ChatGptToPdf.API",
    `Then make sure the URL in Settings is ${base}.`,
  ];
  if (base.startsWith("https://")) {
    hints.push("A self-signed development certificate must be trusted in this browser first.");
  } else {
    hints.push("If the API was started with the HTTPS profile, it may redirect to https://localhost:7147 — use that URL in Settings and trust the dev certificate.");
  }
  return hints.join(" ");
}

/* ------------------------------------------------------------------ */
/* Client                                                              */
/* ------------------------------------------------------------------ */

export class Chat2PdfApi {
  constructor(baseUrl = DEFAULT_BASE_URL) {
    this.baseUrl = normalizeBaseUrl(baseUrl);
  }

  endpoint(path) {
    return `${this.baseUrl}${path}`;
  }

  async request(path, { method = "GET", body, timeoutMs = 120_000, signal } = {}) {
    const controller = new AbortController();
    let timedOut = false;

    const timer = setTimeout(() => {
      timedOut = true;
      controller.abort();
    }, timeoutMs);

    const forwardAbort = () => controller.abort();
    if (signal) {
      if (signal.aborted) controller.abort();
      else signal.addEventListener("abort", forwardAbort, { once: true });
    }

    let response;
    try {
      response = await fetch(this.endpoint(path), {
        method,
        headers: {
          Accept: "application/json",
          ...(body ? { "Content-Type": "application/json" } : {}),
        },
        body: body ? JSON.stringify(body) : undefined,
        signal: controller.signal,
        cache: "no-store",
        credentials: "omit",
      });
    } catch (error) {
      if (timedOut) {
        throw new ApiError("The API took too long to respond.", {
          kind: "timeout",
          hint: "Large conversations can take a while. Check the API console, then try again.",
        });
      }
      if (error?.name === "AbortError") {
        throw new ApiError("Request cancelled.", { kind: "aborted" });
      }
      throw new ApiError(`Can't reach the chat2pdf API at ${this.baseUrl}.`, {
        kind: "network",
        hint: hintForNetwork(this.baseUrl),
      });
    } finally {
      clearTimeout(timer);
      signal?.removeEventListener?.("abort", forwardAbort);
    }

    if (!response.ok) {
      const payload = await readPayload(response);
      throw new ApiError(messageFromPayload(payload, response), {
        status: response.status,
        details: detailsFromPayload(payload),
        hint: hintForStatus(response.status),
      });
    }

    const contentType = response.headers.get("content-type") || "";
    if (!contentType.includes("application/json")) return response;
    return response.json();
  }

  /**
   * Non-throwing health probe. A 503 still means "reachable" (DB down).
   * @returns {Promise<{reachable: boolean, ok: boolean, status: number, payload: any, ms: number, error?: string}>}
   */
  async health() {
    const started = performance.now();
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), TIMEOUTS.health);

    try {
      const response = await fetch(this.endpoint("/api/health"), {
        headers: { Accept: "application/json" },
        cache: "no-store",
        credentials: "omit",
        signal: controller.signal,
      });
      const payload = await readPayload(response);
      return {
        reachable: true,
        ok: response.ok,
        status: response.status,
        payload,
        ms: Math.round(performance.now() - started),
      };
    } catch (error) {
      return {
        reachable: false,
        ok: false,
        status: 0,
        payload: null,
        ms: Math.round(performance.now() - started),
        error: error?.name === "AbortError" ? "timed out" : error?.message || "network error",
      };
    } finally {
      clearTimeout(timer);
    }
  }

  /** POST /api/chat/preview */
  async preview(link) {
    const payload = await this.request("/api/chat/preview", {
      method: "POST",
      body: { shareableLink: String(link), pdfName: "preview", userNotes: "" },
      timeoutMs: TIMEOUTS.preview,
    });

    const messages = Array.isArray(payload?.data) ? payload.data : [];
    return {
      messages: messages.map((message) => ({
        sender: String(message?.sender || "Assistant"),
        content: String(message?.content || ""),
        timestamp: message?.timestamp || null,
      })),
      chatName: typeof payload?.chatName === "string" ? payload.chatName : "",
    };
  }

  /** POST /api/chat/process — returns the API's `data` object. */
  async process({ link, pdfName, userNotes = "", messages = null }) {
    const body = {
      shareableLink: String(link),
      pdfName: String(pdfName),
      userNotes: String(userNotes || ""),
    };

    if (Array.isArray(messages) && messages.length > 0) {
      body.messages = messages.map((message) => ({
        sender: String(message.sender || "Assistant"),
        content: String(message.content || ""),
        timestamp: message.timestamp || null,
      }));
    }

    const payload = await this.request("/api/chat/process", {
      method: "POST",
      body,
      timeoutMs: TIMEOUTS.process,
    });

    const data = payload?.data || payload;
    const conversationId = Number(data?.conversationId);
    if (!Number.isFinite(conversationId) || conversationId <= 0) {
      throw new ApiError("The API finished but didn't return a conversation id.", {
        kind: "parse",
        hint: "Check that the API URL points at this project's backend.",
      });
    }

    return {
      conversationId,
      pdfName: String(data.pdfName || pdfName),
      pdfPath: String(data.pdfPath || ""),
      totalMessages: Number(data.totalMessages) || 0,
      createdAt: data.createdAt || new Date().toISOString(),
      fileSize: Number(data.fileSize) || 0,
      downloadUrl: String(data.downloadUrl || ""),
    };
  }

  /** GET /api/chat/download/{id} — returns a PDF Blob. */
  async download(conversationId, { signal } = {}) {
    const controller = new AbortController();
    let timedOut = false;
    const timer = setTimeout(() => {
      timedOut = true;
      controller.abort();
    }, TIMEOUTS.download);

    const forwardAbort = () => controller.abort();
    if (signal) {
      if (signal.aborted) controller.abort();
      else signal.addEventListener("abort", forwardAbort, { once: true });
    }

    let response;
    try {
      response = await fetch(this.endpoint(`/api/chat/download/${conversationId}`), {
        headers: { Accept: "application/pdf" },
        cache: "no-store",
        credentials: "omit",
        signal: controller.signal,
      });
    } catch (error) {
      if (timedOut) {
        throw new ApiError("Downloading the PDF timed out.", { kind: "timeout" });
      }
      if (error?.name === "AbortError") {
        throw new ApiError("Download cancelled.", { kind: "aborted" });
      }
      throw new ApiError(`Can't reach the chat2pdf API at ${this.baseUrl}.`, {
        kind: "network",
        hint: hintForNetwork(this.baseUrl),
      });
    } finally {
      clearTimeout(timer);
      signal?.removeEventListener?.("abort", forwardAbort);
    }

    if (!response.ok) {
      const payload = await readPayload(response);
      throw new ApiError(
        response.status === 404
          ? "That PDF is no longer on the server."
          : messageFromPayload(payload, response),
        {
          status: response.status,
          details: detailsFromPayload(payload),
          hint:
            response.status === 404
              ? "Convert the share link again to create a fresh copy."
              : hintForStatus(response.status),
        },
      );
    }

    const blob = await response.blob();
    const contentType = response.headers.get("content-type") || "";
    if (blob.size === 0) {
      throw new ApiError("The API returned an empty PDF.", { kind: "parse" });
    }
    if (!contentType.includes("pdf") && !(await looksLikePdf(blob))) {
      throw new ApiError("The API returned something that isn't a PDF.", { kind: "parse" });
    }

    return blob;
  }

  /** GET /api/chat/history */
  async history(page = 1, pageSize = 20) {
    const payload = await this.request(
      `/api/chat/history?page=${encodeURIComponent(page)}&pageSize=${encodeURIComponent(pageSize)}`,
      { timeoutMs: TIMEOUTS.history },
    );

    const items = Array.isArray(payload?.data) ? payload.data : [];
    return {
      items: items.map((item) => ({
        conversationId: Number(item.id),
        pdfName: String(item.pdfName || "conversation"),
        link: String(item.shareableLink || ""),
        createdAt: item.createdAt || null,
        totalMessages: Number(item.totalMessages) || 0,
        fileSize: Number(item.fileSize) || 0,
        userNotes: String(item.userNotes || ""),
      })),
      pagination: payload?.pagination || null,
    };
  }
}

async function looksLikePdf(blob) {
  try {
    const header = new Uint8Array(await blob.slice(0, 5).arrayBuffer());
    return header[0] === 0x25 && header[1] === 0x50 && header[2] === 0x44 && header[3] === 0x46;
  } catch {
    return false;
  }
}
