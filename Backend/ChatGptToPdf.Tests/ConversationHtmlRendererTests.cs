using Xunit;
using ChatGptToPdf.API.Models.Enums;
using ChatGptToPdf.API.Services.Helpers;

namespace ChatGptToPdf.Tests
{
    public class ConversationHtmlRendererTests
    {
        private static string Render(string content, string provider = "ChatGPT")
        {
            var messages = new List<ChatMessage>
            {
                new() { SenderType = SenderType.User, Content = "What is C# threading?" },
                new() { SenderType = SenderType.Assistant, Content = content, Timestamp = DateTime.UtcNow }
            };
            return ConversationHtmlRenderer.RenderDocument("Test", provider, messages, MarkdownTheme.ChatGPT, new Dictionary<string, byte[]>(), null);
        }

        // 12. plain text
        [Fact]
        public void Plain_text_is_rendered_as_escaped_paragraph()
        {
            var html = Render("Hello conductor.");
            Assert.Contains("Hello conductor.", html);
            Assert.Contains("cf-p", html);
        }

        [Fact]
        public void A_long_message_that_looks_like_a_quiz_keeps_its_later_content()
        {
            var body = string.Join(" ", Enumerable.Repeat("This sentence explains the internals in more detail.", 40));
            var content = "Which of the following is correct?\n\nA) First option\nB) Second option\n\n" + body +
                          "\n\nThe closing paragraph must stay in the document.";

            var html = Render(content);

            Assert.Contains("The closing paragraph must stay in the document.", html);
        }

        // 12. script injection must never enter the document unescaped
        [Fact]
        public void Untrusted_html_is_form_escaped_never_executed()
        {
            var html = Render("<script>alert('x')</script><img src=x onerror=alert(2)>");

            // The angle brackets of malicious input become entities: the text is displayed,
            // not executed. (Script tags are also banned structurally by the pipeline and the
            // Playwright context aborts every network request.)
            Assert.DoesNotContain("<script>", html);
            Assert.Contains("&lt;script&gt;", html);
            Assert.DoesNotContain("<img ", html);
            Assert.Contains("&lt;img ", html);
        }

        // 12. markdown headings
        [Fact]
        public void Markdown_headings_render_with_the_designed_hierarchy()
        {
            var html = Render("# Big title\n## Section\n### Subsection");
            Assert.Contains("c-h1", html);
            Assert.Contains("c-h1-bar", html);
            Assert.Contains("c-h2", html);
            Assert.Contains("c-h3", html);
            Assert.DoesNotContain("# Big title", html);
        }

        // 12. nested lists
        [Fact]
        public void Nested_list_items_get_indentation_levels()
        {
            var html = Render("- top level\n  - nested once\n      - deeply nested");
            Assert.Contains("padding-left:0pt", html);
            Assert.Contains("padding-left:14pt", html);
            Assert.Contains("padding-left:28pt", html);
        }

        // 12. tables with long content
        [Fact]
        public void Tables_render_with_header_stripes_and_overflow_safety()
        {
            var html = Render("| Col a | Col b |\n| --- | --- |\n| one | word url-word-lorem-ipsum-dolor-sit-amet-consectetur |");
            Assert.Contains("c-table", html);
            Assert.Contains("<th>Col a</th>", html);
            Assert.Contains("c-stripe", html);
        }

        // 12. code blocks and fences containing html/jsx/xml examples
        [Fact]
        public void Html_jsx_examples_inside_code_fences_stay_visible_code()
        {
            var code = "<div class=\"card\"><span>literal JSX</span></div>";
            var html = Render($"```html\n{code}\n```");

            // The code body prints the escaped source (syntax spans may split the text),
            // which displays as the original text.
            Assert.Contains("&lt;span&gt;literal JSX&lt;/span&gt;", html);
            Assert.Contains("&quot;card&quot;", html);
            // And it is not turned into real elements in the document.
            Assert.DoesNotContain("<span>literal JSX</span>", html);
            Assert.DoesNotContain("<div class=\"card\">", html);
            Assert.Contains("c-code", html);
        }

        // 12. grid and column layouts
        [Fact]
        public void Grid_components_become_real_css_grid_layouts()
        {
            var grid = "<grid columns=\"3\"><box><title>Thread 1</title></box><box><title>Thread 2</title></box><box><title>Thread 3</title></box></grid>";
            var html = Render(grid);

            Assert.Contains("c-grid", html);
            Assert.Contains("grid-template-columns:repeat(3,1fr)", html);
            Assert.Contains("Thread 1", html);
            // Every thread card keeps its titled card, not a printed tag.
            Assert.DoesNotContain("<grid", html);
            Assert.DoesNotContain("<box", html);
        }

        // 12. cards and dividers
        [Fact]
        public void Cards_keep_backgrounds_borders_and_dividers_stay_hairlines()
        {
            var html = Render("<box background=\"#ECFDF5\" border={size:2,color:'#10A37F'} radius=\"xl\">card body</box><divider />");
            Assert.Contains("background:#ECFDF5", html);
            Assert.Contains("border:2pt solid #10A37F", html);
            Assert.Contains("border-radius:10pt", html);
            Assert.Contains("c-divider", html);
        }

        // 12. rows honour flex weights
        [Fact]
        public void Flex_rows_become_side_by_side_columns()
        {
            var html = Render("<row><text flex={1}>left</text><text flex={2}>right</text></row>");
            Assert.Contains("c-row", html);
            Assert.Contains("flex:1 1 0%", html);
            Assert.Contains("flex:2 1 0%", html);
        }

        // 12. diagrams with arrows and labels
        [Fact]
        public void Diagram_icons_and_labels_render_without_markup_noise()
        {
            var html = Render("<box align=\"center\"><title>C# Process</title><icon name=\"arrow-down\" /><text>One application process</text></box>");
            Assert.Contains("C# Process", html);
            // The icon declaration never leaks: the registered arrow-down renders as the
            // document's inline SVG icon set (no raw unicode arrow, no declaration markup).
            Assert.DoesNotContain("<icon", html);
            Assert.DoesNotContain("\u2193", html);
            Assert.Contains("<svg", html);
        }

        // 12. nested list answer hint and radio options
        [Fact]
        public void Radios_never_repeat_their_option_letter()
        {
            var html = Render("<radio-group><radio value=\"A\">A. Hello, Satya!</radio><radio value=\"B\">B. No</radio></radio-group>");
            Assert.DoesNotContain("A. A.", html);
            Assert.DoesNotContain("B. B.", html);
            Assert.Contains("Hello, Satya!", html);
        }

        // 12. answer hints render as a green pill, never as a raw conditional
        [Fact]
        public void Answer_hints_render_instead_of_template_directives()
        {
            var html = Render("{#if answer===\"B\"}explanation{/if}\n{#if answer===\"\"}fallback{/if}");
            Assert.Contains("Correct answer:", html);
            Assert.DoesNotContain("{#if", html);
        }

        // 12. special characters and unicode survive
        [Fact]
        public void Unicode_and_special_characters_survive_export()
        {
            var html = Render("Symbols: ✦ → ✓ 😀réf α β 多语言 emoji & < > \" quotes");
            Assert.Contains("✦", html);
            Assert.Contains("\u2192", html);
            Assert.Contains("\uD83D\uDE00", html);
            Assert.Contains("多语言", html);
            Assert.Contains("α", html);
            Assert.DoesNotContain(" < > \" quotes", html); // the raw angle brackets are escaped
        }

        // 12. long urls and paragraphs do not overflow the page
        [Fact]
        public void Long_urls_get_overflow_guards()
        {
            var html = Render($"[doc](https://learn.microsoft.com/{"very/long/path".PadRight(120, 'x')}/end)");
            Assert.Contains("cf-mdlink", html);
            Assert.Contains("overflow-wrap: anywhere", html);
        }

        // 12. images: resolved image and failure fallback
        [Fact]
        public void Resolved_images_embed_as_data_uris()
        {
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
            var images = new Dictionary<string, byte[]> { ["https://example.com/diagram.png"] = png };
            var messages = new List<ChatMessage>
            {
                new()
                {
                    SenderType = SenderType.Assistant,
                    Content = "<AsyncImage src=\"https://example.com/diagram.png\" query=\"process diagram\" />"
                }
            };
            var html = ConversationHtmlRenderer.RenderDocument("Test", "ChatGPT", messages, MarkdownTheme.ChatGPT, images, null);

            Assert.StartsWith("data:image/png;base64,", Slice(html, "src=\""));
            Assert.Contains("alt=\"process diagram\"", html);
        }

        [Fact]
        public void Unresolved_images_render_a_clean_fallback_and_report()
        {
            string? reported = null;
            var messages = new List<ChatMessage>
            {
                new()
                {
                    SenderType = SenderType.Assistant,
                    Content = "<AsyncImage src=\"https://private.invalid/image.png?sig=secrettoken123\" query=\"salary update\" />"
                }
            };
            var html = ConversationHtmlRenderer.RenderDocument(
                "Test", "ChatGPT", messages, MarkdownTheme.ChatGPT, new Dictionary<string, byte[]>(),
                message => reported = message);

            Assert.Contains("Image unavailable", html);
            Assert.Contains("salary update", html);
            // Report the failure through the logging callback...
            Assert.NotNull(reported);
            Assert.Contains("Image not embedded in PDF", reported);
            // ...and never leak signature/query credentials into the document or log.
            Assert.DoesNotContain("secrettoken123", html);
            Assert.DoesNotContain("secrettoken123", reported);
        }

        // 12. outline links map to message anchors
        [Fact]
        public void Outline_links_match_question_anchors()
        {
            var messages = new List<ChatMessage>
            {
                new() { SenderType = SenderType.User, Content = "First question" },
                new() { SenderType = SenderType.Assistant, Content = "First answer" },
                new() { SenderType = SenderType.User, Content = "Second question" },
                new() { SenderType = SenderType.Assistant, Content = "Second answer" }
            };
            var html = ConversationHtmlRenderer.RenderDocument("Test", "ChatGPT", messages, MarkdownTheme.ChatGPT, new Dictionary<string, byte[]>(), null);

            Assert.Contains("href=\"#question-0\"", html);
            Assert.Contains("href=\"#question-2\"", html);
            Assert.Contains("id=\"question-0\"", html);
            Assert.Contains("id=\"question-2\"", html);
            // No raw markdown symbols leak into outline titles.
            Assert.DoesNotContain("**First question**", html);
        }

        // 12. gemini theme switches the palette and badge
        [Fact]
        public void Gemini_theme_uses_the_gemini_palette_and_badge()
        {
            var html = Render("answer", "Gemini");
            Assert.Contains("Gemini", html);
            Assert.Contains("Gemini 2.0", html);
            // The recurring page footer is rendered by Chromium itself: it carries only the
            // date and page number, never provider branding.
            var footer = ConversationDocumentHtml.FooterTemplate("Gemini");
            Assert.DoesNotContain("Exported", footer);
            Assert.DoesNotContain("Gemini", footer);
            Assert.Contains("pageNumber", footer);
        }

        private static string Slice(string html, string marker)
        {
            var start = html.IndexOf(marker, StringComparison.Ordinal);
            if (start < 0) return string.Empty;
            start += marker.Length;
            var end = html.IndexOf('"', start);
            return end < 0 ? string.Empty : html[start..end];
        }
    }
}
