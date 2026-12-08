using ChatGptToPdf.API.Services.Helpers;

namespace ChatGptToPdf.API.Services.Interfaces
{
    public interface IPdfGeneratorService
    {
        /// <summary>
        /// Generates a PDF from chat messages. <paramref name="sharedUrl"/> is the original
        /// shared conversation URL, printed in the document header.
        /// </summary>
        Task<byte[]> GeneratePdfAsync(
            List<ChatMessage> messages,
            string pdfName,
            string provider = "ChatGPT",
            string? sharedUrl = null);
        
        /// <summary>
        /// Saves PDF to file system
        /// </summary>
        Task<string> SavePdfAsync(byte[] pdfBytes, string pdfName);
        
        /// <summary>
        /// Generates and saves PDF in one operation
        /// </summary>
        Task<(byte[] PdfData, string FilePath)> GenerateAndSavePdfAsync(
            List<ChatMessage> messages, 
            string pdfName,
            string provider = "ChatGPT",
            string? sharedUrl = null);
    }
}