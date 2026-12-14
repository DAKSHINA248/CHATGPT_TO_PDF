using System.Text;
using ChatGptToPdf.API.Models.Enums;
using ChatGptToPdf.API.Services.Helpers;
using ChatGptToPdf.API.Services.Implementations;
using ChatGptToPdf.API.Services.Interfaces;
using ChatGptToPdf.API.Services.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ChatGptToPdf.Tests
{
    /// <summary>
    /// The conversation outline shows the printed page of every question. The page number is
    /// read back from the produced PDF, because Chromium does not implement target-counter().
    /// </summary>
    public class OutlinePageNumberTests
    {
        private static List<ChatMessage> TwoQuestions() => new()
        {
            new() { SenderType = SenderType.User, Content = "First question" },
            new() { SenderType = SenderType.Assistant, Content = "First answer" },
            new() { SenderType = SenderType.User, Content = "Second question" },
            new() { SenderType = SenderType.Assistant, Content = "Second answer" }
        };

        [Fact]
        public void Outline_rows_reserve_a_page_slot_even_without_numbers()
        {
            var html = ConversationHtmlRenderer.RenderDocument(
                "Test", "ChatGPT", TwoQuestions(), MarkdownTheme.ChatGPT,
                new Dictionary<string, byte[]>(), null);

            // Two outline rows, each with an empty fixed-width page slot.
            Assert.Equal(2, CountOccurrences(html, "<span class=\"cf-outline-page\"></span>"));
        }

        [Fact]
        public void Outline_rows_show_the_supplied_page_numbers()
        {
            var pages = new Dictionary<int, int> { [0] = 1, [2] = 7 };

            var html = ConversationHtmlRenderer.RenderDocument(
                "Test", "ChatGPT", TwoQuestions(), MarkdownTheme.ChatGPT,
                new Dictionary<string, byte[]>(), null, null, null, null, pages);

            Assert.Contains("<span class=\"cf-outline-page\">1</span>", html);
            Assert.Contains("<span class=\"cf-outline-page\">7</span>", html);
        }

        [Fact]
        public void Page_indexer_reads_the_page_of_every_anchor()
        {
            var pdf = Encoding.Latin1.GetBytes(SyntheticPdf());

            var pages = PdfAnchorPageIndexer.FindAnchorPages(pdf);

            Assert.Equal(3, pages.Count);
            Assert.Equal(1, pages[0]);
            Assert.Equal(2, pages[2]);
            Assert.Equal(3, pages[4]);
        }

        [Fact]
        public void Page_indexer_ignores_documents_without_destinations()
        {
            var pages = PdfAnchorPageIndexer.FindAnchorPages(Encoding.Latin1.GetBytes("%PDF-1.4\n%%EOF"));

            Assert.Empty(pages);
        }

        private static string SyntheticPdf() => string.Join("\n",
            "%PDF-1.4",
            "1 0 obj",
            "<</Type /Catalog /Pages 2 0 R>>",
            "endobj",
            "2 0 obj",
            "<</Type /Pages /Kids [3 0 R 10 0 R 20 0 R] /Count 3>>",
            "endobj",
            "3 0 obj",
            "<</Type /Page /Parent 2 0 R>>",
            "endobj",
            "10 0 obj",
            "<</Type /Page /Parent 2 0 R>>",
            "endobj",
            "20 0 obj",
            "<</Type /Page /Parent 2 0 R>>",
            "endobj",
            "30 0 obj",
            "<</question-0 [3 0 R /XYZ 80 800 0]",
            "/question-2 [10 0 R /XYZ 80 700 0]",
            "/question-4 [20 0 R /XYZ 80 600 0]>>",
            "endobj",
            "%%EOF");

        // End-to-end: the numbers come from real Chromium pagination.
        [Fact]
        public async Task Export_numbers_the_outline_from_the_printed_pages()
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["PdfSettings:AllowedImageHosts:0"] = "openai.invalid.test"
                })
                .Build();

            IPdfGeneratorService generator = new HtmlPdfGeneratorService(
                null!,
                configuration,
                NullLogger<HtmlPdfGeneratorService>.Instance,
                new PlaywrightPdfEngine(new PlaywrightPdfEngine.EngineOptions(2), NullLogger<PlaywrightPdfEngine>.Instance),
                null);

            var messages = new List<ChatMessage>();
            for (var i = 0; i < 6; i++)
            {
                messages.Add(new ChatMessage { SenderType = SenderType.User, Content = $"Question {i}" });
                messages.Add(new ChatMessage
                {
                    SenderType = SenderType.Assistant,
                    Content = string.Join("\n\n", Enumerable.Range(0, 60)
                        .Select(line => $"Paragraph {line} of answer {i}: the conversation keeps going so the outline has to point at more than one page."))
                });
            }

            var pdf = await generator.GeneratePdfAsync(messages, "Outline pages test", "ChatGPT");

            var pages = PdfAnchorPageIndexer.FindAnchorPages(pdf);
            Assert.Equal(messages.Count(message => message.SenderType == SenderType.User), pages.Count);
            Assert.Equal(1, pages[0]);
            // Page numbers never go backwards down the outline, and the document is longer than one page.
            var ordered = pages.OrderBy(entry => entry.Key).Select(entry => entry.Value).ToList();
            Assert.Equal(ordered.OrderBy(page => page), ordered);
            Assert.True(ordered[^1] > 1);
        }

        private static int CountOccurrences(string text, string needle)
        {
            var count = 0;
            var index = 0;
            while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += needle.Length;
            }

            return count;
        }
    }
}
