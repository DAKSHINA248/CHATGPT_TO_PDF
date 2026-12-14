using ChatGptToPdf.API.Models.Enums;
using ChatGptToPdf.API.Services.Helpers;
using ChatGptToPdf.API.Services.Interfaces;
using ChatGptToPdf.API.Services.Rendering;
using Microsoft.Playwright;

namespace ChatGptToPdf.API.Services.Implementations
{
    /// <summary>
    /// Conversation PDF generator backed by Playwright + Chromium: conversation content is
    /// converted to a self-contained HTML document in the application's designed format,
    /// images are resolved and embedded as data URIs ahead of rendering, and the document is
    /// printed with Chromium's print engine. Conversation text is always HTML-escaped by the
    /// renderer, and every network request in the browser is aborted, so exporting cannot
    /// execute or fetch untrusted content.
    /// </summary>
    public class HtmlPdfGeneratorService : IPdfGeneratorService
    {
        private readonly IWebHostEnvironment _environment;
        private readonly IConfiguration _configuration;
        private readonly ILogger<HtmlPdfGeneratorService> _logger;
        private readonly IHttpClientFactory? _httpClientFactory;
        private readonly PlaywrightPdfEngine _engine;
        private readonly MermaidDiagramRenderer? _mermaidRenderer;

        private static readonly Lazy<HttpClient> FallbackHttpClient =
            new(() => new HttpClient { Timeout = TimeSpan.FromSeconds(30) });

        public HtmlPdfGeneratorService(
            IWebHostEnvironment environment,
            IConfiguration configuration,
            ILogger<HtmlPdfGeneratorService> logger,
            PlaywrightPdfEngine engine,
            IHttpClientFactory? httpClientFactory = null,
            MermaidDiagramRenderer? mermaidRenderer = null)
        {
            _environment = environment;
            _configuration = configuration;
            _logger = logger;
            _engine = engine;
            _httpClientFactory = httpClientFactory;
            _mermaidRenderer = mermaidRenderer;
        }

        /// <summary>
        /// Resolves the images referenced by the conversation before the document is created, so
        /// layout never blocks on the network and missing resources degrade predictably.
        /// Remote fetches are restricted to https on allow-listed hosts (prefetch happens in the
        /// API process, never from the browser).
        /// </summary>
        private async Task<Dictionary<string, byte[]>> ResolveImagesAsync(List<ChatMessage> messages)
        {
            var urls = PdfImageFetcher.ExtractImageUrls(messages);
            if (urls.Count == 0)
            {
                return new Dictionary<string, byte[]>(StringComparer.Ordinal);
            }

            var configuredHosts = _configuration.GetSection("PdfSettings:AllowedImageHosts").Get<string[]>();
            var options = new PdfImageFetchOptions
            {
                AllowedHostSuffixes = configuredHosts is { Length: > 0 }
                    ? configuredHosts
                    : PdfImageFetchOptions.DefaultAllowedHostSuffixes
            };

            void LogWarning(string message) => _logger.LogWarning("{ImageIssue}", message);

            var factoryClient = _httpClientFactory?.CreateClient("PdfImages");
            var httpClient = factoryClient ?? FallbackHttpClient.Value;

            Dictionary<string, byte[]> images;
            try
            {
                images = await PdfImageFetcher.FetchAsync(httpClient, urls, options, LogWarning);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Conversation image prefetch failed; continuing without the affected images");
                images = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            }
            finally
            {
                factoryClient?.Dispose();
            }

            _logger.LogInformation(
                "Resolved {ResolvedCount} of {TotalCount} conversation images for PDF export",
                images.Count,
                urls.Count);

            return images;
        }

        public async Task<byte[]> GeneratePdfAsync(
            List<ChatMessage> messages,
            string pdfName,
            string provider = "ChatGPT",
            string? sharedUrl = null)
        {
            // Extraction is validated before rendering: a page fragment, a markup blob or a
            // half-read conversation must never become a PDF that reports success.
            var validation = ConversationValidator.EnsureValid(messages);
            var exportedAt = DateTime.Now;
            var theme = provider.Equals("Gemini", StringComparison.OrdinalIgnoreCase)
                ? MarkdownTheme.Gemini
                : provider.Equals("Grok", StringComparison.OrdinalIgnoreCase)
                    ? MarkdownTheme.Grok
                    : MarkdownTheme.ChatGPT;

            _logger.LogInformation(
                "PDF generation started: {Provider}, {TotalMessages} messages ({UserMessages} user, {AssistantMessages} assistant), shared URL {SharedUrl}",
                provider,
                validation.TotalMessages,
                validation.UserCount,
                validation.AssistantCount,
                string.IsNullOrWhiteSpace(sharedUrl) ? "(not supplied)" : sharedUrl);

            var images = await ResolveImagesAsync(messages);

            // Mermaid diagrams are rendered before the document is assembled, but only when
            // the conversation actually contains one: a plain code-only export never starts
            // the diagram renderer. Failures are isolated per diagram and degrade to their
            // labelled source, so an invalid diagram cannot fail the export.
            var mermaidDiagrams = await RenderMermaidDiagramsAsync(messages);

            (string Html, MermaidDiagnostics Mermaid) RenderDocument(
                IReadOnlyDictionary<int, int>? outlinePageNumbers)
            {
                var rendered = ConversationHtmlRenderer.RenderDocumentWithDiagnostics(
                    pdfName,
                    provider,
                    messages,
                    theme,
                    images,
                    warning => _logger.LogWarning("{ImageIssue}", warning),
                    sharedUrl,
                    exportedAt,
                    mermaidDiagrams,
                    outlinePageNumbers);

                return (rendered.Html, rendered.MermaidDiagnostics);
            }

            var (html, mermaidDiagnostics) = RenderDocument(null);

            if (mermaidDiagnostics.Detected > 0)
            {
                _logger.LogInformation("{MermaidSummary}", mermaidDiagnostics.ToString());
                if (!mermaidDiagnostics.FullyVisual)
                {
                    _logger.LogWarning(
                        "Mermaid export degraded: {Fallbacks} of {Detected} diagrams were preserved as source, not visuals",
                        mermaidDiagnostics.SourceFallback,
                        mermaidDiagnostics.Detected);
                }
            }

            var pdfBytes = await RenderWithChromiumAsync(html, provider);

            // Outline page numbers. Chromium resolves every in-document link while it
            // paginates and records the page it lands on, so the page of each outline row is
            // read back from the printed document. The outline reserves the numbers' space in
            // the first pass, so filling them in cannot move content to another page.
            var outlineRows = messages.Count(message => message.SenderType == SenderType.User);
            if (outlineRows > 0 && html.Contains("cf-outline-page", StringComparison.Ordinal))
            {
                var anchorPages = PdfAnchorPageIndexer.FindAnchorPages(pdfBytes);
                if (anchorPages.Count == 0)
                {
                    _logger.LogWarning(
                        "Outline page numbers skipped: the printed document carries no readable outline destinations");
                }
                else
                {
                    var (numberedHtml, _) = RenderDocument(anchorPages);
                    pdfBytes = await RenderWithChromiumAsync(numberedHtml, provider);
                    _logger.LogInformation(
                        "Outline page numbers added for {Numbered} of {Questions} questions",
                        anchorPages.Count,
                        outlineRows);
                }
            }

            _logger.LogInformation(
                "PDF generation completed: {Size} bytes, {PageCount} pages, exported at {ExportedAt}",
                pdfBytes.Length,
                CountPages(pdfBytes),
                exportedAt.ToString("yyyy-MM-dd HH:mm:ss"));

            return pdfBytes;
        }

        /// <summary>
        /// Finds and renders the conversation's Mermaid diagrams. Returns null when there are
        /// none, which is also the signal that the diagram renderer was never initialised.
        /// </summary>
        private async Task<IReadOnlyDictionary<string, MermaidRenderResult>?> RenderMermaidDiagramsAsync(
            List<ChatMessage> messages)
        {
            var scan = MermaidSupport.Scan(messages);
            if (scan.Total == 0)
            {
                return null;
            }

            _logger.LogInformation(
                "Mermaid diagrams detected: {Total} ({Distinct} distinct sources)",
                scan.Total,
                scan.DistinctSources.Count);

            if (_mermaidRenderer == null)
            {
                _logger.LogWarning("Mermaid renderer is not configured; diagrams are preserved as labelled source");
                return null;
            }

            return await _mermaidRenderer.RenderAsync(scan.DistinctSources);
        }

        /// <summary>
        /// Counts page objects in the produced PDF. Used to report pagination in the logs and
        /// to catch pathological outputs (a markup blob used to expand to 181 pages).
        /// </summary>
        private static int CountPages(byte[] pdfBytes)
        {
            var text = System.Text.Encoding.Latin1.GetString(pdfBytes);
            var count = 0;
            var index = 0;

            while ((index = text.IndexOf("/Type /Page", index, StringComparison.Ordinal)) >= 0)
            {
                var after = index + "/Type /Page".Length;
                if (after >= text.Length || text[after] != 's')
                {
                    count++;
                }

                index = after;
            }

            return count;
        }

        /// <summary>
        /// Loads the prepared document into an isolated page, waits until every embedded image
        /// has finished decoding, then prints the document with the print CSS.
        /// </summary>
        private async Task<byte[]> RenderWithChromiumAsync(string html, string provider)
        {
            return await _engine.RenderWithPageAsync(async (page, timeoutSource) =>
            {
                await page.SetContentAsync(html, new PageSetContentOptions
                {
                    WaitUntil = WaitUntilState.Load,
                    Timeout = 60_000
                });

                // Deterministic readiness: wait until every image has completed loading or
                // failed (failed images already have fallbacks in the document). A short tail
                // guard only bounds the wait; it never replaces the readiness signal.
                var imagesReady = await PlaywrightPdfEngine.WaitForImagesReadyAsync(page, 15_000);
                if (!imagesReady)
                {
                    _logger.LogWarning("Image readiness wait timed out; rendering with available images");
                }

                var pdfBytes = await page.PdfAsync(new PagePdfOptions
                {
                    Format = "A4",
                    PrintBackground = true,
                    Margin = new Margin
                    {
                        Top = "16mm",
                        Bottom = "18mm",
                        Left = "18mm",
                        Right = "18mm"
                    },
                    DisplayHeaderFooter = true,
                    FooterTemplate = ConversationDocumentHtml.FooterTemplate(provider),
                    HeaderTemplate = "<div></div>"
                });

                return pdfBytes;
            }, CancellationToken.None);
        }

        public async Task<string> SavePdfAsync(byte[] pdfBytes, string pdfName)
        {
            try
            {
                var webRootPath = _environment.WebRootPath
                    ?? Path.Combine(_environment.ContentRootPath, "wwwroot");
                var pdfDirectory = Path.Combine(webRootPath, "pdfs");
                if (!Directory.Exists(pdfDirectory))
                {
                    Directory.CreateDirectory(pdfDirectory);
                }

                var sanitizedName = SanitizeFileName(pdfName);
                var fileName = $"{sanitizedName}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
                var filePath = Path.Combine(pdfDirectory, fileName);

                await System.IO.File.WriteAllBytesAsync(filePath, pdfBytes);

                _logger.LogInformation("PDF saved to: {FilePath}", filePath);
                return Path.Combine("pdfs", fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving PDF");
                throw;
            }
        }

        public async Task<(byte[] PdfData, string FilePath)> GenerateAndSavePdfAsync(
            List<ChatMessage> messages,
            string pdfName,
            string provider = "ChatGPT",
            string? sharedUrl = null)
        {
            var pdfBytes = await GeneratePdfAsync(messages, pdfName, provider, sharedUrl);
            var filePath = await SavePdfAsync(pdfBytes, pdfName);
            return (pdfBytes, filePath);
        }

        private string SanitizeFileName(string fileName)
        {
            var invalidChars = Path.GetInvalidFileNameChars();
            var sanitized = new string(fileName
                .Where(ch => !invalidChars.Contains(ch))
                .ToArray());

            return string.IsNullOrEmpty(sanitized) ? "conversation" : sanitized;
        }
    }
}
