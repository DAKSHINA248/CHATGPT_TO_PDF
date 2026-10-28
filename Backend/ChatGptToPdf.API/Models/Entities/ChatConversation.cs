using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ChatGptToPdf.API.Models.Entities
{
    public class ChatConversation
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public int Id { get; set; }

        [Required]
        [MaxLength(200)]
        public string PdfName { get; set; } = string.Empty;

        [Required]
        [MaxLength(500)]
        public string ShareableLink { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public int TotalMessages { get; set; }

        public long? FileSize { get; set; }

        [MaxLength(500)]
        public string? PdfPath { get; set; }

        [MaxLength(1000)]
        public string? UserNotes { get; set; }

        // Navigation property - one conversation has many messages
        public virtual ICollection<Message> Messages { get; set; } = new List<Message>();
    }
}