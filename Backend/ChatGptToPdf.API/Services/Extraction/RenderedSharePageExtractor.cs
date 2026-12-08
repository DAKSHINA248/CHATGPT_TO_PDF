using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ChatGptToPdf.API.Models.Enums;
using ChatGptToPdf.API.Services.Helpers;
using Microsoft.Playwright;

namespace ChatGptToPdf.API.Services.Extraction
{
    /// <summary>
    /// Shared Chromium reader for client-rendered share pages.
    ///
    /// Every provider page is a JavaScript application: its raw HTML holds serialized state and
    /// lazy placeholders, while the conversation only exists as rendered DOM. This base class
    /// navigates, waits for the provider's transcript container, scrolls the transcript with a
    /// bounded loop so deferred turns render, and collects messages while it scrolls. Collecting
    /// during the scroll matters for virtualised pages (Grok mounts only the visible rows and
    /// unmounts the rest), so messages are merged by their stable DOM identity instead of being
    /// read once at the end.
    ///
    /// Subclasses provide only what is genuinely provider specific: the transcript selectors,
    /// the JavaScript that maps turns to {key, role, content}, the scroll step, and the title.
    /// </summary>
    public abstract class RenderedSharePageExtractor : IConversationExtractor
    {
        protected const int NavigationTimeoutMs = 45_000;
        protected const int TranscriptWaitMs = 30_000;
        protected const int MaxScrollRounds = 160;
        protected const int ScrollBudgetMs = 100_000;

        private static readonly string[] ConsentButtonLabels =
        {
            "Accept All Cookies", "Reject All", "Accept all", "I agree", "Stay logged out", "Got it"
        };

        private readonly ChatBrowserHost _host;
        private readonly ILogger _logger;
        private string? _collectScript;

        protected RenderedSharePageExtractor(ChatBrowserHost host, ILogger logger)
        {
            _host = host;
            _logger = logger;
        }

        public abstract ConversationProvider Provider { get; }

        protected string ProviderName => ConversationProviders.DisplayName(Provider);

        /// <summary>Transcript containers, most specific first.</summary>
        protected abstract IReadOnlyList<string> ContainerSelectors { get; }

        /// <summary>
        /// JavaScript body (no function wrapper) executed inside an async function whose scope
        /// already contains the DOM-to-Markdown helpers. Must return a JSON array of
        /// <c>{ key, role, content, timestamp? }</c>.
        /// </summary>
        protected abstract string CollectBody { get; }

        /// <summary>Fraction of the transcript viewport moved per scroll step.</summary>
        protected virtual double ScrollStepFactor => 1.2;

        /// <summary>Expression evaluated in the page to read the conversation title.</summary>
        protected virtual string TitleExpression => "document.title";

        /// <summary>Provider-specific title normalisation (branding, share-page suffix).</summary>
        protected virtual string? CleanTitle(string? raw) => raw;

        public abstract bool CanHandle(Uri url);

        public async Task<ProviderExtractionResult?> TryExtractAsync(string url, CancellationToken cancellationToken)
        {
            await _host.WaitForSlotAsync(cancellationToken);
            var stopwatch = Stopwatch.StartNew();
            IBrowserContext? context = null;

            try
            {
                context = await _host.CreateContextAsync(cancellationToken);
                var page = await context.NewPageAsync();

                try
                {
                    _logger.LogInformation(
                        "[{Provider}] Opening shared conversation in Chromium: {Url}",
                        ProviderName,
                        url);

                    await page.GotoAsync(url, new PageGotoOptions
                    {
                        WaitUntil = WaitUntilState.DOMContentLoaded,
                        Timeout = NavigationTimeoutMs
                    });

                    var finalUrl = page.Url;
                    _logger.LogInformation(
                        "[{Provider}] Navigation completed in {Elapsed} ms. Original URL: {OriginalUrl} Final URL: {FinalUrl}",
                        ProviderName,
                        stopwatch.ElapsedMilliseconds,
                        url,
                        finalUrl);

                    if (!ConversationProviders.IsTrustedHost(Provider, TryGetHost(finalUrl)))
                    {
                        _logger.LogWarning(
                            "[{Provider}] Refusing to extract: {FinalUrl} redirected outside the provider's trusted domains",
                            ProviderName,
                            finalUrl);
                        return null;
                    }

                    await DismissConsentAsync(page);

                    var container = await WaitForTranscriptAsync(page, cancellationToken);
                    if (container == null)
                    {
                        _logger.LogWarning(
                            "[{Provider}] No conversation transcript was rendered for {Url} within {Timeout} ms",
                            ProviderName,
                            finalUrl,
                            TranscriptWaitMs);
                        return null;
                    }

                    _logger.LogInformation(
                        "[{Provider}] Conversation container detected ({Selector}); waiting for the transcript to settle",
                        ProviderName,
                        container);

                    // The first turns render asynchronously after the container appears.
                    await page.WaitForTimeoutAsync(900);

                    var collected = await CollectConversationAsync(page, cancellationToken);
                    var messages = collected.Messages;
                    var rounds = collected.Rounds;
                    var turnCount = collected.Turns;

                    if (messages.Count == 0)
                    {
                        _logger.LogWarning(
                            "[{Provider}] The transcript rendered no readable messages for {Url}",
                            ProviderName,
                            finalUrl);
                        return null;
                    }

                    var title = await ReadTitleAsync(page);

                    _logger.LogInformation(
                        "[{Provider}] Extraction finished in {Elapsed} ms: {Messages} messages from {Turns} rendered turns, {Rounds} scroll rounds, title: {Title}",
                        ProviderName,
                        stopwatch.ElapsedMilliseconds,
                        messages.Count,
                        turnCount,
                        rounds,
                        title ?? "(none)");

                    return new ProviderExtractionResult(
                        Provider,
                        title,
                        messages,
                        url,
                        finalUrl,
                        turnCount,
                        rounds,
                        container);
                }
                finally
                {
                    try
                    {
                        if (!page.IsClosed)
                        {
                            await page.CloseAsync();
                        }
                    }
                    catch (PlaywrightException ex)
                    {
                        _logger.LogDebug(ex, "Page cleanup after extraction failed");
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (PlaywrightException ex)
            {
                _logger.LogWarning(ex, "[{Provider}] Rendered extraction failed for {Url}", ProviderName, url);
                return null;
            }
            catch (TimeoutException ex)
            {
                _logger.LogWarning(ex, "[{Provider}] Rendered extraction timed out for {Url}", ProviderName, url);
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[{Provider}] Rendered extraction failed unexpectedly for {Url}", ProviderName, url);
                return null;
            }
            finally
            {
                if (context != null)
                {
                    try
                    {
                        await context.CloseAsync();
                    }
                    catch (PlaywrightException ex)
                    {
                        _logger.LogDebug(ex, "Context cleanup after extraction failed");
                    }
                }

                _host.ReleaseSlot();
            }
        }

        /// <summary>
        /// Scrolls the transcript from top to bottom while collecting messages. Every step
        /// merges by DOM identity, which keeps the true conversation order and makes the
        /// collection independent of how many turns the page keeps mounted.
        /// </summary>
        private async Task<CollectedConversation> CollectConversationAsync(
            IPage page,
            CancellationToken cancellationToken)
        {
            var ordered = new List<string>();
            var collected = new Dictionary<string, CollectedTurn>(StringComparer.Ordinal);

            await PrepareScrollHostAsync(page);
            await page.WaitForTimeoutAsync(600);

            var rounds = 0;
            var turnCount = 0;
            var stableRounds = 0;
            var deadline = Environment.TickCount64 + ScrollBudgetMs;

            while (rounds < MaxScrollRounds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                rounds++;

                var turns = await CollectAsync(page);
                turnCount = Math.Max(turnCount, turns.Count);
                var added = Merge(turns, collected, ordered);
                if (added > 0)
                {
                    stableRounds = 0;
                }
                else
                {
                    stableRounds++;
                }

                var atBottom = await ScrollStepAsync(page);
                if (atBottom && stableRounds >= 2)
                {
                    break;
                }

                if (Environment.TickCount64 > deadline)
                {
                    _logger.LogWarning(
                        "[{Provider}] Stopped scrolling at the {Seconds}s budget with {Messages} messages collected; the page may still hold unrendered turns",
                        ProviderName,
                        ScrollBudgetMs / 1000,
                        collected.Count);
                    break;
                }

                await page.WaitForTimeoutAsync(added > 0 ? 140 : 260);
            }

            // A final read catches turns that finished rendering at the bottom.
            var finalTurns = await CollectAsync(page);
            turnCount = Math.Max(turnCount, finalTurns.Count);
            Merge(finalTurns, collected, ordered);

            var messages = new List<ChatMessage>(ordered.Count);
            foreach (var key in ordered)
            {
                var turn = collected[key];
                var sender = turn.Role switch
                {
                    "user" or "human" => SenderType.User,
                    "assistant" or "ai" or "bot" => SenderType.Assistant,
                    _ => (SenderType?)null
                };

                if (sender == null)
                {
                    continue;
                }

                var content = ConversationContentCleaner.Clean(turn.Content);
                if (string.IsNullOrWhiteSpace(content))
                {
                    continue;
                }

                messages.Add(new ChatMessage
                {
                    SenderType = sender.Value,
                    Content = content,
                    Timestamp = turn.Timestamp,
                    MessageId = turn.Key
                });
            }

            _logger.LogInformation(
                "[{Provider}] Collected {Messages} messages in {Rounds} scroll rounds ({UniqueTurns} unique turns seen)",
                ProviderName,
                messages.Count,
                rounds,
                collected.Count);

            return new CollectedConversation(messages, rounds, turnCount);
        }

        private static int Merge(
            List<CollectedTurn> turns,
            Dictionary<string, CollectedTurn> collected,
            List<string> ordered)
        {
            var added = 0;
            foreach (var turn in turns)
            {
                if (string.IsNullOrWhiteSpace(turn.Content))
                {
                    continue;
                }

                if (!collected.TryGetValue(turn.Key, out var existing))
                {
                    collected[turn.Key] = turn;
                    ordered.Add(turn.Key);
                    added++;
                    continue;
                }

                // A message can grow while it streams or re-renders at a different width; the
                // longer capture is the complete one.
                if (turn.Content.Length > existing.Content.Length)
                {
                    collected[turn.Key] = turn;
                }
            }

            return added;
        }

        private async Task<List<CollectedTurn>> CollectAsync(IPage page)
        {
            var turns = new List<CollectedTurn>();
            _collectScript ??= "() => {\n" + DomMarkdownScript.Helpers + "\n" + CollectBody + "\n}";

            string? json;
            try
            {
                json = await page.EvaluateAsync<string>(_collectScript);
            }
            catch (PlaywrightException ex)
            {
                _logger.LogDebug(ex, "[{Provider}] A transcript read failed while scrolling", ProviderName);
                return turns;
            }

            if (string.IsNullOrWhiteSpace(json))
            {
                return turns;
            }

            try
            {
                using var document = JsonDocument.Parse(json);
                foreach (var element in document.RootElement.EnumerateArray())
                {
                    var key = element.TryGetProperty("key", out var keyElement) ? keyElement.GetString() : null;
                    var role = element.TryGetProperty("role", out var roleElement) ? roleElement.GetString() : null;
                    var content = element.TryGetProperty("content", out var contentElement) ? contentElement.GetString() : null;

                    if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(role) || string.IsNullOrWhiteSpace(content))
                    {
                        continue;
                    }

                    DateTime? timestamp = null;
                    if (element.TryGetProperty("timestamp", out var timeElement) &&
                        timeElement.ValueKind == JsonValueKind.String &&
                        DateTime.TryParse(
                            timeElement.GetString(),
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                            out var parsed))
                    {
                        timestamp = parsed;
                    }

                    turns.Add(new CollectedTurn(key!, role!.ToLowerInvariant(), content!, timestamp));
                }
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex, "[{Provider}] The transcript read returned unreadable data", ProviderName);
            }

            return turns;
        }

        private async Task<string?> WaitForTranscriptAsync(IPage page, CancellationToken cancellationToken)
        {
            var deadline = Environment.TickCount64 + TranscriptWaitMs;

            while (Environment.TickCount64 < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();

                foreach (var selector in ContainerSelectors)
                {
                    try
                    {
                        var count = await page.EvaluateAsync<int>(
                            "sel => document.querySelectorAll(sel).length",
                            selector);
                        if (count > 0)
                        {
                            return selector;
                        }
                    }
                    catch (PlaywrightException)
                    {
                        // The page can still be navigating; keep polling until the deadline.
                    }
                }

                await page.WaitForTimeoutAsync(300);
            }

            return null;
        }

        /// <summary>
        /// Finds the element that actually scrolls the transcript (some products scroll an
        /// inner pane, others the document), stores it on window.__cfHost and rewinds to the
        /// top so collection starts at the first message.
        /// </summary>
        private async Task PrepareScrollHostAsync(IPage page)
        {
            var selector = string.Join(",", ContainerSelectors);

            try
            {
                var json = await page.EvaluateAsync<string>(
                    """
                    (selector) => {
                      const scrollable = (el) => {
                        if (!el) return false;
                        const style = getComputedStyle(el);
                        return /(auto|scroll)/.test(style.overflowY) && el.scrollHeight - el.clientHeight > 200;
                      };

                      const first = document.querySelector(selector);
                      let host = null;
                      let node = first ? first.parentElement : null;
                      while (node && node !== document.body && node !== document.documentElement) {
                        if (scrollable(node)) { host = node; break; }
                        node = node.parentElement;
                      }

                      if (!host) {
                        let best = null;
                        for (const el of Array.from(document.querySelectorAll('div,main,section'))) {
                          if (scrollable(el) && (!best || el.scrollHeight > best.scrollHeight)) best = el;
                        }
                        const se = document.scrollingElement || document.documentElement;
                        host = best && se && best.scrollHeight > se.scrollHeight + 200 ? best : se;
                      }

                      window.__cfHost = host;
                      if (host) host.scrollTop = 0;
                      window.scrollTo(0, 0);

                      return JSON.stringify({ height: host ? host.scrollHeight : 0, viewport: host ? host.clientHeight : 0 });
                    }
                    """,
                    selector);

                _logger.LogInformation(
                    "[{Provider}] Transcript scroll host resolved: {State}",
                    ProviderName,
                    json);
            }
            catch (PlaywrightException ex)
            {
                _logger.LogDebug(ex, "[{Provider}] Could not resolve the transcript scroll host", ProviderName);
            }
        }

        /// <summary>
        /// Moves the transcript one step down and reports whether the end is reached.
        /// </summary>
        private async Task<bool> ScrollStepAsync(IPage page)
        {
            try
            {
                var json = await page.EvaluateAsync<string>(
                    """
                    (factor) => {
                      let host = window.__cfHost;
                      if (!host || !document.contains(host)) {
                        host = document.scrollingElement || document.documentElement;
                      }
                      if (!host) return 'true';

                      const step = Math.max(320, host.clientHeight * factor);
                      host.scrollTop = Math.min(host.scrollHeight, host.scrollTop + step);
                      const bottom = host.scrollTop + host.clientHeight >= host.scrollHeight - 8;
                      return bottom ? 'true' : 'false';
                    }
                    """,
                    ScrollStepFactor);

                return string.Equals(json, "true", StringComparison.OrdinalIgnoreCase);
            }
            catch (PlaywrightException ex)
            {
                _logger.LogDebug(ex, "[{Provider}] A scroll step failed", ProviderName);
                return false;
            }
        }

        private async Task DismissConsentAsync(IPage page)
        {
            foreach (var label in ConsentButtonLabels)
            {
                try
                {
                    var button = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions
                    {
                        Name = label,
                        Exact = false
                    }).First;

                    if (await button.CountAsync() == 0)
                    {
                        continue;
                    }

                    await button.ClickAsync(new LocatorClickOptions { Timeout = 1500 });
                    _logger.LogInformation("[{Provider}] Dismissed a consent prompt ({Label})", ProviderName, label);
                    return;
                }
                catch (PlaywrightException)
                {
                    // Consent prompts are optional and differ per region; never fail on them.
                }
            }
        }

        private async Task<string?> ReadTitleAsync(IPage page)
        {
            try
            {
                var raw = await page.EvaluateAsync<string?>(TitleExpression);
                return CleanTitle(raw);
            }
            catch (PlaywrightException ex)
            {
                _logger.LogDebug(ex, "[{Provider}] Conversation title could not be read", ProviderName);
                return null;
            }
        }

        private static string? TryGetHost(string url)
        {
            return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : null;
        }

        private sealed record CollectedTurn(string Key, string Role, string Content, DateTime? Timestamp);

        private sealed record CollectedConversation(List<ChatMessage> Messages, int Rounds, int Turns);
    }
}
