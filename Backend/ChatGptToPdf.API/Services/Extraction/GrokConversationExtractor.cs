using System;
using System.Collections.Generic;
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
    /// Reads a shared Grok conversation (including the legacy /share/&lt;opaque-id&gt; links).
    ///
    /// The transcript is virtualised: Grok keeps only the rows in view mounted, so the page is
    /// scrolled from the first message to the last and each row is captured while it exists.
    /// Rows are identified by their transcript row id so a re-rendered row is never added twice
    /// and the original conversation order is preserved. Each message exposes
    /// [data-testid="user-message"] or [data-testid="assistant-message"]; the readable content is
    /// its .response-content-markdown subtree, which excludes the role heading, the "Worked for
    /// Ns" disclosure and the copy/action toolbar.
    /// </summary>
    public sealed class GrokConversationExtractor : RenderedSharePageExtractor
    {
        private const string TurnSelector =
            "[data-testid=\"user-message\"],[data-testid=\"assistant-message\"]";

        public GrokConversationExtractor(ChatBrowserHost host, ILogger<GrokConversationExtractor> logger)
            : base(host, logger)
        {
        }

        public override ConversationProvider Provider => ConversationProvider.Grok;

        protected override IReadOnlyList<string> ContainerSelectors => new[] { TurnSelector };

        /// <summary>Small steps: a large jump can unmount rows before they are collected.</summary>
        protected override double ScrollStepFactor => 0.5;

        public override bool CanHandle(Uri url) =>
            ConversationProviders.TryDetect(url.ToString(), out var provider, out _) && provider == Provider;

        protected override string? CleanTitle(string? raw) => ChatService.CleanChatName(raw);

        protected override string CollectBody => ProviderTranscriptScripts.GrokBody;

        protected override string LoadingSelector =>
            "[data-testid=\"loading-indicator\"], [aria-busy=\"true\"]";

        /// <summary>
        /// The share page loads its whole conversation from
        /// <c>/rest/app-chat/share_links/{id}?useChunk=true</c> on grok.com. That response holds
        /// every response of the shared branch, in order, with the user text in
        /// <c>inputChunks</c> and the assistant text in the <c>CHANNEL_ASSISTANT_RESPONSE</c>
        /// chunks. The request uses the page's own browser session and the provider domain only.
        /// </summary>
        protected override async Task<IReadOnlyList<ChatMessage>?> TryReadStructuredTranscriptAsync(
            IPage page,
            string finalUrl,
            CancellationToken cancellationToken)
        {
            var marker = finalUrl.IndexOf("/share/", StringComparison.OrdinalIgnoreCase);
            if (marker < 0)
            {
                return null;
            }

            var shareId = finalUrl[(marker + "/share/".Length)..].Split('?', '#', '/')[0].Trim();
            if (string.IsNullOrWhiteSpace(shareId))
            {
                return null;
            }

            var endpoint = $"https://grok.com/rest/app-chat/share_links/{Uri.EscapeDataString(shareId)}?useChunk=true";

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
                    return null;
                }

                var body = await response.TextAsync();
                if (string.IsNullOrWhiteSpace(body))
                {
                    return null;
                }

                return MapSharedResponses(body);
            }
            catch (PlaywrightException)
            {
                return null;
            }
        }

        /// <summary>
        /// Maps the share payload to messages. Returns null when any response has no readable
        /// text, because an incomplete payload must fall through to the rendered DOM instead of
        /// being exported as the whole conversation.
        /// </summary>
        private static List<ChatMessage>? MapSharedResponses(string body)
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(body);
            }
            catch (JsonException)
            {
                return null;
            }

            using (document)
            {
                if (!document.RootElement.TryGetProperty("responses", out var responses) ||
                    responses.ValueKind != JsonValueKind.Array ||
                    responses.GetArrayLength() == 0)
                {
                    return null;
                }

                var messages = new List<ChatMessage>(responses.GetArrayLength());

                foreach (var item in responses.EnumerateArray())
                {
                    var sender = item.TryGetProperty("sender", out var senderElement) ? senderElement.GetString() : null;
                    var id = item.TryGetProperty("responseId", out var idElement) ? idElement.GetString() : null;
                    var isHuman = string.Equals(sender, "human", StringComparison.OrdinalIgnoreCase);

                    var text = isHuman
                        ? JoinChunks(item, "inputChunks", expectedChannel: null)
                        : JoinChunks(item, "outputChunks", expectedChannel: "CHANNEL_ASSISTANT_RESPONSE");

                    var content = ConversationContentCleaner.Clean(text);
                    if (string.IsNullOrWhiteSpace(content))
                    {
                        return null;
                    }

                    messages.Add(new ChatMessage
                    {
                        SenderType = isHuman ? SenderType.User : SenderType.Assistant,
                        Content = content,
                        MessageId = id
                    });
                }

                return messages;
            }
        }

        private static string JoinChunks(JsonElement item, string property, string? expectedChannel)
        {
            if (!item.TryGetProperty(property, out var chunks) || chunks.ValueKind != JsonValueKind.Array)
            {
                return string.Empty;
            }

            var builder = new System.Text.StringBuilder();
            foreach (var chunk in chunks.EnumerateArray())
            {
                if (!chunk.TryGetProperty("text", out var text) ||
                    text.ValueKind != JsonValueKind.Object ||
                    !text.TryGetProperty("text", out var value) ||
                    value.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                if (expectedChannel != null)
                {
                    var channel = text.TryGetProperty("channel", out var channelElement) ? channelElement.GetString() : null;
                    if (!string.Equals(channel, expectedChannel, StringComparison.Ordinal))
                    {
                        continue;
                    }
                }

                builder.Append(value.GetString());
            }

            return builder.ToString();
        }
    }
}
