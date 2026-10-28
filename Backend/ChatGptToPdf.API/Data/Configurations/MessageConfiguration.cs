using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ChatGptToPdf.API.Models.Entities;

namespace ChatGptToPdf.API.Data.Configurations
{
    public class MessageConfiguration : IEntityTypeConfiguration<Message>
    {
        public void Configure(EntityTypeBuilder<Message> builder)
        {
            // Configure properties
            builder.Property(m => m.MessageContent)
                   .IsRequired()
                   .HasColumnType("nvarchar(max)"); // For large messages

            // Ensure message order is unique per conversation
            builder.HasIndex(m => new { m.ConversationId, m.MessageOrder })
                   .IsUnique();

            // Index for sorting messages
            builder.HasIndex(m => m.Timestamp);

            builder.Property(m => m.Timestamp)
                   .HasDefaultValueSql("GETUTCDATE()");
        }
    }
}