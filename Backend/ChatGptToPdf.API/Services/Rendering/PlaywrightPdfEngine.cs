using Microsoft.Playwright;

namespace ChatGptToPdf.API.Services.Rendering
{
    /// <summary>
    /// Owns the single Playwright browser instance used for conversation PDF rendering.
    ///
    /// - The browser is created lazily and reused across exports, so a burst of exports never
    ///   spawns one Chromium process per request.
    /// - Exports are throttled with a semaphore so very large conversations queue instead of
    ///   exhausting memory.
    /// - Every render runs in a fresh page: all network requests are aborted (images arrive as
    ///   data URIs baked into the HTML), untrusted conversation content is always escaped by
    ///   the renderer so nothing in the document can execute as script, and the only script
    ///   used is a fixed readiness probe owned by this class.
    /// </summary>
    public sealed class PlaywrightPdfEngine : IAsyncDisposable
    {
        public const int DefaultMaxConcurrentRenders = 2;
        public const int DefaultRenderTimeoutSeconds = 120;

        private readonly SemaphoreSlim _renderSlots;
        private readonly SemaphoreSlim _browserLock = new(1, 1);
        private readonly ILogger<PlaywrightPdfEngine> _logger;

        private IPlaywright? _playwright;
        private IBrowser? _browser;
        private bool _browserReady;
        private bool _disposed;

        public PlaywrightPdfEngine(EngineOptions options, ILogger<PlaywrightPdfEngine> logger)
        {
            _logger = logger;
            _renderSlots = new SemaphoreSlim(Math.Max(1, options?.MaxConcurrentRenders ?? DefaultMaxConcurrentRenders));
        }

        /// <summary>
        /// Render option overrides supplied by configuration.
        /// </summary>
        public sealed record EngineOptions(int MaxConcurrentRenders);

        /// <summary>
        /// Runs one export: acquires a render slot, prepares a hardened page and invokes the
        /// caller's render action bound to a per-export timeout source. The page is always
        /// closed when the export leaves, whatever its outcome.
        /// </summary>
        public async Task<TRendered> RenderWithPageAsync<TRendered>(
            Func<IPage, CancellationTokenSource, Task<TRendered>> render,
            CancellationToken cancellationToken)
        {
            await _renderSlots.WaitAsync(cancellationToken);
            try
            {
                var browser = await GetBrowserAsync(cancellationToken);

                var context = await browser.NewContextAsync(new BrowserNewContextOptions
                {
                    // The document neverreferences remote resources and the renderer escapes all
                    // untrusted text; the context-local script below is a fixed readiness probe.
                    ColorScheme = ColorScheme.Light
                });

                await using var contextHandle = context;

                // Abort every network request (http/https/any): the document is fully inline,
                // so nothing legitimate needs the network and conversation content can never
                // trigger SSRF-style fetches from the browser.
                await context.RouteAsync("**/*", route => route.AbortAsync());

                var page = await context.NewPageAsync();

                try
                {
                    using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeoutSource.CancelAfter(TimeSpan.FromSeconds(DefaultRenderTimeoutSeconds));

                    return await render(page, timeoutSource);
                }
                finally
                {
                    await SafeClosePageAsync(page);
                }
            }
            finally
            {
                _renderSlots.Release();
            }
        }

        /// <summary>
        /// Waits until every image in the document has finished decoding (or errored; failed
        /// images already render as explicit fallback placeholders). This is a bounded,
        /// deterministic readiness check driven by the browser itself - not a sleep.
        /// </summary>
        public static async Task<bool> WaitForImagesReadyAsync(IPage page, int timeoutMilliseconds)
        {
            try
            {
                return await page.EvaluateAsync<bool>(
                    @"async (timeoutMs) => {
                        const started = Date.now();
                        const images = Array.from(document.images || []);
                        while (Date.now() - started < timeoutMs) {
                            await Promise.all(images.map(img => {
                                if (img.complete) return Promise.resolve();
                                return new Promise(resolve => {
                                    img.addEventListener('load', resolve, { once: true });
                                    img.addEventListener('error', resolve, { once: true });
                                });
                            }));
                            if (images.every(img => img.complete)) return true;
                            await new Promise(resolve => setTimeout(resolve, 25));
                        }
                        return false;
                    }", timeoutMilliseconds);
            }
            catch (PlaywrightException)
            {
                // Page closed or timed out; the caller handles the export-wide timeout.
                return false;
            }
        }

        private async Task<IBrowser> GetBrowserAsync(CancellationToken cancellationToken)
        {
            await _browserLock.WaitAsync(cancellationToken);
            try
            {
                if (_browserReady && _browser != null)
                {
                    return _browser;
                }

                _playwright = await Microsoft.Playwright.Playwright.CreateAsync();
                _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
                {
                    Headless = true,
                    Args = new[]
                    {
                        "--disable-dev-shm-usage",
                        "--font-render-hinting=none"
                    }
                });
                _browserReady = true;

                _logger.LogInformation("Playwright Chromium started for PDF rendering");
                return _browser;
            }
            catch (PlaywrightException ex) when (ex.Message.Contains("Executable doesn't exist", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "The Chromium browser used for PDF export is not installed on this machine. " +
                    "Install it for the runtime the application runs under (see ChatGptToPdf deployment docs): " +
                    "pwsh bin/Debug/net10.0/playwright.ps1 install chromium (or 'dotnet Microsoft.Playwright.Program install chromium').",
                    ex);
            }
            finally
            {
                _browserLock.Release();
            }
        }

        private async Task SafeClosePageAsync(IPage page)
        {
            try
            {
                if (!page.IsClosed)
                {
                    await page.CloseAsync();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Page cleanup after PDF export failed");
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                if (_browserReady && _browser != null)
                {
                    await _browser.CloseAsync();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Browser shutdown failed during disposal");
            }

            _playwright?.Dispose();
            _browserLock.Dispose();
            _renderSlots.Dispose();
        }
    }
}
