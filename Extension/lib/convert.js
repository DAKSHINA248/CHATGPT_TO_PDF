import { Chat2PdfApi } from "./api.js";
import { savePdfBlob } from "./download.js";

/**
 * Thin orchestration layer around the API that both the popup and the full
 * converter page share.
 */
export class Converter {
  constructor(settings) {
    this.settings = settings;
    this.api = new Chat2PdfApi(settings.baseUrl);
  }

  updateSettings(settings) {
    this.settings = settings;
    this.api = new Chat2PdfApi(settings.baseUrl);
  }

  health() {
    return this.api.health();
  }

  preview(link) {
    return this.api.preview(link);
  }

  history(page = 1, pageSize = 20) {
    return this.api.history(page, pageSize);
  }

  async generate({ link, pdfName, userNotes = "", messages = null }) {
    return this.api.process({ link, pdfName, userNotes, messages });
  }

  /** Download a generated PDF and hand it to the browser's download manager. */
  async save(result) {
    if (!result?.conversationId) {
      throw new Error("There is no generated PDF to download.");
    }
    const blob = await this.api.download(result.conversationId);
    return savePdfBlob(blob, result.pdfName);
  }

  /** Re-download an older conversation by id. */
  async saveById(conversationId, pdfName) {
    const blob = await this.api.download(conversationId);
    return savePdfBlob(blob, pdfName);
  }
}
