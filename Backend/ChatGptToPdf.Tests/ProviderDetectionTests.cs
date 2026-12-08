using ChatGptToPdf.API.Models.Enums;
using ChatGptToPdf.API.Services.Extraction;
using ChatGptToPdf.API.Services.Helpers;
using ChatGptToPdf.API.Services.Implementations;
using Xunit;

namespace ChatGptToPdf.Tests
{
    /// <summary>
    /// Provider detection is what routes a pasted link to the right extractor; these rules are
    /// shared by validation, extraction and the PDF theme, so they are pinned here.
    /// </summary>
    public class ProviderDetectionTests
    {
        [Theory]
        [InlineData("https://chatgpt.com/share/6a797bb8-4dfc-83e8-a9e3-711d892d470d", ConversationProvider.ChatGpt)]
        [InlineData("https://chatgpt.com/c/abc123", ConversationProvider.ChatGpt)]
        [InlineData("https://chat.openai.com/share/abc123", ConversationProvider.ChatGpt)]
        [InlineData("https://gemini.google.com/share/7dae24c9ff47", ConversationProvider.Gemini)]
        [InlineData("https://share.gemini.google/sOwX9INpWrQl", ConversationProvider.Gemini)]
        [InlineData("https://grok.com/share/bGVnYWN5LWNvcHk_f9a94885-cc21-4cb1-a478-807262e885e2", ConversationProvider.Grok)]
        [InlineData("https://grok.com/c/abc-123", ConversationProvider.Grok)]
        public void TryDetect_RoutesShareLinksToTheirProvider(string link, ConversationProvider expected)
        {
            Assert.True(ConversationProviders.TryDetect(link, out var provider, out var error), error);
            Assert.Equal(expected, provider);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("not a link")]
        [InlineData("ftp://grok.com/share/abc")]
        [InlineData("https://example.com/share/abc")]
        [InlineData("https://chatgpt.com/")]
        [InlineData("https://grok.com/")]
        [InlineData("https://gemini.google.com/")]
        public void TryDetect_RejectsLinksWithoutASharedConversation(string? link)
        {
            Assert.False(ConversationProviders.TryDetect(link, out _, out var error));
            Assert.False(string.IsNullOrWhiteSpace(error));
        }

        [Fact]
        public void IsTrustedHost_AllowsProviderRedirectsOnly()
        {
            Assert.True(ConversationProviders.IsTrustedHost(ConversationProvider.Gemini, "gemini.google.com"));
            Assert.True(ConversationProviders.IsTrustedHost(ConversationProvider.Gemini, "share.gemini.google"));
            Assert.True(ConversationProviders.IsTrustedHost(ConversationProvider.Grok, "grok.com"));
            Assert.True(ConversationProviders.IsTrustedHost(ConversationProvider.ChatGpt, "chatgpt.com"));

            Assert.False(ConversationProviders.IsTrustedHost(ConversationProvider.Gemini, "grok.com"));
            Assert.False(ConversationProviders.IsTrustedHost(ConversationProvider.Grok, "example.com"));
            Assert.False(ConversationProviders.IsTrustedHost(ConversationProvider.ChatGpt, "evilchatgpt.com"));
        }

        [Fact]
        public void CleanChatName_StripsGrokShareSuffix()
        {
            Assert.Equal("LINUX-RH-PART1", ChatService.CleanChatName("LINUX-RH-PART1 | Shared Grok Conversation"));
        }

        [Fact]
        public void CleanChatName_StillStripsChatGptBranding()
        {
            Assert.Equal("C# - PART1", ChatService.CleanChatName("C# - PART1"));
            Assert.Equal("Weekly plan", ChatService.CleanChatName("ChatGPT - Weekly plan"));
            Assert.Null(ChatService.CleanChatName("Grok"));
        }
    }

    /// <summary>
    /// The document header identifies the provider, and the ChatGPT-only quiz treatment never
    /// rewrites Gemini/Grok numbered lists.
    /// </summary>
    public class ProviderDocumentTests
    {
        private static List<ChatMessage> NumberedListConversation() => new()
        {
            new ChatMessage
            {
                SenderType = SenderType.User,
                Content = "Which of the following should I learn first?\n\n1. Command Line\n2. Users and permissions\n3. Processes"
            },
            new ChatMessage
            {
                SenderType = SenderType.Assistant,
                Content = "Start with the command line.\n\n1. Command Line\n2. Users and groups\n3. Processes and services"
            }
        };

        [Fact]
        public void GrokDocument_NamesTheProvider()
        {
            var html = ConversationHtmlRenderer.RenderDocument(
                "Linux notes",
                "Grok",
                NumberedListConversation(),
                MarkdownTheme.Grok,
                new Dictionary<string, byte[]>(),
                null,
                "https://grok.com/share/example");

            Assert.Contains("Shared Grok conversation", html);
            Assert.Contains("LINUX", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Shared ChatGPT conversation", html);
        }

        [Fact]
        public void GeminiDocument_NamesTheProvider()
        {
            var html = ConversationHtmlRenderer.RenderDocument(
                "Linux notes",
                "Gemini",
                NumberedListConversation(),
                MarkdownTheme.Gemini,
                new Dictionary<string, byte[]>(),
                null,
                "https://gemini.google.com/share/example");

            Assert.Contains("Shared Gemini conversation", html);
            Assert.DoesNotContain("Shared Grok conversation", html);
        }

        [Fact]
        public void GrokDocument_DoesNotTurnPlainNumberedListsIntoAQuiz()
        {
            var html = ConversationHtmlRenderer.RenderDocument(
                "Linux notes",
                "Grok",
                NumberedListConversation(),
                MarkdownTheme.Grok,
                new Dictionary<string, byte[]>(),
                null);

            Assert.DoesNotContain("Answer not confirmed in conversation", html);
            Assert.DoesNotContain("<div class=\"cf-quiz-panel", html);
        }

        [Fact]
        public void ChatGPTDocument_KeepsQuizDetection()
        {
            var messages = new List<ChatMessage>
            {
                new ChatMessage
                {
                    SenderType = SenderType.User,
                    Content = "Which of the following is correct?\n\nA. Alpha\nB. Beta\nC. Gamma"
                },
                new ChatMessage
                {
                    SenderType = SenderType.Assistant,
                    Content = "The correct answer is B."
                }
            };

            var html = ConversationHtmlRenderer.RenderDocument(
                "Quiz",
                "ChatGPT",
                messages,
                MarkdownTheme.ChatGPT,
                new Dictionary<string, byte[]>(),
                null);

            Assert.Contains("<div class=\"cf-quiz-panel", html);
        }
    }
}
