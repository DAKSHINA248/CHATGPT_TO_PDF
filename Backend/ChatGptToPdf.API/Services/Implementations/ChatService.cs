using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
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

        private static readonly string[] SupportedShareHosts =
        {
            "chatgpt.com",
            "chat.openai.com",
            "openai.com",
            "gemini.google.com",
            "share.gemini.google"
        };

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<ChatService> _logger;

        public ChatService(
            IHttpClientFactory httpClientFactory,
            ILogger<ChatService> logger)
        {
            _httpClientFactory = httpClientFactory;
            _logger = logger;
        }

        public async Task<string> FetchChatFromLink(string shareableLink)
        {
            var messages = await ProcessChatLink(shareableLink);
            return string.Join("\n\n", messages.Select(m => $"[{m.SenderType}] {m.Content}"));
        }

        public async Task<(List<ChatMessage> Messages, string? ChatName)> ProcessChatLinkWithMetadata(string shareableLink)
        {
            if (!IsValidChatGptLink(shareableLink))
            {
                throw new ArgumentException("Invalid shareable link. Please provide a public ChatGPT or Gemini conversation URL.");
            }

            var shareId = ExtractShareId(shareableLink);
            string? chatName = null;

            if (IsGeminiLink(shareableLink))
            {
                var (renderedMessages, geminiChatName) = await FetchGeminiMessagesAsync(shareableLink);
                chatName = geminiChatName;
                if (renderedMessages.Count > 0)
                {
                    return (renderedMessages, chatName);
                }
            }

            using var session = CreateBrowserSession();

            // 1. Primary: Fetch public share HTML page and parse embedded Turbo-Stream / React Router / DOM state
            string? html = null;
            try
            {
                _logger.LogInformation("Fetching share page: {Link}", shareableLink);
                html = await FetchHtmlAsync(session, shareableLink);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Share page direct fetch failed for {Link}", shareableLink);
            }

            chatName ??= ExtractChatNameFromHtml(html);

            if (!string.IsNullOrWhiteSpace(html))
            {
                var parsedMessages = ChatParserHelper.ParseMessages(html, (message, ex) => _logger.LogWarning(ex, "{ParseIssue}", message));
                if (parsedMessages.Count > 0)
                {
                    _logger.LogInformation("Successfully extracted {Count} messages from share page HTML", parsedMessages.Count);
                    return (parsedMessages, chatName);
                }
            }

            // 2. Fallback: Try backend share API endpoints (if public API enabled)
            if (!string.IsNullOrEmpty(shareId))
            {
                var apiJson = await TryFetchShareApiAsync(session, shareableLink, shareId);
                if (!string.IsNullOrWhiteSpace(apiJson))
                {
                    chatName ??= ExtractChatNameFromShareApi(apiJson);
                    var apiMessages = ChatParserHelper.ParseMessages(apiJson, (message, ex) => _logger.LogWarning(ex, "{ParseIssue}", message));
                    if (apiMessages.Count > 0)
                    {
                        _logger.LogInformation("Successfully extracted {Count} messages from share API", apiMessages.Count);
                        return (apiMessages, chatName);
                    }
                }
            }

            // 3. Fallback: Try web reader proxy
            var readerContent = await FetchViaReaderAsync(shareableLink);
            if (!string.IsNullOrWhiteSpace(readerContent))
            {
                chatName ??= ExtractChatNameFromReader(readerContent);
                var readerMessages = ChatParserHelper.ParseMessages(readerContent, (message, ex) => _logger.LogWarning(ex, "{ParseIssue}", message));
                if (readerMessages.Count > 0)
                {
                    _logger.LogInformation("Successfully extracted {Count} messages from reader fallback", readerMessages.Count);
                    return (readerMessages, chatName);
                }
            }

            throw new InvalidOperationException(
                "Could not extract messages from this share link. " +
                "Make sure it is an active, publicly shared ChatGPT or Gemini conversation and try again.");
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
            @"^(?:ChatGPT|Gemini|ShareGPT)\s*[-\u2013\u2014:]\s*",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex SuffixBrandRegex = new(
            @"\s*[-\u2013\u2014|]\s*(?:ChatGPT|Gemini|OpenAI)\s*$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex ProviderBrandOnlyRegex = new(
            @"^(?:ChatGPT|Gemini|OpenAI)$",
            RegexOptions.IgnoreCase);

        public bool IsValidChatGptLink(string link)
        {
            if (string.IsNullOrWhiteSpace(link))
            {
                return false;
            }

            if (!Uri.TryCreate(link, UriKind.Absolute, out var uri))
            {
                return false;
            }

            var host = uri.Host.ToLowerInvariant();
            var isSupportedHost = SupportedShareHosts.Any(domain =>
                host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith($".{domain}", StringComparison.OrdinalIgnoreCase));
            var isGeminiHost = host.Equals("gemini.google.com", StringComparison.OrdinalIgnoreCase) ||
                               host.Equals("share.gemini.google", StringComparison.OrdinalIgnoreCase);
            var isGeminiSharePath = isGeminiHost &&
                                    uri.AbsolutePath.Trim('/').Length > 0;

            return isSupportedHost &&
                   (isGeminiSharePath ||
                    link.Contains("/share/", StringComparison.OrdinalIgnoreCase) ||
                    link.Contains("/c/", StringComparison.OrdinalIgnoreCase) ||
                    link.Contains("/chat/", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsGeminiLink(string link)
        {
            return Uri.TryCreate(link, UriKind.Absolute, out var uri) &&
                   (uri.Host.Equals("gemini.google.com", StringComparison.OrdinalIgnoreCase) ||
                    uri.Host.Equals("share.gemini.google", StringComparison.OrdinalIgnoreCase));
        }

        private class GeminiTurnResult
        {
            public bool IsUser { get; set; }
            public string Content { get; set; } = string.Empty;
        }

        private async Task<(List<ChatMessage> Messages, string? ChatName)> FetchGeminiMessagesAsync(string shareableLink)
        {
            try
            {
                // Resolve shortlink if needed (e.g. share.gemini.google/xyz -> gemini.google.com/share/abc?skid=...)
                var targetUrl = shareableLink;
                if (shareableLink.Contains("share.gemini.google"))
                {
                    try
                    {
                        var httpClient = _httpClientFactory.CreateClient();
                        var headReq = new HttpRequestMessage(HttpMethod.Get, shareableLink);
                        headReq.Headers.Add("User-Agent", BrowserUserAgent);
                        using var res = await httpClient.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead);
                        if (res.RequestMessage?.RequestUri != null)
                        {
                            targetUrl = res.RequestMessage.RequestUri.ToString();
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Failed to resolve redirect for {Link}", shareableLink);
                    }
                }

                _logger.LogInformation("Navigating to Gemini share URL: {Url}", targetUrl);

                using var playwright = await Playwright.CreateAsync();
                await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
                {
                    Headless = true
                });
                var page = await browser.NewPageAsync(new BrowserNewPageOptions
                {
                    UserAgent = BrowserUserAgent
                });

                try
                {
                    await page.GotoAsync(targetUrl, new PageGotoOptions
                    {
                        WaitUntil = WaitUntilState.DOMContentLoaded,
                        Timeout = 35000
                    });
                }
                catch
                {
                    await page.GotoAsync(shareableLink, new PageGotoOptions
                    {
                        WaitUntil = WaitUntilState.Load,
                        Timeout = 35000
                    });
                }

                // Handle possible Google consent dialogs or modals
                try
                {
                    var consentBtn = page.Locator("button:has-text('Accept all'), button:has-text('I agree'), button:has-text('Stay logged out'), button:has-text('Accept')").First;
                    if (await consentBtn.CountAsync() > 0)
                    {
                        await consentBtn.ClickAsync(new LocatorClickOptions { Timeout = 2000 });
                    }
                }
                catch { }

                // The shared Gemini page exposes the conversation name in its document title.
                string? geminiChatName = null;
                try
                {
                    geminiChatName = CleanChatName(await page.TitleAsync());
                }
                catch
                {
                    // Title read is best-effort only.
                }

                // Wait for conversation elements to render
                try
                {
                    await page.WaitForSelectorAsync(
                        "user-query-content, response-container, model-response, message-content, [data-test-id='user-query'], .user-query-container, .response-container, chat-turn, conversation-turn, .conversation-container",
                        new PageWaitForSelectorOptions { Timeout = 12000 });
                }
                catch
                {
                    await page.WaitForTimeoutAsync(3000);
                }

                const string extractionScript = @"() => {
                    function cleanText(text) {
                        return text ? text.replace(/\u00A0/g, ' ') : '';
                    }

                    function elementToMarkdown(element) {
                        if (!element) return '';
                        const clone = element.cloneNode(true);

                        // Remove noisy UI elements (buttons, copy controls, action bars, icons)
                        const unwantedSelectors = [
                            'button',
                            '.code-block-decoration-copy-button',
                            '[aria-label*=""Copy""]',
                            '[aria-label*=""copy""]',
                            '.copy-code-button',
                            '.toolbar',
                            '.action-buttons',
                            '.actions-container',
                            '.feedback-container',
                            '.sources-container',
                            'mat-icon',
                            'svg'
                        ];
                        for (const selector of unwantedSelectors) {
                            clone.querySelectorAll(selector).forEach(el => el.remove());
                        }

                        function nodeToMarkdown(node) {
                            if (node.nodeType === Node.TEXT_NODE) {
                                return cleanText(node.textContent);
                            }

                            if (node.nodeType !== Node.ELEMENT_NODE) {
                                return '';
                            }

                            const tagName = node.tagName.toLowerCase();

                            // 1. Code blocks (<code-block>, pre, div.code-container, etc.)
                            if (tagName === 'code-block' || 
                                (tagName === 'div' && (node.className && (typeof node.className === 'string' && (node.className.includes('code-block') || node.className.includes('code-container'))))) || 
                                (tagName === 'pre' && !node.closest('code-block'))) {
                                
                                let lang = '';
                                const header = node.querySelector('.code-block-header, .header, [class*=""header""], [class*=""language""]');
                                if (header) {
                                    lang = header.textContent.trim().toLowerCase();
                                }
                                const codeEl = node.querySelector('code, pre, .code-block-internal, .formatted-code') || node;
                                const codeClass = (codeEl.getAttribute('class') || '') + ' ' + (node.getAttribute('class') || '');
                                const langMatch = codeClass.match(/language-([a-zA-Z0-9_-]+)/);
                                if (langMatch) {
                                    lang = langMatch[1];
                                } else if (!lang || lang === 'copy' || lang === 'code' || lang === 'share') {
                                    lang = '';
                                }

                                let codeContent = '';
                                if (codeEl) {
                                    codeContent = codeEl.innerText || codeEl.textContent || '';
                                } else {
                                    codeContent = node.innerText || node.textContent || '';
                                }

                                return '\n\n```' + lang + '\n' + codeContent.trim() + '\n```\n\n';
                            }

                            // 2. Headings
                            if (tagName === 'h1') return '\n\n# ' + getChildrenMarkdown(node).trim() + '\n\n';
                            if (tagName === 'h2') return '\n\n## ' + getChildrenMarkdown(node).trim() + '\n\n';
                            if (tagName === 'h3' || tagName === 'h4' || tagName === 'h5' || tagName === 'h6') return '\n\n### ' + getChildrenMarkdown(node).trim() + '\n\n';

                            // 3. Blockquotes
                            if (tagName === 'blockquote') {
                                const inner = getChildrenMarkdown(node).trim();
                                return '\n\n> ' + inner.replace(/\n+/g, '\n> ') + '\n\n';
                            }

                            // 4. Lists
                            if (tagName === 'ul') return '\n\n' + getListMarkdown(node, false) + '\n\n';
                            if (tagName === 'ol') return '\n\n' + getListMarkdown(node, true) + '\n\n';
                            if (tagName === 'li') return '* ' + getChildrenMarkdown(node).trim() + '\n';

                            // 5. Inline formatting
                            if (tagName === 'b' || tagName === 'strong') {
                                const text = getChildrenMarkdown(node).trim();
                                return text ? ` **${text}** ` : '';
                            }
                            if (tagName === 'i' || tagName === 'em') {
                                const text = getChildrenMarkdown(node).trim();
                                return text ? ` *${text}* ` : '';
                            }
                            if (tagName === 'code' && !node.closest('pre') && !node.closest('code-block')) {
                                const text = node.textContent.trim();
                                return text ? ` \`${text}\` ` : '';
                            }
                            if (tagName === 'a') {
                                const text = getChildrenMarkdown(node).trim();
                                const href = node.getAttribute('href');
                                return href ? `[${text || href}](${href})` : text;
                            }
                            if (tagName === 'hr') return '\n\n---\n\n';
                            if (tagName === 'br') return '\n';
                            if (tagName === 'p') return '\n\n' + getChildrenMarkdown(node).trim() + '\n\n';

                            // 6. Tables
                            if (tagName === 'table') return '\n\n' + tableToMarkdown(node) + '\n\n';

                            return getChildrenMarkdown(node);
                        }

                        function getChildrenMarkdown(parent) {
                            let result = '';
                            for (const child of parent.childNodes) {
                                result += nodeToMarkdown(child);
                            }
                            return result;
                        }

                        function getListMarkdown(listNode, isOrdered) {
                            let result = '';
                            let index = 1;
                            for (const child of listNode.children) {
                                if (child.tagName.toLowerCase() === 'li') {
                                    const prefix = isOrdered ? `${index++}. ` : '* ';
                                    result += prefix + getChildrenMarkdown(child).trim() + '\n';
                                }
                            }
                            return result;
                        }

                        function tableToMarkdown(tableNode) {
                            const rows = Array.from(tableNode.querySelectorAll('tr'));
                            if (rows.length === 0) return '';
                            let md = '';
                            let isFirstRow = true;
                            let colCount = 0;

                            for (const row of rows) {
                                const cells = Array.from(row.querySelectorAll('th, td'));
                                if (cells.length === 0) continue;

                                if (isFirstRow) {
                                    colCount = cells.length;
                                    md += '| ' + cells.map(c => cleanText(c.innerText || c.textContent).trim()).join(' | ') + ' |\n';
                                    md += '| ' + Array(colCount).fill('---').join(' | ') + ' |\n';
                                    isFirstRow = false;
                                } else {
                                    md += '| ' + cells.map(c => cleanText(c.innerText || c.textContent).trim()).join(' | ') + ' |\n';
                                }
                            }
                            return md;
                        }

                        return getChildrenMarkdown(clone).replace(/\n{3,}/g, '\n\n').trim();
                    }

                    const turns = [];
                    let elements = Array.from(document.querySelectorAll('user-query-content, response-container'));
                    if (elements.length === 0) {
                        elements = Array.from(document.querySelectorAll('model-response, message-content, [data-test-id=""user-query""]'));
                    }
                    
                    for (const el of elements) {
                        const tagName = el.tagName.toLowerCase();
                        const isUser = tagName === 'user-query-content' || 
                                       tagName === 'user-query' ||
                                       el.classList.contains('user-query-container') || 
                                       el.classList.contains('user-query') ||
                                       el.hasAttribute('data-test-id');
                        let content = elementToMarkdown(el);
                        if (isUser) {
                            content = content.replace(/^###\s*You said[^\n]*\n+/i, '')
                                             .replace(/^You said[^\n]*\n+/i, '')
                                             .replace(/^You asked[^\n]*\n+/i, '')
                                             .trim();
                        }
                        if (content) {
                            turns.push({
                                isUser: isUser,
                                content: content
                            });
                        }
                    }

                    return JSON.stringify(turns);
                }";

                var jsonResult = await page.EvaluateAsync<string>(extractionScript);
                var extractedTurns = System.Text.Json.JsonSerializer.Deserialize<List<GeminiTurnResult>>(jsonResult, new System.Text.Json.JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

                if (extractedTurns != null && extractedTurns.Count > 0)
                {
                    var messages = extractedTurns.Select(turn => new ChatMessage
                    {
                        SenderType = turn.IsUser ? Models.Enums.SenderType.User : Models.Enums.SenderType.Assistant,
                        Content = turn.Content,
                        Timestamp = DateTime.UtcNow
                    }).ToList();

                    _logger.LogInformation("Successfully extracted {Count} rich markdown messages from Gemini share page", messages.Count);
                    return (messages, geminiChatName);
                }

                return (new List<ChatMessage>(), geminiChatName);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Gemini browser extraction failed for {Link}", shareableLink);
                return (new List<ChatMessage>(), null);
            }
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
