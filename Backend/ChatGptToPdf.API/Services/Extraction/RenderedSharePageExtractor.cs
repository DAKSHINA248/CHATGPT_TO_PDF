using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    /// navigates, waits for the provider's transcript container, then hands the scrolling and
    /// collection to <see cref="TranscriptCollector"/>, which reads the transcript in
    /// overlapping steps and proves that the whole conversation was seen.
    ///
    /// Subclasses provide only what is genuinely provider specific: the transcript selectors,
    /// the JavaScript that maps turns to {key, role, content}, the scroll step, the loading
    /// indicator and the title.
    /// </summary>
    public abstract class RenderedSharePageExtractor : IConversationExtractor
    {
        protected const int NavigationTimeoutMs = 45_000;
        protected const int TranscriptWaitMs = 30_000;

        private static readonly string[] ConsentButtonLabels =
        {
            "Accept All Cookies", "Reject All", "Accept all", "I agree", "Stay logged out", "Got it"
        };

        private readonly ChatBrowserHost _host;
        private readonly ILogger _logger;
        private readonly TranscriptCollector _collector;

        protected RenderedSharePageExtractor(ChatBrowserHost host, ILogger logger)
        {
            _host = host;
            _logger = logger;
            _collector = new TranscriptCollector(logger);
        }

        public abstract ConversationProvider Provider { get; }

        protected string ProviderName => ConversationProviders.DisplayName(Provider);

        /// <summary>Logger shared with the base reader.</summary>
        protected ILogger Logger => _logger;

        /// <summary>Transcript containers, most specific first.</summary>
        protected abstract IReadOnlyList<string> ContainerSelectors { get; }

        /// <summary>
        /// JavaScript body (no function wrapper) executed inside an async function whose scope
        /// already contains the DOM-to-Markdown helpers. Must return a JSON array of
        /// <c>{ key, role, content, timestamp? }</c>.
        /// </summary>
        protected abstract string CollectBody { get; }

        /// <summary>
        /// The one selector that identifies a turn. Counting and focusing never use the whole
        /// container union, because a container can hold its own turn nodes.
        /// </summary>
        protected virtual string TurnSelector => ContainerSelectors[0];

        /// <summary>
        /// Fraction of the transcript viewport moved per scroll step. Kept below one viewport so
        /// a virtualised page never unmounts a turn before it is read.
        /// </summary>
        protected virtual double ScrollStepFactor => 0.65;

        /// <summary>Provider loading indicators; while one is visible the transcript is not settled.</summary>
        protected virtual string LoadingSelector => string.Empty;

        /// <summary>
        /// Optional JavaScript body that reads a transcript the provider serialises into the page
        /// itself (a hydration payload). It must return a JSON string of
        /// <c>{ complete, rows, messages: [{ key, role, content }] }</c> or the string
        /// <c>null</c>. The rendered DOM is not a transcript on some share pages: it mounts one
        /// window of empty turn shells and never writes the text of the other turns. The page
        /// payload carries every message, so it is read before any scrolling.
        /// </summary>
        protected virtual string? EmbeddedTranscriptBody => null;

        /// <summary>
        /// Optional reader for a structured transcript the provider serves to its own share
        /// page (a REST endpoint on the provider's domain). It runs with the page's own browser
        /// session, so no credentials, cookies or headers leave the provider. Returning null
        /// sends the extraction back to the embedded payload and the rendered DOM.
        /// </summary>
        protected virtual Task<IReadOnlyList<ChatMessage>?> TryReadStructuredTranscriptAsync(
            IPage page,
            string finalUrl,
            CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ChatMessage>?>(null);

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

                    var structured = await TryReadStructuredTranscriptAsync(page, finalUrl, cancellationToken);
                    if (structured is { Count: > 0 })
                    {
                        var structuredTitle = await ReadTitleAsync(page);
                        var structuredDiagnostics = new ExtractionDiagnostics(
                            ProviderName,
                            "structured-transcript",
                            0,
                            0,
                            0,
                            structured.Count,
                            structured.Count,
                            0,
                            0,
                            true,
                            true,
                            true,
                            true,
                            false,
                            true,
                            null,
                            stopwatch.ElapsedMilliseconds);

                        _logger.LogInformation(
                            "[{Provider}] Structured transcript read {Messages} messages in {Elapsed} ms; complete=True",
                            ProviderName,
                            structured.Count,
                            stopwatch.ElapsedMilliseconds);

                        return new ProviderExtractionResult(
                            Provider,
                            structuredTitle,
                            new List<ChatMessage>(structured),
                            url,
                            finalUrl,
                            structured.Count,
                            0,
                            "structured-transcript",
                            true,
                            null,
                            structuredDiagnostics);
                    }

                    // The page's own serialised transcript is the most reliable source: it is the
                    // data the page renders from, so it holds every message, not one viewport.
                    var embeddedTurns = await TryReadEmbeddedTranscriptAsync(page);
                    if (embeddedTurns != null)
                    {
                        var embeddedMessages = BuildMessages(embeddedTurns);

                        // Every embedded message must survive cleaning, or the payload is not
                        // a usable transcript and the DOM reader gets its chance.
                        if (embeddedMessages.Count == embeddedTurns.Count && embeddedMessages.Count > 0)
                        {
                            var embeddedTitle = await ReadTitleAsync(page);
                            var embeddedDiagnostics = new ExtractionDiagnostics(
                                ProviderName,
                                "embedded-transcript",
                                0,
                                0,
                                0,
                                embeddedTurns.Count,
                                embeddedMessages.Count,
                                0,
                                0,
                                true,
                                true,
                                true,
                                true,
                                false,
                                true,
                                null,
                                stopwatch.ElapsedMilliseconds);

                            _logger.LogInformation(
                                "[{Provider}] Embedded transcript read {Messages} messages from {Rows} serialised rows in {Elapsed} ms; complete=True",
                                ProviderName,
                                embeddedMessages.Count,
                                embeddedTurns.Count,
                                stopwatch.ElapsedMilliseconds);

                            return new ProviderExtractionResult(
                                Provider,
                                embeddedTitle,
                                embeddedMessages,
                                url,
                                finalUrl,
                                embeddedTurns.Count,
                                0,
                                "script#octane-conversation-transcript",
                                true,
                                null,
                                embeddedDiagnostics);
                        }

                        _logger.LogInformation(
                            "[{Provider}] The embedded transcript dropped content during cleaning ({Kept} of {Rows}); using the rendered DOM",
                            ProviderName,
                            embeddedMessages.Count,
                            embeddedTurns.Count);
                    }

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

                    var driver = new PlaywrightTranscriptDriver(page, CollectBody, _logger, ProviderName);
                    var collection = await _collector.CollectAsync(
                        driver,
                        string.Join(",", ContainerSelectors),
                        ScrollStepFactor,
                        ProviderName,
                        LoadingSelector,
                        cancellationToken,
                        TurnSelector);

                    var messages = BuildMessages(collection.Turns);

                    if (messages.Count == 0)
                    {
                        _logger.LogWarning(
                            "[{Provider}] The transcript rendered no readable messages for {Url}",
                            ProviderName,
                            finalUrl);
                        return null;
                    }

                    var title = await ReadTitleAsync(page);
                    var diagnostics = collection.Diagnostics;

                    _logger.LogInformation(
                        "[{Provider}] Extraction finished in {Elapsed} ms: {Messages} messages, complete={Complete}, {Rounds} scroll rounds, {Rendered} rendered turns, title: {Title}",
                        ProviderName,
                        stopwatch.ElapsedMilliseconds,
                        messages.Count,
                        diagnostics.Complete,
                        collection.Rounds,
                        collection.RenderedTurns,
                        title ?? "(none)");

                    if (!diagnostics.Complete)
                    {
                        _logger.LogWarning(
                            "[{Provider}] Extraction is incomplete for {Url}: {Reason}",
                            ProviderName,
                            finalUrl,
                            diagnostics.IncompleteReason ?? "the transcript boundary could not be verified");
                    }

                    return new ProviderExtractionResult(
                        Provider,
                        title,
                        messages,
                        url,
                        finalUrl,
                        collection.RenderedTurns,
                        collection.Rounds,
                        string.Join(",", ContainerSelectors),
                        diagnostics.Complete,
                        diagnostics.IncompleteReason,
                        diagnostics);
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

        private static List<ChatMessage> BuildMessages(IReadOnlyList<TranscriptTurn> turns)
        {
            var messages = new List<ChatMessage>(turns.Count);

            foreach (var turn in turns)
            {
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

            return messages;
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

        /// <summary>
        /// Reads the provider's serialised transcript. Returns null when the page has none, when
        /// it is marked incomplete, or when the payload cannot be parsed, so the caller always
        /// has a safe path back to the rendered DOM.
        /// </summary>
        protected async Task<IReadOnlyList<TranscriptTurn>?> TryReadEmbeddedTranscriptAsync(IPage page)
        {
            var body = EmbeddedTranscriptBody;
            if (string.IsNullOrWhiteSpace(body))
            {
                return null;
            }

            string? json;
            try
            {
                json = await page.EvaluateAsync<string>($"() => {{ {body} }}");
            }
            catch (PlaywrightException ex)
            {
                _logger.LogDebug(ex, "[{Provider}] The embedded transcript could not be read", ProviderName);
                return null;
            }

            if (string.IsNullOrWhiteSpace(json) || json.Trim() == "null")
            {
                return null;
            }

            try
            {
                using var document = System.Text.Json.JsonDocument.Parse(json);
                var root = document.RootElement;

                if (!root.TryGetProperty("complete", out var completeElement) ||
                    completeElement.ValueKind != System.Text.Json.JsonValueKind.True)
                {
                    _logger.LogInformation(
                        "[{Provider}] The embedded transcript reports itself incomplete; using the rendered DOM",
                        ProviderName);
                    return null;
                }

                if (!root.TryGetProperty("messages", out var messagesElement) ||
                    messagesElement.ValueKind != System.Text.Json.JsonValueKind.Array)
                {
                    return null;
                }

                var turns = new List<TranscriptTurn>(messagesElement.GetArrayLength());
                foreach (var message in messagesElement.EnumerateArray())
                {
                    var role = message.TryGetProperty("role", out var roleElement) ? roleElement.GetString() : null;
                    var content = message.TryGetProperty("content", out var contentElement) ? contentElement.GetString() : null;
                    var key = message.TryGetProperty("key", out var keyElement) ? keyElement.GetString() : null;

                    if (string.IsNullOrWhiteSpace(role) || string.IsNullOrWhiteSpace(content))
                    {
                        return null;
                    }

                    turns.Add(new TranscriptTurn(key ?? string.Empty, role.Trim().ToLowerInvariant(), content, null));
                }

                return turns.Count == 0 ? null : turns;
            }
            catch (System.Text.Json.JsonException ex)
            {
                _logger.LogWarning(ex, "[{Provider}] The embedded transcript returned unreadable data", ProviderName);
                return null;
            }
        }

        private static string? TryGetHost(string url)
        {
            return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : null;
        }
    }
}
