using System;
using System.Collections.Generic;
using ChatGptToPdf.API.Services.Implementations;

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

        protected override string CollectBody =>
            """
            const turns = Array.from(document.querySelectorAll('[data-testid="user-message"],[data-testid="assistant-message"]'));
            const result = [];

            for (let index = 0; index < turns.length; index++) {
              const turn = turns[index];
              const role = turn.getAttribute('data-testid') === 'user-message' ? 'user' : 'assistant';

              const row = turn.closest('[data-plane-row]');
              const key = (row && row.getAttribute('data-plane-row'))
                || turn.id
                || ('turn-' + index);
              if (!key) continue;

              const root = turn.querySelector('.response-content-markdown') || turn;
              const content = collapse(children(root)).trim();
              if (!content) continue;

              result.push({ key: key + ':' + role, role: role, content: content });
            }

            return JSON.stringify(result);
            """;
    }
}
