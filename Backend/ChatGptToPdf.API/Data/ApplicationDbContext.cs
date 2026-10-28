using Microsoft.EntityFrameworkCore;
using ChatGptToPdf.API.Models.Entities;
using ChatGptToPdf.API.Data.Configurations;

namespace ChatGptToPdf.API.Data
{
    public class ApplicationDbContext : DbContext
    {
        public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
            : base(options)
        {
        }

        public DbSet<ChatConversation> ChatConversations { get; set; }
        public DbSet<Message> Messages { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // Apply entity configurations
            modelBuilder.ApplyConfiguration(new ChatConversationConfiguration());
            modelBuilder.ApplyConfiguration(new MessageConfiguration());
        }
    }
}