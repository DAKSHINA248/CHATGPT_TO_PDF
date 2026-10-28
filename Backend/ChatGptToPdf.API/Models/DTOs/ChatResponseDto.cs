namespace ChatGptToPdf.API.Models.DTOs
{
    public class ChatResponseDto
    {
        public int ConversationId { get; set; }
        public string PdfName { get; set; } = string.Empty;
        public string PdfPath { get; set; } = string.Empty;
        public int TotalMessages { get; set; }
        public DateTime CreatedAt { get; set; }
        public long FileSize { get; set; }
        public string DownloadUrl { get; set; } = string.Empty;
    }
}