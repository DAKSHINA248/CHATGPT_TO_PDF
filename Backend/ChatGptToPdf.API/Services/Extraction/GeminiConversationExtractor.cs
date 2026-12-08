using System;
using System.Collections.Generic;
using ChatGptToPdf.API.Services.Implementations;

namespace ChatGptToPdf.API.Services.Extraction
{
    /// <summary>
    /// Reads a shared Google Gemini conversation.
    ///
    /// Gemini share links short-redirect (share.gemini.google/&lt;short&gt; becomes
    /// gemini.google.com/share/&lt;id&gt;), so navigation always reads the final URL. The rendered
    /// answer is a web component tree: each exchange is a &lt;share-turn-viewer&gt; holding the
    /// prompt in &lt;user-query-content&gt; and the answer in one or more &lt;message-content&gt;
    /// elements. The prompt is read from .query-text; the screen-reader copy of it
    /// (h5.cdk-visually-hidden) is skipped so the question is not duplicated.
    /// </summary>
    public sealed class GeminiConversationExtractor : RenderedSharePageExtractor
    {
        public GeminiConversationExtractor(ChatBrowserHost host, ILogger<GeminiConversationExtractor> logger)
            : base(host, logger)
        {
        }

        public override ConversationProvider Provider => ConversationProvider.Gemini;

        protected override IReadOnlyList<string> ContainerSelectors => new[]
        {
            "share-turn-viewer",
            "user-query-content"
        };

        public override bool CanHandle(Uri url) =>
            ConversationProviders.TryDetect(url.ToString(), out var provider, out _) && provider == Provider;

        /// <summary>
        /// The document title of a share page is generic ("Gemini - direct access to Google
        /// AI"); the conversation name is the share header's h1. No h1 means no title rather
        /// than the product name.
        /// </summary>
        protected override string TitleExpression =>
            """
            () => {
              const heading = document.querySelector('.share-title-section h1, share-viewer h1, h1.headline');
              return heading ? (heading.textContent || '') : '';
            }
            """;

        protected override string? CleanTitle(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            return ChatService.CleanChatName(raw);
        }

        protected override string CollectBody =>
            """
            const turns = Array.from(document.querySelectorAll('share-turn-viewer'));
            const result = [];

            for (let index = 0; index < turns.length; index++) {
              const turn = turns[index];
              const id = turn.id || ('turn-' + index);

              const userRoot = turn.querySelector('user-query-content .query-text')
                || turn.querySelector('user-query-content');
              if (userRoot) {
                const content = collapse(children(userRoot)).trim();
                if (content) {
                  result.push({ key: id + ':user', role: 'user', content: content });
                }
              }

              const answerRoots = Array.from(turn.querySelectorAll('message-content'));
              let answer = '';
              if (answerRoots.length) {
                answer = answerRoots
                  .map((root) => collapse(children(root)).trim())
                  .filter((value) => value.length > 0)
                  .join('\n\n');
              } else {
                const fallback = turn.querySelector('model-response, response-container');
                if (fallback) {
                  answer = collapse(children(fallback)).trim();
                }
              }

              if (answer) {
                result.push({ key: id + ':assistant', role: 'assistant', content: answer });
              }
            }

            return JSON.stringify(result);
            """;
    }
}
