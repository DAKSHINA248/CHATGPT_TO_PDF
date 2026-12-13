namespace ChatGptToPdf.API.Services.Extraction
{
    /// <summary>
    /// The DOM-to-Markdown primitives shared by every provider extractor. The code runs inside
    /// Chromium and converts rendered nodes (paragraphs, lists, tables, code, math, links,
    /// images) into the Markdown the PDF renderer understands.
    ///
    /// It reads only text and attributes from the DOM, never the page's innerHTML, so scripts,
    /// framework comments, hydration attributes and component markup cannot reach the document.
    /// The skip list removes the UI chrome that share pages place inside or beside a message
    /// (copy/regenerate controls, model switches, citation footnotes, screen-reader duplicates,
    /// source carousels, "thinking" disclosures).
    /// </summary>
    internal static class DomMarkdownScript
    {
        /// <summary>
        /// JavaScript statements and functions. Inserted at the top of a provider's collect
        /// function, which then only has to select turns and report {key, role, content}.
        /// </summary>
        public const string Helpers =
            """"
            const SKIP = [
              'script', 'style', 'noscript', 'template', 'svg', 'button', 'input', 'select',
              'textarea', 'mat-icon', 'gem-icon', 'gem-icon-button', 'source-footnote',
              'sources-carousel-inline', 'source-inline-chip', 'code-block-toolbar',
              '[aria-hidden="true"]', '[class*="visually-hidden"]', '[class*="sr-only"]',
              '[data-no-copy="true"]', '[data-message-content-controls]',
              '[data-message-attribution]', '[data-testid*="copy"]', '[aria-label*="Copy"]',
              '[aria-label*="copy"]', '[data-testid*="regenerate"]',
              '[data-testid*="feedback"]', '[data-testid="canvas-trigger"]',
              '.thinking-container', '.action-buttons', '.response-footer',
              '.sources-carousel', '[role="toolbar"]'
            ].join(',');

            const clean = (value) => (value || '').replace(/\u00a0/g, ' ').replace(/\r/g, '');

            const skipped = (el) => {
              try { return el.matches(SKIP); } catch (e) { return false; }
            };

            const collapse = (text) => text
              .replace(/[ \t]{2,}/g, ' ')
              .replace(/[ \t]+\n/g, '\n')
              .replace(/\n{3,}/g, '\n\n')
              .replace(/^\s+|\s+$/g, '');

            const texOf = (el) => {
              const annotation = el.querySelector('annotation[encoding="application/x-tex"], annotation');
              if (annotation && annotation.textContent) return annotation.textContent.trim();
              const attribute = el.getAttribute('data-math');
              return attribute ? attribute.trim() : '';
            };

            const languageOf = (pre) => {
              const code = pre.querySelector('code');
              const direct = (code && (code.getAttribute('data-code-language') || code.getAttribute('data-language')))
                || pre.getAttribute('data-code-language') || '';
              if (direct) return direct.toLowerCase();

              const classes = ((code && code.getAttribute('class')) || '') + ' ' + (pre.getAttribute('class') || '');
              const match = /language-([A-Za-z0-9_+#-]+)/.exec(classes);
              if (match) return match[1].toLowerCase();

              const container = pre.parentElement;
              const label = container && (container.querySelector('[data-code-language], [class*="language"]'));
              if (label) {
                const value = (label.getAttribute('data-code-language') || label.textContent || '').trim().toLowerCase();
                if (value && value.length < 24 && /\s/.test(value) === false) return value;
              }
              return '';
            };

            const fence = (language, text) =>
              '\n\n```' + language + '\n' + text.replace(/^\n+/, '').replace(/\s+$/, '') + '\n```\n\n';

            const codeBlock = (pre) => {
              const code = pre.querySelector('code') || pre;
              return fence(languageOf(pre), clean(code.textContent || ''));
            };

            // Gemini renders fenced code as a <code-block> panel (a header carrying the
            // language plus the code element) rather than a <pre>; Grok and ChatGPT use <pre>.
            const codeBlockPanel = (panel) => {
              const header = panel.querySelector('[class*="header"], [class*="language"], [class*="decoration"]');
              let language = '';
              if (header) {
                const value = clean(header.textContent || '').trim().toLowerCase();
                if (/^[a-z0-9_+#.-]{1,24}$/.test(value) && value !== 'copy') language = value;
              }
              if (!language) {
                const classes = panel.getAttribute('class') || '';
                const match = /language-([A-Za-z0-9_+#-]+)/.exec(classes);
                if (match) language = match[1].toLowerCase();
              }
              const code = panel.querySelector('code, pre');
              return fence(language, clean((code || panel).textContent || ''));
            };

            const tableMarkdown = (table) => {
              const rows = Array.from(table.querySelectorAll('tr'));
              if (!rows.length) return '';

              const grid = rows.map((row) => Array.from(row.children)
                .filter((cell) => /^(td|th)$/i.test(cell.tagName))
                .map((cell) => clean(cell.innerText || cell.textContent || '').replace(/\s+/g, ' ').replace(/\|/g, '\\|').trim()))
                .filter((cells) => cells.length > 0);

              if (!grid.length) return '';

              const columns = Math.max(...grid.map((cells) => cells.length));
              const pad = (cells) => {
                const row = cells.slice(0, columns);
                while (row.length < columns) row.push('');
                return row;
              };

              const lines = [];
              lines.push('| ' + pad(grid[0]).join(' | ') + ' |');
              lines.push('| ' + new Array(columns).fill('---').join(' | ') + ' |');
              for (let i = 1; i < grid.length; i++) {
                lines.push('| ' + pad(grid[i]).join(' | ') + ' |');
              }
              return '\n\n' + lines.join('\n') + '\n\n';
            };

            const listMarkdown = (list, ordered) => {
              const items = Array.from(list.children).filter((child) => child.tagName && child.tagName.toLowerCase() === 'li');
              let index = 1;
              const lines = [];

              for (const item of items) {
                const prefix = ordered ? (index++) + '. ' : '* ';
                let inline = '';
                const nested = [];

                for (const child of Array.from(item.childNodes)) {
                  if (child.nodeType === 1 && /^(ul|ol)$/i.test(child.tagName)) {
                    nested.push(listMarkdown(child, child.tagName.toLowerCase() === 'ol'));
                    continue;
                  }
                  inline += toMarkdown(child);
                }

                const text = collapse(clean(inline)).replace(/\n+/g, ' ').trim();
                if (!text && !nested.length) continue;
                if (text) lines.push(prefix + text);
                for (const block of nested) {
                  for (const line of block.split('\n')) {
                    if (line.trim().length) lines.push('  ' + line.replace(/^\n+/, ''));
                  }
                }
              }

              return '\n\n' + lines.join('\n') + '\n\n';
            };

            function toMarkdown(node) {
              if (!node) return '';
              if (node.nodeType === 3) return clean(node.nodeValue);
              if (node.nodeType !== 1) return '';

              const el = node;
              if (skipped(el)) return '';

              const classes = el.getAttribute('class') || '';
              if (classes.indexOf('katex') >= 0) {
                const tex = texOf(el);
                if (!tex) return clean(el.textContent);
                return classes.indexOf('katex-display') >= 0 ? '\n\n$$' + tex + '$$\n\n' : ' $' + tex + '$ ';
              }

              const tag = el.tagName.toLowerCase();

              if (tag === 'math' || el.getAttribute('data-math')) {
                const tex = texOf(el) || clean(el.textContent).trim();
                return tex ? '\n\n$$' + tex + '$$\n\n' : '';
              }

              if (tag === 'br') return '\n';
              if (tag === 'hr') return '\n\n---\n\n';

              // The code-block toolbar sits next to the <pre>: its language chip would
              // otherwise become a stray paragraph repeating the fence language. Only a
              // short single language token is dropped, never real prose.
              if (tag === 'div' || tag === 'span') {
                const next = el.nextElementSibling;
                const label = clean(el.textContent).trim();
                if (next && next.tagName === 'PRE' && /^[A-Za-z0-9_+#.-]{1,24}$/.test(label)) return '';
              }

              if (tag === 'pre') return codeBlock(el);
              if (tag === 'code-block' || (tag === 'div' && /\bcode-block\b/.test(classes) && !el.querySelector('pre'))) {
                return codeBlockPanel(el);
              }
              if (tag === 'table') return tableMarkdown(el);
              if (tag === 'img') {
                const source = el.currentSrc || el.getAttribute('src') || el.getAttribute('data-src') || '';
                const alt = el.getAttribute('alt') || 'Image';
                return /^https?:/i.test(source) ? '\n\n![' + alt + '](' + source + ')\n\n' : '';
              }

              if (/^h[1-6]$/.test(tag)) {
                const level = parseInt(tag.charAt(1), 10);
                // A heading is already emphasised by the document typography; nested emphasis
                // from the source ("#### 1. **Cooling**") would otherwise print its markers.
                const text = collapse(children(el)).replace(/\*\*/g, '').replace(/__/g, '').trim();
                return text ? '\n\n' + '#'.repeat(level) + ' ' + text + '\n\n' : '';
              }

              if (tag === 'code') {
                const text = clean(el.textContent).trim();
                return text ? '`' + text + '`' : '';
              }

              if (tag === 'a') {
                const text = collapse(children(el)).trim().replace(/\s+/g, ' ');
                const href = el.getAttribute('href') || '';
                return href && text ? '[' + text + '](' + href + ')' : text;
              }

              // Inline emphasis markers sit tight against their text: surrounding spaces
              // are already carried by the neighbouring text nodes.
              if (tag === 'strong' || tag === 'b') {
                const text = collapse(children(el)).trim();
                return text ? '**' + text + '**' : '';
              }

              if (tag === 'em' || tag === 'i') {
                const text = collapse(children(el)).trim();
                return text ? '*' + text + '*' : '';
              }

              if (tag === 'del' || tag === 's' || tag === 'strike') {
                const text = collapse(children(el)).trim();
                return text ? '~~' + text + '~~' : '';
              }

              if (tag === 'ul' || tag === 'ol') {
                return listMarkdown(el, tag === 'ol');
              }

              if (tag === 'blockquote') {
                const text = collapse(children(el)).trim();
                return text ? '\n\n> ' + text.split('\n').join('\n> ') + '\n\n' : '';
              }

              if (tag === 'p' || tag === 'div' || tag === 'section' || tag === 'article' ||
                  tag === 'header' || tag === 'footer' || tag === 'figure' || tag === 'figcaption') {
                const text = collapse(children(el)).trim();
                return text ? '\n\n' + text + '\n\n' : '';
              }

              return children(el);
            }

            // Identity of a transcript element. Only evidence the element itself carries is
            // used (ids and provider ordinal attributes), never its position in the viewport:
            // a virtualised page renders different messages at the same index.
            const stableKeyOf = (el) => {
              if (!el) return '';
              try {
                if (el.id) return 'id:' + el.id;
                const attributes = ['data-message-id', 'data-turn-id', 'data-plane-row', 'data-turn-index', 'data-index', 'data-order', 'aria-posinset'];
                for (const name of attributes) {
                  const value = el.getAttribute(name);
                  if (value) return name + ':' + value;
                }
                const testId = el.getAttribute('data-testid') || '';
                const numbered = /^conversation-turn-(\d+)$/.exec(testId) || /^turn-(\d+)$/.exec(testId);
                if (numbered) return 'testid:' + numbered[1];
              } catch (e) {
                return '';
              }
              return '';
            };

            function children(el) {
              let output = '';
              for (const child of Array.from(el.childNodes)) {
                output += toMarkdown(child);
              }
              return output;
            }
            """";
    }
}
