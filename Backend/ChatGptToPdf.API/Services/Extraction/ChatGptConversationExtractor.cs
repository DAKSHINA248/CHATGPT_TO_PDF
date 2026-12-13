using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ChatGptToPdf.API.Models.Enums;
using ChatGptToPdf.API.Services.Helpers;
using ChatGptToPdf.API.Services.Implementations;
using Microsoft.Playwright;

namespace ChatGptToPdf.API.Services.Extraction
{
    /// <summary>
    /// Reads a shared ChatGPT conversation. The extraction script and selectors are the ones
    /// the corrected ChatGPT export was built and verified against; only the browser lifecycle
    /// and scroll loop are shared with the other providers.
    ///
    /// The conversation DOM is virtualised on long conversations, so the shared collector
    /// reads the transcript while it scrolls and every message keeps the identity the page
    /// gives it (message id or turn number), never its index in the current viewport.
    /// </summary>
    public sealed class ChatGptConversationExtractor : RenderedSharePageExtractor
    {
        private static readonly string[] Selectors =
        {
            "li[data-message-role]",
            "[data-message-author-role]",
            "article[data-testid^=\"conversation-turn\"]",
            "ol[data-conversation-transcript] > li"
        };

        public ChatGptConversationExtractor(ChatBrowserHost host, ILogger<ChatGptConversationExtractor> logger)
            : base(host, logger)
        {
        }

        public override ConversationProvider Provider => ConversationProvider.ChatGpt;

        protected override IReadOnlyList<string> ContainerSelectors => Selectors;

        public override bool CanHandle(Uri url) =>
            ConversationProviders.TryDetect(url.ToString(), out var provider, out _) && provider == Provider;

        protected override string? CleanTitle(string? raw) => ChatService.CleanChatName(raw);

        protected override string CollectBody => ProviderTranscriptScripts.ChatGptBody;

        /// <summary>
        /// The share page itself loads its conversation from
        /// <c>/backend-api/share/{id}</c> on chatgpt.com. That payload holds every message of the
        /// shared branch with its full text, including the final answer that the page's own
        /// serialised transcript shortens. The request runs in the page's browser session and
        /// stays on the provider domain. Messages the page never shows (visually hidden ones)
        /// and non-text parts are skipped.
        /// </summary>
        protected override async Task<IReadOnlyList<ChatMessage>?> TryReadStructuredTranscriptAsync(
            IPage page,
            string finalUrl,
            CancellationToken cancellationToken)
        {
            var match = ShareIdPattern.Match(finalUrl);
            if (!match.Success)
            {
                return null;
            }

            var shareId = match.Groups[1].Value;
            var endpoints = new[]
            {
                $"https://chatgpt.com/backend-api/share/{shareId}",
                $"https://chatgpt.com/backend-anon/share/{shareId}"
            };

            foreach (var endpoint in endpoints)
            {
                try
                {
                    var response = await page.APIRequest.GetAsync(endpoint, new APIRequestContextOptions
                    {
                        Timeout = 45_000,
                        Headers = new Dictionary<string, string>
                        {
                            ["Accept"] = "application/json",
                            ["Referer"] = finalUrl
                        }
                    });

                    if (!response.Ok)
                    {
                        Logger.LogDebug(
                            "[ChatGPT] Share payload endpoint {Endpoint} answered {Status}",
                            endpoint,
                            response.Status);
                        continue;
                    }

                    var rawBody = await response.TextAsync();
                    var messages = MapSharePayload(rawBody);
                    if (messages != null)
                    {
                        Logger.LogDebug(
                            "[ChatGPT] Share payload from {Endpoint}: {Bytes} chars, {Count} messages",
                            endpoint,
                            rawBody.Length,
                            messages.Count);

                        return await KeepLongestTextAsync(page, messages);
                    }
                }
                catch (PlaywrightException)
                {
                    // Try the next endpoint; the DOM reader remains the fallback.
                }
            }

            return null;
        }

        /// <summary>
        /// The share endpoint and the page payload come from the same conversation but can be
        /// cut at different points: the payload sometimes stops a little before the end of the
        /// last answer. When both sources hold the same turns, the longer text of each turn is
        /// kept, so a truncated copy never replaces the full one.
        /// </summary>
        private async Task<IReadOnlyList<ChatMessage>> KeepLongestTextAsync(
            IPage page,
            List<ChatMessage> messages)
        {
            var embedded = await TryReadEmbeddedTranscriptAsync(page);
            if (embedded == null || embedded.Count != messages.Count)
            {
                return messages;
            }

            var merged = new List<ChatMessage>(messages.Count);
            var extended = 0;

            for (var i = 0; i < messages.Count; i++)
            {
                var message = messages[i];
                var turn = embedded[i];
                var expectedRole = message.SenderType == SenderType.User ? "user" : "assistant";

                if (!string.Equals(turn.Role, expectedRole, StringComparison.OrdinalIgnoreCase))
                {
                    // Different turn order: the two sources do not describe the same view.
                    return messages;
                }

                var content = message.Content;
                if (turn.Content.Length > content.Length)
                {
                    var candidate = ConversationContentCleaner.Clean(turn.Content);
                    if (candidate.Length > content.Length)
                    {
                        content = candidate;
                        extended++;
                    }
                }

                merged.Add(new ChatMessage
                {
                    SenderType = message.SenderType,
                    Content = content,
                    Timestamp = message.Timestamp,
                    MessageId = message.MessageId
                });
            }

            if (extended > 0)
            {
                Logger.LogInformation(
                    "[ChatGPT] The page payload held longer text for {Count} message(s); kept the longer text",
                    extended);
            }

            return merged;
        }

        private static readonly System.Text.RegularExpressions.Regex ShareIdPattern = new(
            @"/share/(?:e/)?([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})",
            System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>
        /// Walks the conversation branch from <c>current_node</c> up through its parents and maps
        /// every user/assistant message with text. Returns null when the payload has no usable
        /// conversation, so the caller falls back to the page instead of exporting nothing.
        /// </summary>
        internal static List<ChatMessage>? MapSharePayload(string? body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return null;
            }

            try
            {
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;

                if (!root.TryGetProperty("mapping", out var mapping) || mapping.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                var branch = new List<string>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                string? current = root.TryGetProperty("current_node", out var nodeElement) && nodeElement.ValueKind == JsonValueKind.String
                    ? nodeElement.GetString()
                    : null;

                while (!string.IsNullOrEmpty(current) && seen.Add(current))
                {
                    branch.Add(current);
                    current = mapping.TryGetProperty(current, out var node) &&
                              node.TryGetProperty("parent", out var parent) &&
                              parent.ValueKind == JsonValueKind.String
                        ? parent.GetString()
                        : null;
                }

                if (branch.Count == 0)
                {
                    return null;
                }

                branch.Reverse();
                var messages = new List<ChatMessage>(branch.Count);

                foreach (var id in branch)
                {
                    if (!mapping.TryGetProperty(id, out var node) ||
                        !node.TryGetProperty("message", out var message) ||
                        message.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var role = message.TryGetProperty("author", out var author) &&
                               author.TryGetProperty("role", out var roleElement)
                        ? roleElement.GetString()
                        : null;

                    if (!string.Equals(role, "user", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(role, "assistant", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (message.TryGetProperty("metadata", out var metadata) &&
                        metadata.ValueKind == JsonValueKind.Object &&
                        metadata.TryGetProperty("is_visually_hidden_from_conversation", out var hidden) &&
                        hidden.ValueKind == JsonValueKind.True)
                    {
                        continue;
                    }

                    var text = new StringBuilder();
                    if (message.TryGetProperty("content", out var content) &&
                        content.TryGetProperty("parts", out var parts) &&
                        parts.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var part in parts.EnumerateArray())
                        {
                            if (part.ValueKind == JsonValueKind.String)
                            {
                                text.Append(part.GetString());
                            }
                        }
                    }

                    var markdown = ConversationContentCleaner.Clean(text.ToString());
                    if (string.IsNullOrWhiteSpace(markdown))
                    {
                        continue;
                    }

                    messages.Add(new ChatMessage
                    {
                        SenderType = string.Equals(role, "user", StringComparison.OrdinalIgnoreCase)
                            ? SenderType.User
                            : SenderType.Assistant,
                        Content = markdown,
                        MessageId = id
                    });
                }

                return messages.Count > 0 ? messages : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// The share page serialises its whole transcript into
        /// <c>script#octane-conversation-transcript</c> as JSON rows. Each row carries the role
        /// and the message text (user rows: <c>frame.text</c>, assistant rows:
        /// <c>source.markdown</c>), so this is the page's own complete transcript instead of the
        /// one viewport of empty turn shells the DOM mounts.
        /// </summary>
        protected override string? EmbeddedTranscriptBody =>
            """
            const el = document.getElementById('octane-conversation-transcript');
            if (!el) return 'null';

            let data;
            try { data = JSON.parse(el.textContent || 'null'); } catch (e) { return 'null'; }
            if (!data || !Array.isArray(data.rows)) return 'null';

            const rows = data.rows.filter((row) => row && row.frame && (row.frame.role === 'user' || row.frame.role === 'assistant'));
            if (!rows.length) return 'null';

            const messages = [];
            let complete = true;

            for (const row of rows) {
              const role = row.frame.role;
              const content = role === 'user'
                ? (row.frame.text || '')
                : ((row.source && row.source.markdown) || '');
              const status = row.source && row.source.status ? row.source.status : 'complete';

              if (!content.trim()) complete = false;
              if (status !== 'complete') complete = false;
              if (row.frame.isStreaming) complete = false;

              messages.push({ key: row.key || row.frame.id || '', role: role, content: content });
            }

            return JSON.stringify({ complete: complete, rows: data.rows.length, messages: messages });
            """;

        protected override string LoadingSelector =>
            "[data-testid=\"conversation-turn-loading\"], .result-streaming, [data-message-author-role][aria-busy=\"true\"]";
    }
}
