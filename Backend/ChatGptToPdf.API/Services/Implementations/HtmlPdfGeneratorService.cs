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

        private static readonly Lazy<HttpClient> FallbackHttpClient =
            new(() => new HttpClient { Timeout = TimeSpan.FromSeconds(30) });

        public HtmlPdfGeneratorService(
            IWebHostEnvironment environment,
            IConfiguration configuration,
            ILogger<HtmlPdfGeneratorService> logger,
            PlaywrightPdfEngine engine,
            IHttpClientFactory? httpClientFactory = null)
        {
            _environment = environment;
            _configuration = configuration;
            _logger = logger;
            _engine = engine;
            _httpClientFactory = httpClientFactory;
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

        public async Task<byte[]> GeneratePdfAsync(List<ChatMessage> messages, string pdfName, string provider = "ChatGPT")
        {
            var isGemini = provider.Equals("Gemini", StringComparison.OrdinalIgnoreCase);
            var theme = isGemini ? MarkdownTheme.Gemini : MarkdownTheme.ChatGPT;

            _logger.LogInformation(
                "Generating {Provider} PDF via Playwright/Chromium for {Count} messages",
                provider,
                messages.Count);

            var images = await ResolveImagesAsync(messages);

            var html = ConversationHtmlRenderer.RenderDocument(
                pdfName,
                provider,
                messages,
                theme,
                images,
                warning => _logger.LogWarning("{ImageIssue}", warning));

            var pdfBytes = await RenderWithChromiumAsync(html, provider);
            _logger.LogInformation("PDF generated successfully. Size: {Size} bytes", pdfBytes.Length);
            return pdfBytes;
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
            string provider = "ChatGPT")
        {
            var pdfBytes = await GeneratePdfAsync(messages, pdfName, provider);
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
