using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Playwright;

namespace ChatGptToPdf.API.Services.Extraction
{
    /// <summary>
    /// The single Chromium instance used for reading share pages. All providers share it so a
    /// server that exports ChatGPT, Gemini and Grok conversations still runs one browser, with
    /// a small concurrency limit instead of one process per request.
    /// </summary>
    public sealed class ChatBrowserHost : IAsyncDisposable
    {
        private const string BrowserUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36";

        private readonly SemaphoreSlim _slots = new(2, 2);
        private readonly SemaphoreSlim _browserLock = new(1, 1);
        private readonly ILogger<ChatBrowserHost> _logger;

        private IPlaywright? _playwright;
        private IBrowser? _browser;
        private bool _browserReady;
        private bool _disposed;

        public ChatBrowserHost(ILogger<ChatBrowserHost> logger)
        {
            _logger = logger;
        }

        public async Task WaitForSlotAsync(CancellationToken cancellationToken)
        {
            await _slots.WaitAsync(cancellationToken);
        }

        public void ReleaseSlot()
        {
            if (!_disposed)
            {
                _slots.Release();
            }
        }

        /// <summary>
        /// A fresh isolated context per extraction: no shared cookies or storage, desktop
        /// viewport, light colour scheme. Images, media and fonts are not needed to read the
        /// conversation and are aborted to keep long pages fast.
        /// </summary>
        public async Task<IBrowserContext> CreateContextAsync(CancellationToken cancellationToken)
        {
            var browser = await GetBrowserAsync(cancellationToken);
            var context = await browser.NewContextAsync(new BrowserNewContextOptions
            {
                UserAgent = BrowserUserAgent,
                Locale = "en-US",
                ViewportSize = new ViewportSize { Width = 1400, Height = 1200 },
                ColorScheme = ColorScheme.Light,
                BypassCSP = true
            });

            await context.RouteAsync("**/*", route =>
            {
                var type = route.Request.ResourceType;
                return type is "image" or "media" or "font"
                    ? route.AbortAsync()
                    : route.ContinueAsync();
            });

            return context;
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
                    Args = new[] { "--disable-dev-shm-usage" }
                });
                _browserReady = true;

                _logger.LogInformation("Playwright Chromium started for conversation extraction");
                return _browser;
            }
            catch (PlaywrightException ex) when (ex.Message.Contains("Executable doesn't exist", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "The Chromium browser used to read shared conversations is not installed on this machine. " +
                    "Install it for the runtime the application runs under: pwsh bin/Debug/net10.0/playwright.ps1 install chromium.",
                    ex);
            }
            finally
            {
                _browserLock.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            try
            {
                if (_browserReady && _browser != null)
                {
                    await _browser.CloseAsync();
                }
            }
            catch (PlaywrightException ex)
            {
                _logger.LogWarning(ex, "Extraction browser shutdown failed during disposal");
            }

            _playwright?.Dispose();
            _browserLock.Dispose();
            _slots.Dispose();
        }
    }
}
