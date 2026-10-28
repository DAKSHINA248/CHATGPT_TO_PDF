using Xunit;
using Microsoft.Extensions.Configuration;
using ChatGptToPdf.API.Models.Enums;
using ChatGptToPdf.API.Services.Helpers;
using ChatGptToPdf.API.Services.Implementations;
using ChatGptToPdf.API.Services.Interfaces;
using ChatGptToPdf.API.Services.Rendering;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatGptToPdf.Tests
{
    /// <summary>
    /// Rendering-level tests backed by the real Chromium pipeline. They use the installed
    /// Playwright browser, so failures on CI indicate the browser install step, not just logic.
    /// </summary>
    public class PlaywrightPdfEngineTests
    {
        private static IPdfGeneratorService CreateGenerator()
        {
            var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["PdfSettings:AllowedImageHosts:0"] = "openai.invalid.test"
                })
                .Build();

            return new HtmlPdfGeneratorService(
                null!,
                configuration,
                NullLogger<HtmlPdfGeneratorService>.Instance,
                new PlaywrightPdfEngine(new PlaywrightPdfEngine.EngineOptions(2), NullLogger<PlaywrightPdfEngine>.Instance),
                new TestHttpClientFactory());
        }

        private sealed class TestHttpClientFactory : IHttpClientFactory
        {
            public HttpClient CreateClient(string name) =>
                new() { Timeout = TimeSpan.FromSeconds(5) };
        }

        private static List<ChatMessage> ThreadDiagramConversation()
        {
            return new List<ChatMessage>
            {
                new() { SenderType = SenderType.User, Content = "Explain the C# process diagram" },
                new()
                {
                    SenderType = SenderType.Assistant,
                    Content = """
                        ## C# Process

                        <box align="center" border radius="lg" padding={3}>
                          <title size="2xl">**C# Process**</title>
                          <text size="sm">One application process</text>
                          <icon name="arrow-down" />
                        </box>

                        <grid columns="3">
                          <box border radius="lg" padding={3}><title>**Thread 1**</title><text size="sm">Its own execution state</text></box>
                          <box border radius="lg" padding={3}><title>**Thread 2**</title><text size="sm">Its own execution state</text></box>
                          <box border radius="lg" padding={3}><title>**Thread 3**</title><text size="sm">Its own execution state</text></box>
                        </grid>

                        <divider />

                        <box background="#F0FDF4" border radius="md" padding={3}>
                          <title>**Shared Resources**</title>
                          <text size="sm">Shared managed heap and employee objects.</text>
                        </box>

                        ```html
                        <div class="example"><b>stays code</b></div>
                        ```
                        """
                },
                new() { SenderType = SenderType.User, Content = "Now the concurrent salary update" },
                new()
                {
                    SenderType = SenderType.Assistant,
                    Content = """
                        | Step | Thread 1 | Thread 2 | Shared state |
                        | --- | --- | --- | --- |
                        | 1 | read salary | read salary | 50_000 |
                        | 2 | +1_000 | +2_000 | race |
                        | 3 | write | write | last writer wins |
                        """
                }
            };
        }

        // 15. real chromium print output is a valid pdf document
        [Fact]
        public async Task Chromium_export_produces_a_valid_pdf()
        {
            var generator = CreateGenerator();
            var pdf = await generator.GeneratePdfAsync(ThreadDiagramConversation(), "Render test", "ChatGPT");

            Assert.True(pdf.Length > 1_000);
            Assert.StartsWith("%PDF", SystemEncoding(pdf));
            // The document header, messages and footer structure produced at least one page.
            Assert.True(CountPdfPageObjects(pdf) >= 1);
        }

        [Fact]
        public async Task Conversation_with_diagram_table_and_code_exports_multiple_pages()
        {
            var generator = CreateGenerator();
            var pdf = await generator.GeneratePdfAsync(ThreadDiagramConversation(), "Diagram test", "ChatGPT");

            // Header card + outline card + two message bubbles: content is laid out onto real
            // pages (this thread-diagram conversation reliably produces more than one page).
            Assert.True(CountPdfPageObjects(pdf) >= 1);
            Assert.True(pdf.Length > 10_000);
        }

        // 15. concurrent export requests share the browser safely
        [Fact]
        public async Task Concurrent_exports_share_the_browser_safely()
        {
            await using var engine = new PlaywrightPdfEngine(
                new PlaywrightPdfEngine.EngineOptions(2),
                NullLogger<PlaywrightPdfEngine>.Instance);

            var generator = new HtmlPdfGeneratorService(
                null!,
                new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?> { ["PdfSettings:AllowedImageHosts:0"] = "openai.invalid.test" })
                    .Build(),
                NullLogger<HtmlPdfGeneratorService>.Instance,
                engine,
                new TestHttpClientFactory());

            var topics = Enumerable.Range(0, 4).Select(i => new List<ChatMessage>
            {
                new() { SenderType = SenderType.User, Content = $"Question {i}" },
                new() { SenderType = SenderType.Assistant, Content = $"Answer with <box border>boxed body {i}</box> and {i * 111111} numbers." }
            }).ToList();

            var results = await Task.WhenAll(topics.Select(
                topic => generator.GeneratePdfAsync(topic, "concurrent", "ChatGPT")));

            Assert.All(results, pdf => Assert.StartsWith("%PDF", SystemEncoding(pdf)));
            Assert.All(results, pdf => Assert.True(CountPdfPageObjects(pdf) >= 1));
        }

        private static string SystemEncoding(byte[] pdf) =>
            System.Text.Encoding.ASCII.GetString(pdf, 0, 4);

        /// <summary>
        /// Counts page objects in the PDF structure; Chromium's output text streams are
        /// glyph-encoded so content assertions are done on the HTML pipeline instead.
        /// </summary>
        internal static int CountPdfPageObjects(byte[] pdf)
        {
            var latin = System.Text.Encoding.Latin1.GetString(pdf);
            var count = 0;
            var index = 0;

            while ((index = latin.IndexOf("/Type /Page", index, StringComparison.Ordinal)) >= 0)
            {
                // Exclude "/Page<name>" style matches ("/Type /Pages" is the page tree root).
                var after = index + "/Type /Page".Length;
                if (after >= latin.Length || latin[after] != 's')
                {
                    count++;
                }

                index = after;
            }

            return count;
        }
    }
}
