using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChatGptToPdf.API.Services.Extraction;
using ChatGptToPdf.API.Services.Helpers;
using ChatGptToPdf.API.Services.Interfaces;

namespace ChatGptToPdf.API.Services.Implementations
{
    public class ChatService : IChatService
    {
        private const string BrowserUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36";

        private static readonly Regex ShareIdRegex = new(
            @"/share/(?:e/)?([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<ChatService> _logger;
        private readonly IReadOnlyList<IConversationExtractor> _extractors;

        public ChatService(
            IHttpClientFactory httpClientFactory,
            ILogger<ChatService> logger,
            IEnumerable<IConversationExtractor>? extractors = null)
        {
            _httpClientFactory = httpClientFactory;
            _logger = logger;
            _extractors = extractors?.ToList() ?? new List<IConversationExtractor>();
        }

        public async Task<string> FetchChatFromLink(string shareableLink)
        {
            var messages = await ProcessChatLink(shareableLink);
            return string.Join("\n\n", messages.Select(m => $"[{m.SenderType}] {m.Content}"));
        }

        public async Task<(List<ChatMessage> Messages, string? ChatName)> ProcessChatLinkWithMetadata(string shareableLink)
        {
            var stopwatch = Stopwatch.StartNew();

            if (!ConversationProviders.TryDetect(shareableLink, out var provider, out var detectionError))
            {
                throw new ArgumentException(detectionError);
            }

            var providerName = ConversationProviders.DisplayName(provider);
            _logger.LogInformation(
                "Detected provider {Provider} for shared conversation {Url}",
                providerName,
                shareableLink);

            // 1. Primary: read the conversation from the page as Chromium rendered it. Every
            //    provider has its own transcript structure, so the extractor is selected by the
            //    detected provider; they all return the same message model.
            var extractor = _extractors.FirstOrDefault(candidate =>
                candidate.Provider == provider && candidate.CanHandle(new Uri(shareableLink.Trim())));

            if (extractor != null)
            {
                ProviderExtractionResult? result = null;
                try
                {
                    result = await extractor.TryExtractAsync(shareableLink, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "{Provider} rendered extraction failed for {Url}", providerName, shareableLink);
                }

                if (result != null)
                {
                    var renderedMessages = PrepareMessages(result.Messages);
                    var renderedValidation = ConversationValidator.Validate(renderedMessages);
                    var renderedBlocks = renderedMessages.Sum(message => CountContentBlocks(message.Content));

                    _logger.LogInformation(
                        "{Provider} extraction read {TotalMessages} messages ({UserMessages} user, {AssistantMessages} assistant), {Blocks} content blocks from {Turns} turns in {Rounds} scroll rounds ({Elapsed} ms); original URL {OriginalUrl}, final URL {FinalUrl}",
                        providerName,
                        renderedMessages.Count,
                        renderedMessages.Count(m => m.SenderType == Models.Enums.SenderType.User),
                        renderedMessages.Count(m => m.SenderType == Models.Enums.SenderType.Assistant),
                        renderedBlocks,
                        result.TurnCount,
                        result.ScrollRounds,
                        stopwatch.ElapsedMilliseconds,
                        result.SourceUrl,
                        result.FinalUrl);

                    foreach (var warning in renderedValidation.WarningList)
                    {
                        _logger.LogInformation(
                            "{Provider} extraction warning for {Url}: {Warning}",
                            providerName,
                            shareableLink,
                            warning);
                    }

                    // Structured validation is not proof of completeness: a 150 message
                    // conversation that yielded 20 valid messages passes structure checks. The
                    // extractor's own completion evidence decides whether this result is used.
                    if (renderedValidation.IsValid && result.Complete)
                    {
                        _logger.LogInformation(
                            "Extraction complete from rendered DOM: {TotalMessages} messages ({UserMessages} user, {AssistantMessages} assistant), validation {Result}",
                            renderedValidation.TotalMessages,
                            renderedValidation.UserCount,
                            renderedValidation.AssistantCount,
                            "passed");
                        return (PreserveOrder(renderedMessages), result.Title);
                    }

                    if (!result.Complete)
                    {
                        _logger.LogWarning(
                            "{Provider} rendered extraction of {Url} is incomplete: {Reason}. Only {TotalMessages} of the conversation's messages could be verified, so this source is not accepted",
                            providerName,
                            shareableLink,
                            result.IncompleteReason ?? "the transcript boundary could not be verified",
                            renderedValidation.TotalMessages);
                    }
                    else
                    {
                        _logger.LogWarning(
                            "{Provider} rendered extraction failed validation for {Url}: {Errors}",
                            providerName,
                            shareableLink,
                            renderedValidation.DescribeErrors());
                    }
                }
            }

            // The structured share-API / share-HTML fallbacks below only exist for ChatGPT.
            if (provider != ConversationProvider.ChatGpt)
            {
                throw new InvalidOperationException(
                    $"Could not extract the full conversation from this {providerName} share link. " +
                    "Open the link in a browser to confirm it is still public and available, then try again. " +
                    "The page was opened, but the whole conversation (first message to last message) could not be verified, " +
                    "so no PDF was generated.");
            }

            var shareId = ExtractShareId(shareableLink);
            string? chatName = null;

            using var session = CreateBrowserSession();

            // 2. Public share API: the structured conversation payload (complete conversation,
            //    no rendered markup, includes timestamps and message ids).
            if (!string.IsNullOrEmpty(shareId))
            {
                var apiJson = await TryFetchShareApiAsync(session, shareableLink, shareId);
                if (!string.IsNullOrWhiteSpace(apiJson))
                {
                    chatName ??= ExtractChatNameFromShareApi(apiJson);
                    var apiMessages = PrepareMessages(ChatParserHelper.ParseMessages(apiJson, LogParseIssue));
                    if (TryAccept(shareableLink, "share API", apiMessages, out var accepted))
                    {
                        return (accepted, chatName);
                    }
                }
            }

            // 3. Share page HTML: parses the serialized Turbo-Stream / React Router payload.
            string? html = null;
            try
            {
                _logger.LogInformation("Fetching share page HTML: {Link}", shareableLink);
                html = await FetchHtmlAsync(session, shareableLink);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Share page direct fetch failed for {Link}", shareableLink);
            }

            chatName ??= ExtractChatNameFromHtml(html);

            if (!string.IsNullOrWhiteSpace(html))
            {
                var htmlMessages = PrepareMessages(ChatParserHelper.ParseMessages(html, LogParseIssue));
                if (TryAccept(shareableLink, "share page HTML", htmlMessages, out var accepted))
                {
                    return (accepted, chatName);
                }
            }

            // 4. Last resort: reader proxy. Its output is a rendered text slice, so it is only
            //    accepted when it still carries an explicit role layout and passes validation;
            //    an arbitrary fragment of a page is never exported as a conversation.
            var readerContent = await FetchViaReaderAsync(shareableLink);
            if (!string.IsNullOrWhiteSpace(readerContent))
            {
                chatName ??= ExtractChatNameFromReader(readerContent);
                var readerMessages = PrepareMessages(ChatParserHelper.ParseMessages(readerContent, LogParseIssue));
                if (TryAccept(shareableLink, "reader fallback", readerMessages, out var accepted))
                {
                    return (accepted, chatName);
                }

                _logger.LogWarning(
                    "Reader fallback for {Url} did not yield a complete, validated conversation ({Count} candidate messages); ignoring it",
                    shareableLink,
                    readerMessages.Count);
            }

            throw new InvalidOperationException(
                "Could not extract the full conversation from this share link. " +
                "Make sure it is an active, publicly shared ChatGPT conversation. " +
                "The page was opened, but no complete, validated message list could be read from it.");
        }

        /// <summary>
        /// Cleans markup out of every extracted message and drops empty/system entries, so the
        /// conversation model only ever holds readable message text.
        /// </summary>
        private static List<ChatMessage> PrepareMessages(IEnumerable<ChatMessage>? messages)
        {
            if (messages == null)
            {
                return new List<ChatMessage>();
            }

            var prepared = new List<ChatMessage>();
            foreach (var message in messages)
            {
                if (message.SenderType != Models.Enums.SenderType.User &&
                    message.SenderType != Models.Enums.SenderType.Assistant)
                {
                    continue;
                }

                var content = ConversationContentCleaner.Clean(message.Content);
                if (string.IsNullOrWhiteSpace(content))
                {
                    continue;
                }

                prepared.Add(new ChatMessage
                {
                    SenderType = message.SenderType,
                    Content = content,
                    Timestamp = message.Timestamp,
                    MessageId = message.MessageId
                });
            }

            return PreserveOrder(prepared);
        }

        /// <summary>
        /// Keeps the order the source reported (the transcript order) and removes repeats that
        /// some payloads carry for the same message id.
        /// </summary>
        private static List<ChatMessage> PreserveOrder(List<ChatMessage> messages)
        {
            var ordered = new List<ChatMessage>(messages.Count);
            var seenIds = new HashSet<string>(StringComparer.Ordinal);

            foreach (var message in messages)
            {
                if (!string.IsNullOrEmpty(message.MessageId) && !seenIds.Add(message.MessageId))
                {
                    continue;
                }

                ordered.Add(message);
            }

            return ordered;
        }

        /// <summary>
        /// Validates a candidate extraction before it is accepted. A source that produced an
        /// incomplete or markup-laden conversation is rejected so the next source can run.
        /// </summary>
        private bool TryAccept(string shareableLink, string source, List<ChatMessage> messages, out List<ChatMessage> accepted)
        {
            accepted = messages;
            if (messages.Count == 0)
            {
                return false;
            }

            var validation = ConversationValidator.Validate(messages);
            var blockCount = messages.Sum(message => CountContentBlocks(message.Content));

            if (!validation.IsValid)
            {
                _logger.LogWarning(
                    "{Source} extraction for {Url} failed validation ({TotalMessages} messages, {Blocks} blocks): {Errors}",
                    source,
                    shareableLink,
                    validation.TotalMessages,
                    blockCount,
                    validation.DescribeErrors());
                return false;
            }

            _logger.LogInformation(
                "{Source} extraction succeeded for {Url}: {TotalMessages} messages ({UserMessages} user, {AssistantMessages} assistant), {Blocks} content blocks",
                source,
                shareableLink,
                validation.TotalMessages,
                validation.UserCount,
                validation.AssistantCount,
                blockCount);

            accepted = messages;
            return true;
        }

        /// <summary>
        /// Approximate number of content blocks in a message (paragraphs, code fences, tables,
        /// headings, list items). Used for extraction diagnostics only.
        /// </summary>
        private static int CountContentBlocks(string content)
        {
            if (string.IsNullOrWhiteSpace(content))
            {
                return 0;
            }

            var blocks = 1;
            blocks += CountOccurrences(content, "```") / 2;
            blocks += Regex.Matches(content, @"(?:^|\n)[ \t]*(?:#{1,6}[ \t]|\||[-*+][ \t]|\d+[.)][ \t])").Count;
            return blocks;
        }

        private static int CountOccurrences(string content, string token)
        {
            var count = 0;
            var index = 0;
            while ((index = content.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += token.Length;
            }

            return count;
        }

        private void LogParseIssue(string message, Exception exception)
        {
            _logger.LogWarning(exception, "{ParseIssue}", message);
        }

        public async Task<List<ChatMessage>> ProcessChatLink(string shareableLink)
        {
            var (messages, _) = await ProcessChatLinkWithMetadata(shareableLink);
            return messages;
        }

        /// <summary>
        /// Extracts the display name of the chat from the share page HTML. The page title and
        /// the og:title meta carry the conversation title; both are tried, auditing the
        /// responses against chat-provider branding without discarding genuine titles.
        /// </summary>
        internal static string? ExtractChatNameFromHtml(string? html)
        {
            if (string.IsNullOrWhiteSpace(html))
                return null;

            var head = html[..Math.Min(html.Length, 200_000)];

            // The <title> tag is the best source: it holds the conversation name with
            // optional provider chrome ("ChatGPT - ..."), which CleanChatName strips.
            var titleMatch = TitleTagRegex.Match(head);
            var cleaned = titleMatch.Success ? CleanChatName(titleMatch.Groups[1].Value) : null;
            if (!string.IsNullOrWhiteSpace(cleaned))
            {
                return cleaned;
            }

            // Fallback: the og:title meta. On some ChatGPT share pages it is the real
            // title, on others just "Check out this chat" — acceptable when the <title>
            // produced nothing better.
            var ogMatch = OgTitleRegex1.Match(head);
            if (!ogMatch.Success)
            {
                ogMatch = OgTitleRegex2.Match(head);
            }

            return ogMatch.Success ? CleanChatName(ogMatch.Groups[1].Value) : null;
        }

        private static string? ExtractChatNameFromShareApi(string apiJson)
        {
            try
            {
                using var document = JsonDocument.Parse(apiJson);
                if (document.RootElement.TryGetProperty("title", out var title) &&
                    title.ValueKind == JsonValueKind.String)
                {
                    return CleanChatName(title.GetString());
                }
            }
            catch (JsonException)
            {
                // Not valid JSON; the parser handles errors already.
            }

            return null;
        }

        /// <summary>
        /// The reader proxy prefixes its plain-text output with a "Title: ..." header.
        /// </summary>
        private static string? ExtractChatNameFromReader(string readerContent)
        {
            var head = readerContent[..Math.Min(readerContent.Length, 2_000)];
            var match = ReaderTitleRegex.Match(head);
            return match.Success ? CleanChatName(match.Groups[1].Value) : null;
        }

        /// <summary>
        /// Normalizes an extracted title: collapses whitespace, removes provider branding
        /// ("ChatGPT - "{, "| Gemini") and caps the length so it works as a PDF name.
        /// Returns null when nothing usable remains.
        /// </summary>
        internal static string? CleanChatName(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            var name = WebUtility.HtmlDecode(raw);
            name = Regex.Replace(name, "\\s+", " ").Trim();

            // Strip provider prefixes/suffixes like "ChatGPT - ", "Gemini: ", " | ChatGPT".
            name = PrefixBrandRegex.Replace(name, "");
            name = SuffixBrandRegex.Replace(name, "");
            name = name.Trim().Trim('\"', '\u201C', '\u201D').Trim();

            if (name.Length == 0)
                return null;

            if (ProviderBrandOnlyRegex.IsMatch(name))
                return null;

            if (name.Length > 100)
                name = name[..100].Trim();

            return name.Length == 0 ? null : name;
        }

        private static readonly Regex TitleTagRegex = new(
            @"<title[^>]*>(.*?)</title>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline);

        private static readonly Regex OgTitleRegex1 = new(
            @"<meta[^>]+(?:property|name)=[""']og:title[""'][^>]+content=[""']([^""']*)[""']",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex OgTitleRegex2 = new(
            @"<meta[^>]+content=[""']([^""']*)[""'][^>]+(?:property|name)=[""']og:title[""']",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex ReaderTitleRegex = new(
            @"^Title:\s*(.+)$",
            RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.IgnoreCase);

        private static readonly Regex PrefixBrandRegex = new(
            @"^(?:ChatGPT|Gemini|Grok|ShareGPT)\s*[-\u2013\u2014:]\s*",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex SuffixBrandRegex = new(
            @"\s*[-\u2013\u2014|]\s*(?:ChatGPT|Gemini|OpenAI|Grok|Shared (?:ChatGPT|Gemini|Grok) Conversation)\s*$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex ProviderBrandOnlyRegex = new(
            @"^(?:ChatGPT|Gemini|OpenAI|Grok)$",
            RegexOptions.IgnoreCase);

        public bool IsValidChatGptLink(string link)
        {
            return ConversationProviders.TryDetect(link, out _, out _);
        }

        /// <summary>
        /// Provider name used for the document header, theme and generated file name.
        /// </summary>
        public string GetProviderName(string link)
        {
            return ConversationProviders.TryDetect(link, out var provider, out _)
                ? ConversationProviders.DisplayName(provider)
                : ConversationProviders.DisplayName(ConversationProvider.ChatGpt);
        }

        private async Task<string> FetchHtmlAsync(HttpClient session, string url)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,*/*;q=0.8");
            request.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
            request.Headers.TryAddWithoutValidation("Sec-Ch-Ua", "\"Chromium\";v=\"130\", \"Google Chrome\";v=\"130\", \"Not?A_Brand\";v=\"99\"");
            request.Headers.TryAddWithoutValidation("Sec-Ch-Ua-Mobile", "?0");
            request.Headers.TryAddWithoutValidation("Sec-Ch-Ua-Platform", "\"Windows\"");
            request.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", "document");
            request.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "navigate");
            request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "none");
            request.Headers.TryAddWithoutValidation("Sec-Fetch-User", "?1");
            request.Headers.TryAddWithoutValidation("Upgrade-Insecure-Requests", "1");

            var response = await session.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync();
        }

        private async Task<string?> TryFetchShareApiAsync(HttpClient session, string shareableLink, string shareId)
        {
            var apiUrls = new[]
            {
                $"https://chatgpt.com/backend-api/share/{shareId}",
                $"https://chatgpt.com/backend-anon/share/{shareId}"
            };

            foreach (var apiUrl in apiUrls)
            {
                try
                {
                    _logger.LogInformation("Fetching share API {Url}", apiUrl);
                    using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
                    request.Headers.TryAddWithoutValidation("Accept", "application/json");
                    request.Headers.Referrer = new Uri(shareableLink);
                    request.Headers.TryAddWithoutValidation("Origin", "https://chatgpt.com");
                    request.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", "empty");
                    request.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "cors");
                    request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");

                    var response = await session.SendAsync(request);
                    if (response.IsSuccessStatusCode)
                    {
                        var json = await response.Content.ReadAsStringAsync();
                        if (!string.IsNullOrWhiteSpace(json) && json.TrimStart().StartsWith('{'))
                        {
                            return json;
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Share API request failed for {Url}", apiUrl);
                }
            }

            return null;
        }

        private async Task<string> FetchViaReaderAsync(string shareableLink)
        {
            try
            {
                var readerUrl = $"https://r.jina.ai/{shareableLink}";
                var client = _httpClientFactory.CreateClient("ChatGpt");
                using var request = new HttpRequestMessage(HttpMethod.Get, readerUrl);
                request.Headers.TryAddWithoutValidation("Accept", "text/plain");
                var response = await client.SendAsync(request);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Reader fallback failed for {Link}", shareableLink);
                return string.Empty;
            }
        }

        private static HttpClient CreateBrowserSession()
        {
            var handler = new SocketsHttpHandler
            {
                CookieContainer = new CookieContainer(),
                UseCookies = true,
                AutomaticDecompression = DecompressionMethods.All,
                AllowAutoRedirect = true,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2)
            };

            var client = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = TimeSpan.FromSeconds(90)
            };

            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
            return client;
        }

        private static string? ExtractShareId(string shareableLink)
        {
            var match = ShareIdRegex.Match(shareableLink);
            return match.Success ? match.Groups[1].Value : null;
        }
    }
}
