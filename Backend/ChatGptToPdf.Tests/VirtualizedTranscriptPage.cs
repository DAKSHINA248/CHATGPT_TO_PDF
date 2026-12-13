namespace ChatGptToPdf.Tests
{
    /// <summary>
    /// Builds a share-page fixture that behaves like a virtualised provider transcript: only
    /// the rows around the current scroll position are mounted, the rest are removed. The
    /// same fixture renders ChatGPT, Gemini and Grok DOM shapes so the real provider collect
    /// scripts run against realistic markup.
    /// </summary>
    internal static class VirtualizedTranscriptPage
    {
        private const string Template =
            """
            <!doctype html>
            <html>
            <head>
            <meta charset="utf-8">
            <style>
              body { margin: 0; font-family: sans-serif; }
              #outer { height: 100vh; overflow-y: auto; position: relative; }
              #spacer { position: relative; }
              #decoy { height: 260px; overflow-y: auto; }
              .row { position: absolute; left: 0; right: 0; padding: 8px; box-sizing: border-box; overflow: hidden; border-bottom: 1px solid #eee; }
            </style>
            </head>
            <body>
            <div id="decoy" style="display:none"><div style="height:1800px">decoy content that must never be read</div></div>
            <div id="outer"><div id="spacer"></div></div>
            <script>
            const cfg = __CONFIG__;
            const ROW = cfg.rowHeight;
            const host = document.getElementById('outer');
            const spacer = document.getElementById('spacer');
            const decoy = document.getElementById('decoy');
            const mounted = new Map();
            let total = cfg.total;
            let streamGrowth = 0;

            if (cfg.decoy) {
              decoy.style.display = 'block';
            }

            function textFor(i, role) {
              if (cfg.repeatedAt.indexOf(i) >= 0) return 'Repeated message text';
              if (cfg.stream && i === total - 1) return streamText(i, role);
              return 'Message ' + (i + 1) + ' ' + role;
            }

            function streamText(i, role) {
              return 'Message ' + (i + 1) + ' ' + role + ' streamed' + ' chunk'.repeat(streamGrowth);
            }

            function chatgptRow(i) {
              const role = i % 2 === 0 ? 'user' : 'assistant';
              const el = document.createElement('article');
              el.setAttribute('data-message-author-role', role);
              if (cfg.ids) {
                el.setAttribute('data-testid', 'conversation-turn-' + (i + 1));
              } else {
                el.setAttribute('data-testid', 'conversation-turn-row-' + (i + 1));
              }

              const inner = document.createElement('div');
              inner.setAttribute('data-message-author-role', role);
              const p = document.createElement('p');
              if (cfg.stream && i === total - 1) {
                p.className = 'stream';
                p.dataset.message = String(i);
              }
              p.textContent = textFor(i, role);
              inner.appendChild(p);
              el.appendChild(inner);
              return el;
            }

            function geminiRow(i) {
              const el = document.createElement('share-turn-viewer');
              if (cfg.ids) el.id = 'turn-' + (i + 1);

              const user = document.createElement('user-query-content');
              const query = document.createElement('div');
              query.className = 'query-text';
              const question = document.createElement('p');
              question.textContent = textFor(i, 'user');
              query.appendChild(question);
              user.appendChild(query);

              const answer = document.createElement('message-content');
              const response = document.createElement('p');
              response.textContent = textFor(i, 'assistant');
              answer.appendChild(response);

              el.appendChild(user);
              el.appendChild(answer);
              return el;
            }

            function grokRow(i) {
              const role = i % 2 === 0 ? 'user' : 'assistant';
              const el = document.createElement('div');
              if (cfg.ids) el.setAttribute('data-plane-row', 'row-' + (i + 1));

              const message = document.createElement('div');
              message.setAttribute('data-testid', role === 'user' ? 'user-message' : 'assistant-message');
              const markdown = document.createElement('div');
              markdown.className = 'response-content-markdown';
              const p = document.createElement('p');
              p.textContent = textFor(i, role);
              markdown.appendChild(p);
              message.appendChild(markdown);
              el.appendChild(message);
              return el;
            }

            function buildRow(i) {
              const el = cfg.kind === 'gemini'
                ? geminiRow(i)
                : (cfg.kind === 'grok' ? grokRow(i) : chatgptRow(i));
              el.dataset.idx = String(i);
              el.className = (el.className ? el.className + ' ' : '') + 'row';
              el.style.top = (i * ROW) + 'px';
              el.style.height = (ROW - 12) + 'px';
              return el;
            }

            function doMount() {
              const viewport = host.clientHeight || 900;
              const top = host.scrollTop;
              const first = Math.max(0, Math.floor(top / ROW) - 2);
              const last = Math.min(total - 1, Math.ceil((top + viewport) / ROW) + 2);

              for (const entry of Array.from(mounted.entries())) {
                if (entry[0] < first || entry[0] > last) {
                  entry[1].remove();
                  mounted.delete(entry[0]);
                }
              }

              for (let i = first; i <= last; i++) {
                if (mounted.has(i)) continue;
                const el = buildRow(i);
                spacer.appendChild(el);
                mounted.set(i, el);
              }

              spacer.style.height = (total * ROW) + 'px';
              if (cfg.endless) total += 6;
            }

            function schedule() {
              if (cfg.delay > 0) {
                setTimeout(doMount, cfg.delay);
              } else {
                doMount();
              }
            }

            host.addEventListener('scroll', schedule, { passive: true });

            if (cfg.stream) {
              setInterval(function () {
                streamGrowth++;
                for (const el of spacer.querySelectorAll('.stream')) {
                  el.textContent = streamText(Number(el.dataset.message), 'assistant');
                }
              }, 90);
            }

            schedule();
            </script>
            </body>
            </html>
            """;

        public static string Build(
            string kind = "chatgpt",
            int total = 25,
            bool ids = true,
            int delayMs = 0,
            int rowHeight = 220,
            bool stream = false,
            bool endless = false,
            bool decoy = false,
            int[]? repeatedAt = null)
        {
            var repeated = repeatedAt is { Length: > 0 }
                ? "[" + string.Join(",", repeatedAt) + "]"
                : "[]";

            var config =
                $"{{ kind: '{kind}', total: {total}, ids: {Json(ids)}, delay: {delayMs}, rowHeight: {rowHeight}, " +
                $"stream: {Json(stream)}, endless: {Json(endless)}, decoy: {Json(decoy)}, repeatedAt: {repeated} }}";

            return Template.Replace("__CONFIG__", config);
        }

        private static string Json(bool value) => value ? "true" : "false";
    }
}
