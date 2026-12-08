using ChatGptToPdf.API.Models.Enums;
using ChatGptToPdf.API.Services.Helpers;
using Xunit;

namespace ChatGptToPdf.Tests
{
    /// <summary>
    /// Guards the extraction boundary: page markup must never reach the conversation model,
    /// while literal HTML that a user shared inside a code block must survive verbatim.
    /// </summary>
    public class ConversationExtractionTests
    {
        [Fact]
        public void Rendered_page_markup_is_reduced_to_readable_markdown()
        {
            // A slice of ChatGPT's rendered DOM: hydration comments, class names, a copy
            // control, a code block and a heading.
            const string content = """
                <!--[--><div class="x12ofw9d"><!--[f1--><!--[-->Notice that <!--]--><strong><!--[-->JIT is lazy<!--]--></strong><!--]--></div><!--]-->
                <!--[--><div class="x1n2onr6"><span data-message-content-controls=""><svg><use href="#copy"></use></svg></span>
                <div><span>csharp</span></div>
                <pre class="x193iq5w"><code data-code-language="csharp">int x = 10;
                Console.WriteLine(x);</code></pre></div><!--]-->
                <h1 class="x1ll2q23">What is IL?</h1>
                """;

            var cleaned = ConversationContentCleaner.Clean(content);

            Assert.DoesNotContain("<!--", cleaned);
            Assert.DoesNotContain("class=", cleaned);
            Assert.DoesNotContain("<div", cleaned);
            Assert.DoesNotContain("<pre", cleaned);
            Assert.DoesNotContain("<svg", cleaned);
            Assert.DoesNotContain("use href", cleaned);

            Assert.Contains("**JIT is lazy**", cleaned);
            Assert.Contains("# What is IL?", cleaned);
            Assert.Contains("```csharp", cleaned);
            Assert.Contains("int x = 10;\nConsole.WriteLine(x);", cleaned);
        }

        [Fact]
        public void Html_shared_inside_a_code_block_is_preserved_verbatim()
        {
            const string content = """
                Here is the markup you asked about:

                ```html
                <div class="example"><!-- a real comment the user wrote --></div>
                ```
                """;

            var cleaned = ConversationContentCleaner.Clean(content);

            Assert.Contains("<div class=\"example\"><!-- a real comment the user wrote --></div>", cleaned);
            Assert.Equal(content.Trim(), cleaned.Trim());
        }

        [Fact]
        public void Inline_code_is_not_treated_as_page_markup()
        {
            const string content = "Use `<div class=\"card\">` to wrap the block.";

            Assert.False(ConversationContentCleaner.ContainsMarkupOutsideCode(content));
            Assert.Equal(content, ConversationContentCleaner.Clean(content));
        }

        [Fact]
        public void Genuine_prose_with_angle_brackets_is_untouched()
        {
            const string content = "Generic types such as List<T> and comparisons like 3 < 5 are unaffected.";

            Assert.False(ConversationContentCleaner.ContainsMarkupOutsideCode(content));
            Assert.Equal(content, ConversationContentCleaner.Clean(content));
        }

        [Fact]
        public void Reader_fragment_without_roles_is_rejected_by_validation()
        {
            // What the reader-proxy fallback used to return: a mid-sentence slice of the page,
            // all labelled as user turns, with no conversation structure.
            var messages = new List<ChatMessage>
            {
                new() { SenderType = SenderType.User, Content = "r Project\n\n↓\n\nDownload JSON Library" },
                new() { SenderType = SenderType.User, Content = "r computer downloads it from the repository" }
            };

            var validation = ConversationValidator.Validate(messages);

            Assert.False(validation.IsValid);
            Assert.Contains(validation.Errors, error => error.Contains("no assistant responses"));
        }

        [Fact]
        public void Markup_laden_extraction_fails_validation()
        {
            var messages = new List<ChatMessage>
            {
                new() { SenderType = SenderType.User, Content = "write C# code" },
                new()
                {
                    SenderType = SenderType.Assistant,
                    Content = "<!--]--><div class=\"x12ofw9d\">Step 2</div><!--]-->"
                }
            };

            var validation = ConversationValidator.Validate(messages);

            Assert.False(validation.IsValid);
            Assert.Contains(validation.Errors, error =>
                error.Contains("message 2") &&
                (error.Contains("HTML comment") || error.Contains("page markup")));
        }

        [Fact]
        public void Valid_conversation_passes_and_counts_roles()
        {
            var messages = new List<ChatMessage>
            {
                new() { SenderType = SenderType.User, Content = "Explain IL." },
                new() { SenderType = SenderType.Assistant, Content = "IL is the intermediate language." }
            };

            var validation = ConversationValidator.EnsureValid(messages);

            Assert.Equal(2, validation.TotalMessages);
            Assert.Equal(1, validation.UserCount);
            Assert.Equal(1, validation.AssistantCount);
        }

        [Fact]
        public void Inline_code_inside_bold_is_still_rendered_as_code()
        {
            var html = ConversationHtmlRenderer.RenderDocument(
                "Title",
                "ChatGPT",
                new List<ChatMessage>
                {
                    new() { SenderType = SenderType.User, Content = "Explain the project file" },
                    new()
                    {
                        SenderType = SenderType.Assistant,
                        Content = "The **`.csproj` is more powerful than `package.json`** in this case."
                    }
                },
                MarkdownTheme.ChatGPT,
                new Dictionary<string, byte[]>(),
                null,
                "https://chatgpt.com/share/example",
                new DateTime(2026, 11, 14, 11, 0, 0));

            Assert.Contains("<b style=", html);
            Assert.Contains("<code class=\"cf-code-inline\">", html);
            Assert.DoesNotContain("`.csproj`", html);
            Assert.DoesNotContain("**", html);
            Assert.Contains("https://chatgpt.com/share/example", html);
            Assert.Contains("Shared ChatGPT conversation", html);
        }

        [Fact]
        public void Empty_message_and_duplicate_message_id_are_reported()
        {
            var messages = new List<ChatMessage>
            {
                new() { SenderType = SenderType.User, Content = "Question", MessageId = "a" },
                new() { SenderType = SenderType.Assistant, Content = "Answer", MessageId = "a" },
                new() { SenderType = SenderType.User, Content = "   " }
            };

            var validation = ConversationValidator.Validate(messages);

            Assert.False(validation.IsValid);
            Assert.Contains(validation.Errors, error => error.Contains("repeats message id"));
            Assert.Contains(validation.Errors, error => error.Contains("empty content"));
        }
    }
}
