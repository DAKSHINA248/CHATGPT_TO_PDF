using ChatGptToPdf.API.Services.Implementations;
using Xunit;

namespace ChatGptToPdf.Tests
{
    /// <summary>
    /// Covers the chat-name extraction used to prefill the PDF name field, against the
    /// shapes observed on real share pages (title tag, og:title meta, reader headers).
    /// </summary>
    public class ChatNameExtractionTests
    {
        [Theory]
        [InlineData(
            "<html><head><title>ChatGPT - Remote Desktop Brainstorming</title>" +
            "<meta property=\"og:title\" content=\"Check out this chat\"/></head></html>",
            "Remote Desktop Brainstorming")]
        // og:title is only used when the title tag holds nothing usable.
        [InlineData(
            "<html><head><title>ChatGPT</title>" +
            "<meta property=\"og:title\" content=\"Elf Maiden and Riders\"/></head></html>",
            "Elf Maiden and Riders")]
        // og:title variants: content-first attribute order works too.
        [InlineData(
            "<html><head><title></title>" +
            "<meta content=\"SQL Server Assignment Help\" property=\"og:title\"/></head></html>",
            "SQL Server Assignment Help")]
        [InlineData(
            "<html><head><title>ChatGPT - C# Assignment Help</title></head></html>",
            "C# Assignment Help")]
        // Prefixed provider chrome and alternative separators are stripped.
        [InlineData("<html><head><title>Martian Colony Concept Art | ChatGPT</title></head></html>", "Martian Colony Concept Art")]
        [InlineData("<html><head><title>Request Denied - ChatGPT</title></head></html>", "Request Denied")]
        // A bare provider title is not a usable name.
        [InlineData("<html><head><title>ChatGPT</title></head></html>", null)]
        [InlineData("<html><head><title></title></head></html>", null)]
        [InlineData("", null)]
        public void ExtractChatNameFromHtml_UsesTitleTagFirst(string html, string? expected)
        {
            var name = ChatService.ExtractChatNameFromHtml(html);
            Assert.Equal(expected, name);
        }

        [Fact]
        public void CleanChatName_CollapsesWhitespaceAndCapsLength()
        {
            var longTitle = new string('x', 150);
            var cleaned = ChatService.CleanChatName($"  {longTitle}  ");

            Assert.NotNull(cleaned);
            Assert.Equal(100, cleaned!.Length);
        }
    }
}
