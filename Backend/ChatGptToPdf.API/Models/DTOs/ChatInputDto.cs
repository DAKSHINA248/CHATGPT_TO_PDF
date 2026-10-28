using System.ComponentModel.DataAnnotations;
using ChatGptToPdf.API.Models.Enums;

namespace ChatGptToPdf.API.Models.DTOs
{
    public class ChatInputDto
    {
        [Required]
        [Url(ErrorMessage = "Please enter a valid URL")]
        public string ShareableLink { get; set; } = string.Empty;

        [Required]
        [MaxLength(200)]
        public string PdfName { get; set; } = string.Empty;

        [MaxLength(1000)]
        public string? UserNotes { get; set; }

        public List<ChatMessageInputDto>? Messages { get; set; }
    }

    public class ChatMessageInputDto
    {
        [Required]
        public string Sender { get; set; } = string.Empty;

        [Required]
        public string Content { get; set; } = string.Empty;

        public DateTime? Timestamp { get; set; }
    }
}