using System;
using System.Collections.Generic;
using ChatGptToPdf.API.Services.Helpers;
using ChatGptToPdf.API.Services.Implementations;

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

        protected override string LoadingSelector =>
            "[data-testid=\"conversation-turn-loading\"], .result-streaming, [data-message-author-role][aria-busy=\"true\"]";
    }
}
