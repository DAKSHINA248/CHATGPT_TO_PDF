using System;
using System.Collections.Generic;
using System.Linq;
using ChatGptToPdf.API.Services.Helpers;
using ChatGptToPdf.API.Services.Implementations;

namespace ChatGptToPdf.API.Services.Extraction
{
    /// <summary>
    /// Reads a shared ChatGPT conversation. The extraction script and selectors are the ones
    /// the corrected ChatGPT export was built and verified against; only the browser lifecycle
    /// and scroll loop are shared with the other providers.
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

        protected override string CollectBody =>
            """
            const selectorList = [
              'li[data-message-role]',
              '[data-message-author-role]',
              'article[data-testid^="conversation-turn"]',
              'ol[data-conversation-transcript] > li'
            ];

            let turns = [];
            for (const selector of selectorList) {
              turns = Array.from(document.querySelectorAll(selector));
              if (turns.length) break;
            }

            const roleOf = (turn) => {
              const attribute = turn.getAttribute('data-message-role') || turn.getAttribute('data-message-author-role');
              if (attribute) return attribute.toLowerCase();

              const inner = turn.querySelector('[data-message-author-role]');
              if (inner) return (inner.getAttribute('data-message-author-role') || '').toLowerCase();

              const attribution = turn.querySelector('[data-message-attribution][aria-label], h4[aria-label]');
              if (attribution) {
                const label = (attribution.getAttribute('aria-label') || '').toLowerCase();
                if (label.indexOf('you said') >= 0 || label.indexOf('you asked') >= 0) return 'user';
                if (label.length) return 'assistant';
              }

              const testId = turn.getAttribute('data-testid') || '';
              return /user/i.test(testId) ? 'user' : 'assistant';
            };

            const contentOf = (turn, role) => {
              const candidates = role === 'user'
                ? ['[data-user-message-bubble]', '[data-message-author-role]', '.whitespace-pre-wrap']
                : ['[data-assistant-markdown-root]', '[data-assistant-markdown]', '[data-message-author-role]', '.markdown'];
              for (const selector of candidates) {
                const found = turn.querySelector(selector);
                if (found) return found;
              }
              return turn;
            };

            const result = [];
            for (let index = 0; index < turns.length; index++) {
              const turn = turns[index];
              const role = roleOf(turn);
              const content = collapse(children(contentOf(turn, role))).trim();
              if (!content) continue;

              const time = turn.querySelector('time[datetime]');
              const id = turn.id || turn.getAttribute('data-message-id') || ('index-' + index);
              result.push({
                key: id + ':' + role,
                role: role,
                timestamp: time ? time.getAttribute('datetime') : null,
                content: content
              });
            }

            return JSON.stringify(result);
            """;
    }
}
