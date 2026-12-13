namespace ChatGptToPdf.API.Services.Extraction
{
    /// <summary>
    /// The provider specific collect bodies. They select turns, read the role and convert the
    /// message DOM to Markdown with the shared helpers, then report a stable message key when
    /// the provider exposes one. The key never comes from the message's position in the
    /// viewport.
    /// </summary>
    internal static class ProviderTranscriptScripts
    {
        public static string ChatGptBody =>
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

            // A broad selector can also match a turn's own child (for example an inner node
            // that repeats data-message-author-role). Keeping only the outermost matches stops
            // every message from being read twice.
            if (turns.length > 1) {
              turns = turns.filter((turn) => !turns.some((other) => other !== turn && other.contains(turn)));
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
            for (const turn of turns) {
              const role = roleOf(turn);
              const content = collapse(children(contentOf(turn, role))).trim();
              if (!content) continue;

              const identity = stableKeyOf(turn);
              const time = turn.querySelector('time[datetime]');
              result.push({
                key: identity ? identity + ':' + role : '',
                role: role,
                timestamp: time ? time.getAttribute('datetime') : null,
                content: content
              });
            }

            return JSON.stringify(result);
            """;

        public static string GeminiBody =>
            """
            const turns = Array.from(document.querySelectorAll('share-turn-viewer'));
            const result = [];

            for (const turn of turns) {
              const identity = stableKeyOf(turn)
                || stableKeyOf(turn.querySelector('user-query-content') || turn);

              const userRoot = turn.querySelector('user-query-content .query-text')
                || turn.querySelector('user-query-content');
              if (userRoot) {
                let content = collapse(children(userRoot)).trim();

                // Gemini sets aria-hidden="true" on the visible query paragraphs of some turns
                // while it settles. The markdown helper skips aria-hidden nodes (they are UI
                // chrome elsewhere), so the query lines are read directly when that drops them.
                if (!content) {
                  const lines = Array.from(userRoot.querySelectorAll('.query-text-line'));
                  content = lines
                    .map((line) => (line.textContent || '').trim())
                    .filter((value) => value.length > 0)
                    .join('\n');
                }

                if (content) {
                  result.push({ key: identity ? identity + ':user' : '', role: 'user', content: content });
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
                result.push({ key: identity ? identity + ':assistant' : '', role: 'assistant', content: answer });
              }
            }

            return JSON.stringify(result);
            """;

        public static string GrokBody =>
            """
            const turns = Array.from(document.querySelectorAll('[data-testid="user-message"],[data-testid="assistant-message"]'));
            const result = [];

            for (const turn of turns) {
              const role = turn.getAttribute('data-testid') === 'user-message' ? 'user' : 'assistant';
              const row = turn.closest('[data-plane-row]');
              const identity = stableKeyOf(row) || stableKeyOf(turn);

              const root = turn.querySelector('.response-content-markdown') || turn;
              const content = collapse(children(root)).trim();
              if (!content) continue;

              result.push({
                key: identity ? identity + ':' + role : '',
                role: role,
                content: content
              });
            }

            return JSON.stringify(result);
            """;
    }
}
