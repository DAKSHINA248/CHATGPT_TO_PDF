import { pdfFileName } from "./format.js";

/**
 * Save a PDF blob through chrome.downloads, falling back to a normal anchor
 * download when the API is unavailable (e.g. running the page outside Chrome).
 * @returns {Promise<{downloadId: number|null, fileName: string}>}
 */
export async function savePdfBlob(blob, name) {
  if (!(blob instanceof Blob) || blob.size === 0) {
    throw new Error("No PDF data was received.");
  }

  const fileName = pdfFileName(name);
  const objectUrl = URL.createObjectURL(blob);

  try {
    if (chrome?.downloads?.download) {
      const downloadId = await new Promise((resolve, reject) => {
        chrome.downloads.download(
          {
            url: objectUrl,
            filename: fileName,
            saveAs: false,
            conflictAction: "uniquify",
          },
          (id) => {
            const error = chrome.runtime.lastError;
            if (error) reject(new Error(error.message));
            else resolve(id);
          },
        );
      });
      return { downloadId, fileName };
    }

    const anchor = document.createElement("a");
    anchor.href = objectUrl;
    anchor.download = fileName;
    anchor.rel = "noopener";
    document.body.appendChild(anchor);
    anchor.click();
    anchor.remove();
    return { downloadId: null, fileName };
  } finally {
    // Chrome has already copied the blob by now; keep the URL alive briefly for safety.
    setTimeout(() => URL.revokeObjectURL(objectUrl), 120_000);
  }
}

/** Reveal a completed download in the OS file manager. */
export function showInFolder(downloadId) {
  if (!Number.isFinite(Number(downloadId)) || !chrome?.downloads?.show) return false;
  try {
    chrome.downloads.show(Number(downloadId));
    return true;
  } catch {
    return false;
  }
}

/** Ask Chrome for the final file name of a download (best effort). */
export async function downloadFileName(downloadId) {
  if (!Number.isFinite(Number(downloadId)) || !chrome?.downloads?.search) return "";
  try {
    const items = await new Promise((resolve) => {
      chrome.downloads.search({ id: Number(downloadId) }, (results) => {
        resolve(Array.isArray(results) ? results : []);
      });
    });
    return items[0]?.filename || "";
  } catch {
    return "";
  }
}
