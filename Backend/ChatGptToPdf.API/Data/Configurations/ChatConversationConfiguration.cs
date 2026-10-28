using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ChatGptToPdf.API.Models.Entities;

namespace ChatGptToPdf.API.Data.Configurations
{
    public class ChatConversationConfiguration : IEntityTypeConfiguration<ChatConversation>
    {
        public void Configure(EntityTypeBuilder<ChatConversation> builder)
        {
            // Index for faster lookups
            builder.HasIndex(c => c.ShareableLink);

            // Index for sorting by creation date
            builder.HasIndex(c => c.CreatedAt);

            // Configure properties
            builder.Property(c => c.PdfName)
                   .IsRequired()
                   .HasMaxLength(200);

            builder.Property(c => c.ShareableLink)
                   .IsRequired()
                   .HasMaxLength(500);

            builder.Property(c => c.CreatedAt)
                   .HasDefaultValueSql("GETUTCDATE()");

            // Configure relationship with Messages
            builder.HasMany(c => c.Messages)
                   .WithOne(m => m.Conversation)
                   .HasForeignKey(m => m.ConversationId)
                   .OnDelete(DeleteBehavior.Cascade);
        }
    }
}