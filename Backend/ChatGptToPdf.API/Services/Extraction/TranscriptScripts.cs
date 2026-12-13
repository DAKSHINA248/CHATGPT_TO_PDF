namespace ChatGptToPdf.API.Services.Extraction
{
    /// <summary>
    /// Page scripts used by the transcript collector. They are provider agnostic: they find the
    /// element that really scrolls the conversation, move it in overlapping steps and report the
    /// scroll geometry. Only the provider's own turn selector and collect body differ.
    /// </summary>
    internal static class TranscriptScripts
    {
        /// <summary>
        /// Wraps a provider collect body into a self-contained collector function. The shared
        /// DOM-to-Markdown helpers are injected so the body can only select turns and report
        /// <c>{ key, role, content, timestamp }</c>.
        /// </summary>
        public static string Collector(string collectBody) =>
            "() => {\n" + DomMarkdownScript.Helpers + "\n" + collectBody + "\n}";

        /// <summary>
        /// Resolves the real scroll host: a scrollable ancestor of the transcript is tested by
        /// actually moving it, so a decoy scrollable box is never selected. Stores the host on
        /// window.__cfHost and rewinds it to the first message.
        /// </summary>
        public const string Prepare =
            """
            (selector) => {
              const MIN_OVERFLOW = 120;
              const overflowOf = (el) => {
                try { return getComputedStyle(el).overflowY || ''; } catch (e) { return ''; }
              };
              const scrollable = (el) => {
                if (!el || el === document.body) return false;
                if (!/(auto|scroll|overlay)/.test(overflowOf(el))) return false;
                return el.scrollHeight - el.clientHeight > MIN_OVERFLOW;
              };
              const canMove = (el) => {
                if (!el) return false;
                const before = el.scrollTop;
                const step = Math.min(120, Math.max(24, Math.round((el.clientHeight || 600) * 0.25)));
                el.scrollTop = before + step;
                const moved = Math.abs(el.scrollTop - before) > 1;
                el.scrollTop = before;
                return moved;
              };

              const docEl = document.scrollingElement || document.documentElement;
              const containers = Array.from(document.querySelectorAll(selector));
              const candidates = [];
              const push = (el, kind) => {
                if (!el || candidates.some((c) => c.el === el)) return;
                candidates.push({ el: el, kind: kind });
              };

              // The common case: the transcript lives inside a scrollable pane.
              for (const container of containers) {
                let node = container.parentElement;
                while (node && node !== document.body && node !== document.documentElement) {
                  if (scrollable(node)) { push(node, 'ancestor'); break; }
                  node = node.parentElement;
                }
              }

              // Any other scrollable box that still holds a transcript turn.
              if (containers.length) {
                for (const el of Array.from(document.querySelectorAll('div,main,section,[role="main"]'))) {
                  if (!scrollable(el) || !canMove(el)) continue;
                  if (!containers.some((c) => el.contains(c))) continue;
                  push(el, 'container');
                }
              }

              let chosen = null;
              for (const candidate of candidates) {
                if (canMove(candidate.el)) { chosen = candidate; break; }
              }

              const docScrollable = docEl && (docEl.scrollHeight - docEl.clientHeight > MIN_OVERFLOW);
              if (!chosen && docScrollable && canMove(docEl)) {
                chosen = { el: docEl, kind: 'document' };
              }

              const host = chosen ? chosen.el : docEl;
              window.__cfHost = host;

              // Share pages often use CSS smooth scrolling and pin themselves to the newest
              // message, which makes a scrollTop write read back as the old position. Force
              // instant scrolling so every step is measurable.
              try {
                document.documentElement.style.scrollBehavior = 'auto';
                if (document.body) document.body.style.scrollBehavior = 'auto';
                if (host && host.style) host.style.scrollBehavior = 'auto';
              } catch (e) { }

              if (host) host.scrollTop = 0;
              window.scrollTo(0, 0);

              return JSON.stringify({
                host: chosen ? chosen.kind : (docScrollable ? 'document' : 'none'),
                height: host ? host.scrollHeight : 0,
                viewport: host ? host.clientHeight : (window.innerHeight || 0),
                scrollable: !!chosen,
                containers: containers.length
              });
            }
            """;

        /// <summary>
        /// Moves the transcript by a fraction of its viewport in the given direction and reports
        /// the geometry after the move. Overlapping steps keep virtualised rows mounted long
        /// enough to be read.
        /// </summary>
        public const string Step =
            """
            (args) => {
              let host = window.__cfHost;
              if (!host || !document.contains(host)) host = document.scrollingElement || document.documentElement;
              const viewport = host.clientHeight || window.innerHeight || 0;
              const max = Math.max(0, host.scrollHeight - viewport);
              const step = Math.max(180, Math.round(Math.max(viewport, 320) * args.factor));
              const documentHost = host === document.scrollingElement || host === document.documentElement || host === document.body;
              const before = documentHost ? (window.scrollY || host.scrollTop || 0) : host.scrollTop;
              const target = Math.min(max, Math.max(0, before + (args.direction < 0 ? -step : step)));

              // A page that auto-scrolls itself (share pages pin the newest message) can undo a
              // direct scrollTop write; scrollTo on the document is the reliable primitive.
              if (documentHost) {
                window.scrollTo({ top: target, left: 0, behavior: 'instant' });
              } else {
                host.scrollTo({ top: target, left: 0, behavior: 'instant' });
                host.scrollTop = target;
              }

              const position = Math.max(0, documentHost ? (window.scrollY || host.scrollTop || 0) : host.scrollTop);
              return JSON.stringify({
                position: position,
                max: max,
                viewport: viewport,
                height: host.scrollHeight,
                moved: Math.abs(position - before) > 0,
                atBottom: position >= max - 8,
                atTop: position <= 4
              });
            }
            """;

        /// <summary>Reads the current transcript geometry without moving anything.</summary>
        public const string Measure =
            """
            () => {
              let host = window.__cfHost;
              if (!host || !document.contains(host)) host = document.scrollingElement || document.documentElement;
              const documentHost = host === document.scrollingElement || host === document.documentElement || host === document.body;
              const viewport = host.clientHeight || window.innerHeight || 0;
              const height = host.scrollHeight;
              const max = Math.max(0, height - viewport);
              const position = Math.max(0, documentHost ? (window.scrollY || 0) : host.scrollTop);
              return JSON.stringify({
                position: position,
                max: max,
                viewport: viewport,
                height: height,
                moved: false,
                atBottom: position >= max - 8,
                atTop: position <= 4
              });
            }
            """;

        /// <summary>Counts the turn elements the page holds.</summary>
        public const string CountTurns =
            """
            (selector) => {
              try { return document.querySelectorAll(selector).length; } catch (e) { return 0; }
            }
            """;

        /// <summary>
        /// Scrolls one turn into view. Some share pages render every turn as a placeholder and
        /// only fill the text of the turn that is on screen, so visiting each turn is the only
        /// way to read the whole conversation.
        /// </summary>
        public const string FocusTurn =
            """
            (args) => {
              try {
                const turns = document.querySelectorAll(args.selector);
                const turn = turns[args.index];
                if (!turn) return false;
                turn.scrollIntoView({ block: 'center', inline: 'nearest', behavior: 'instant' });
                return true;
              } catch (e) {
                return false;
              }
            }
            """;

        /// <summary>
        /// Reads the readable text length of one turn. This is the per-turn evidence the walk
        /// uses: a turn that never shows text is an unreadable turn, whatever the total message
        /// count of the whole page says.
        /// </summary>
        public const string TurnContent =
            """
            (args) => {
              try {
                const turns = document.querySelectorAll(args.selector);
                const turn = turns[args.index];
                if (!turn) return -1;
                return (turn.innerText || '').trim().length;
              } catch (e) {
                return -1;
              }
            }
            """;

        /// <summary>Returns the transcript to the first message.</summary>
        public const string Rewind =
            """
            () => {
              const docEl = document.scrollingElement || document.documentElement;
              let host = window.__cfHost;
              if (!host || !document.contains(host)) host = null;
              window.scrollTo({ top: 0, left: 0, behavior: 'instant' });
              if (host) {
                host.scrollTo({ top: 0, left: 0, behavior: 'instant' });
                host.scrollTop = 0;
              }
              const height = host ? host.scrollHeight : (docEl ? docEl.scrollHeight : 0);
              const viewport = host ? host.clientHeight : (window.innerHeight || 0);
              const max = Math.max(0, height - viewport);
              return JSON.stringify({
                position: Math.max(0, window.scrollY || (host ? host.scrollTop : 0)),
                max: max,
                viewport: viewport,
                height: height,
                moved: false,
                atBottom: max <= 8,
                atTop: true
              });
            }
            """;

        /// <summary>Counts visible provider loading indicators.</summary>
        public const string Loading =
            """
            (selector) => {
              if (!selector) return 0;
              try {
                return Array.from(document.querySelectorAll(selector)).filter((el) => {
                  const rect = el.getBoundingClientRect();
                  return rect.width > 0 && rect.height > 0;
                }).length;
              } catch (e) {
                return 0;
              }
            }
            """;
    }
}
