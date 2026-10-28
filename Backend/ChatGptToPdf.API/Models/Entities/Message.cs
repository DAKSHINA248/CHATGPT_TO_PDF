using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using ChatGptToPdf.API.Models.Enums;

namespace ChatGptToPdf.API.Models.Entities
{
    public class Message
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public int Id { get; set; }

        [Required]
        public int ConversationId { get; set; }

        [ForeignKey("ConversationId")]
        public virtual ChatConversation Conversation { get; set; } = null!;

        [Required]
        public SenderType SenderType { get; set; }

        [Required]
        public string MessageContent { get; set; } = string.Empty;

        public int MessageOrder { get; set; }

        public DateTime Timestamp { get; set; } = DateTime.UtcNow;

        // Optional: Store original ChatGPT message ID
        [MaxLength(100)]
        public string? MessageId { get; set; }
    }
}