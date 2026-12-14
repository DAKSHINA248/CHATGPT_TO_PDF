using System.Text;
using System.Text.RegularExpressions;
using ChatGptToPdf.API.Models.Enums;

namespace ChatGptToPdf.API.Services.Helpers
{
    /// <summary>
    /// Assembles the printable conversation document: shared stylesheet, first-page header
    /// card, linked conversation outline and the message flow produced by
    /// <see cref="ConversationHtmlRenderer.RenderMessagesArea"/>. The HTML stays
    /// self-contained (no external fonts, scripts or remote resources) so Chromium can print
    /// it deterministically and offline.
    /// </summary>
    public static class ConversationDocumentHtml
    {
        /// <summary>
        /// Markdown block markers at the start of a line. Only leading markers are removed:
        /// the previous pattern also deleted every '#', which turned "C#" into "C" in the
        /// conversation outline.
        /// </summary>
        private static readonly Regex OutlineLeadingMarker = new(
            @"^[ \t]*(?:#{1,6}[ \t]*|>[ \t]*|-{3,}[ \t]*$|\*{3,}[ \t]*$)",
            RegexOptions.Compiled | RegexOptions.Multiline);

        private static readonly Regex OutlineLinkTarget = new(
            @"\[([^\]]*)\]\([^)]*\)",
            RegexOptions.Compiled);

        private static readonly Regex OutlineCodeFence = new(
            @"```[\s\S]*?(?:```|\z)",
            RegexOptions.Compiled);

        public static (string Html, MermaidDiagnostics MermaidDiagnostics) BuildHtml(
            string title,
            string provider,
            IReadOnlyList<ChatMessage> messages,
            MarkdownTheme theme,
            IReadOnlyDictionary<string, byte[]> images,
            Action<string>? logWarning,
            string? sharedUrl = null,
            DateTime? exportedAt = null,
            IReadOnlyDictionary<string, MermaidRenderResult>? mermaidDiagrams = null,
            IReadOnlyDictionary<int, int>? outlinePageNumbers = null)
        {
            var isGemini = provider.Contains("Gemini", StringComparison.OrdinalIgnoreCase);
            var isGrok = provider.Contains("Grok", StringComparison.OrdinalIgnoreCase);
            var exported = exportedAt ?? DateTime.Now;
            var sharedLabel = isGemini
                ? "Shared Gemini conversation"
                : isGrok
                    ? "Shared Grok conversation"
                    : "Shared ChatGPT conversation";
            var accent = theme.AccentPrimary;
            var accentDark = theme.PrimaryDark;
            var textMuted = theme.TextMuted;
            var borderLight = theme.BorderLight;
            var borderSubtle = theme.BorderSubtle;

            var builder = new StringBuilder(64 * 1024);

            builder.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\">");
            builder.Append("<title>").Append(Escape(title)).Append("</title>");
            builder.Append("<style>").Append(Stylesheet(theme)).Append(EditorialCss(theme)).Append("</style>");
            builder.Append("</head><body>");

            // ------------------------------------------------ recurring page frame (every page)
            // position:fixed repeats the frame on every printed page in Chromium.
            builder.Append("<div class=\"cf-pageframe\" aria-hidden=\"true\"></div>");

            // ---------------------------------------------------------- document header (page 1)
            var providerLabel = isGemini ? "Gemini" : isGrok ? "Grok" : "ChatGPT";
            var questionCount = messages.Count(message => message.SenderType == SenderType.User);

            builder.Append("<div class=\"cf-dochead\">");
            builder.Append("<div class=\"cf-dochead-hero\">");

            builder.Append("<div class=\"cf-dochead-top\">");
            builder.Append("<span class=\"cf-dochead-brand\">");
            builder.Append("<span class=\"cf-brand\">")
                .Append(PrintIcons.Svg("sparkles", 11f))
                .Append("</span>");
            builder.Append("<span class=\"cf-dochead-wordmark\">chat2pdf</span>");
            builder.Append("<span class=\"cf-dochead-badge\">transcript</span>");
            builder.Append("</span>");
            builder.Append("<span class=\"cf-dochead-kind\">")
                .Append(Escape($"{providerLabel} \u00b7 pdf"))
                .Append("</span>");
            builder.Append("</div>");

            builder.Append("<div class=\"cf-dochead-eyebrow\">").Append(Escape(sharedLabel)).Append("</div>");
            builder.Append("<div class=\"cf-dochead-title\">").Append(Escape(title)).Append("</div>");

            builder.Append("<div class=\"cf-dochead-chips\">");
            builder.Append("<span class=\"cf-dochead-chip cf-dochead-chip-accent\">")
                .Append(Escape(providerLabel))
                .Append("</span>");
            builder.Append("<span class=\"cf-dochead-chip\">")
                .Append(Escape($"{messages.Count} messages"))
                .Append("</span>");
            if (questionCount > 0)
            {
                builder.Append("<span class=\"cf-dochead-chip\">")
                    .Append(Escape($"{questionCount} questions"))
                    .Append("</span>");
            }

            builder.Append("</div>");
            builder.Append("</div>"); // hero

            // Shared link + export stamp: the two facts a reader needs to trace the PDF back
            // to the conversation it came from.
            builder.Append("<div class=\"cf-dochead-metarow\">");
            if (!string.IsNullOrWhiteSpace(sharedUrl))
            {
                builder.Append("<span class=\"cf-dochead-meta-item\">");
                builder.Append("<span class=\"cf-dochead-meta-label\">Source</span>");
                builder.Append("<a class=\"cf-dochead-link\" href=\"").Append(Escape(sharedUrl)).Append("\">")
                    .Append(Escape(sharedUrl)).Append("</a>");
                builder.Append("</span>");
            }

            builder.Append("<span class=\"cf-dochead-meta-item\">");
            builder.Append("<span class=\"cf-dochead-meta-label\">Exported</span>");
            builder.Append("<span class=\"cf-dochead-meta-value\">")
                .Append(Escape(exported.ToString("MMM dd, yyyy \u2022 HH:mm")))
                .Append("</span>");
            builder.Append("</span>");
            builder.Append("</div>");

            builder.Append("<div class=\"cf-dochead-strip\"></div>");
            builder.Append("</div>");

            // ---------------------------------------------------------- conversation outline
            builder.Append(BuildOutlineHtml(
                messages, accent, accentDark, textMuted, borderLight, borderSubtle, outlinePageNumbers));

            // ---------------------------------------------------------- messages
            builder.Append(ConversationHtmlRenderer.RenderMessagesArea(
                provider, messages, theme, images, logWarning, mermaidDiagrams));

            builder.Append("</body></html>");

            // Mermaid accounting is read back from the produced document: one figure per
            // embedded diagram, one note per source fallback. Detected must equal their sum.
            var html = builder.ToString();
            var embedded = CountOccurrences(html, "<figure class=\"c-mermaid");
            var fallbacks = CountOccurrences(html, "<div class=\"c-mermaid-note\">");
            var mermaid = new MermaidDiagnostics(
                Detected: embedded + fallbacks,
                EmbeddedVisually: embedded,
                SourceFallback: fallbacks,
                Failed: fallbacks,
                Omitted: 0);

            return (html, mermaid);
        }

        private static int CountOccurrences(string text, string needle)
        {
            var count = 0;
            var index = 0;
            while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += needle.Length;
            }

            return count;
        }

        private static string BuildOutlineHtml(
            IReadOnlyList<ChatMessage> messages,
            string accent,
            string accentDark,
            string textMuted,
            string borderLight,
            string borderSubtle,
            IReadOnlyDictionary<int, int>? outlinePageNumbers)
        {
            var entries = new List<(int Number, int Anchor, string Title)>();
            var questionNumber = 0;

            for (var index = 0; index < messages.Count; index++)
            {
                if (messages[index].SenderType != SenderType.User) continue;

                questionNumber++;
                entries.Add((questionNumber, index, BuildOutlineTitle(messages[index].Content)));
            }

            if (entries.Count == 0) return string.Empty;

            var builder = new StringBuilder();
            builder.Append("<div class=\"cf-outline\">");
            builder.Append("<div class=\"cf-outline-head\">");
            builder.Append("<span class=\"cf-brand cf-brand-small\" style=\"background:").Append(accent).Append("\">")
                .Append(PrintIcons.Svg("sparkles", 10f))
                .Append("</span>");
            builder.Append("<span class=\"cf-outline-titles\">");
            builder.Append("<span class=\"cf-outline-kicker\">in this document</span>");
            builder.Append("<span class=\"cf-outline-title\">Conversation outline</span>");
            builder.Append("<span class=\"cf-outline-sub\">Click any question to jump straight to it</span>");
            builder.Append("</span>");
            builder.Append("<span class=\"cf-outline-count\">")
                .Append(entries.Count).Append(' ')
                .Append(entries.Count == 1 ? "question" : "questions")
                .Append("</span>");
            builder.Append("</div>");

            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                builder.Append("<a class=\"cf-outline-entry\" href=\"#question-").Append(entry.Anchor).Append("\">");
                builder.Append("<span class=\"cf-outline-num\">").Append(entry.Number).Append("</span>");
                builder.Append("<span class=\"cf-outline-label\">").Append(Escape(entry.Title)).Append("</span>");
                // The page slot is always emitted with a fixed width, even when the page is not
                // known yet: the first print pass reserves exactly the space the numbered pass
                // fills in, so adding the numbers cannot move any content to another page.
                builder.Append("<span class=\"cf-outline-page\">");
                if (outlinePageNumbers != null
                    && outlinePageNumbers.TryGetValue(entry.Anchor, out var pageNumber)
                    && pageNumber > 0)
                {
                    builder.Append(pageNumber);
                }

                builder.Append("</span>");
                builder.Append("</a>");
            }

            builder.Append("</div>");
            return builder.ToString();

            static string BuildOutlineTitle(string content)
            {
                var title = OutlineCodeFence.Replace(content ?? string.Empty, " ");
                title = OutlineLinkTarget.Replace(title, "$1");
                title = OutlineLeadingMarker.Replace(title, string.Empty);
                title = title.Replace("`", string.Empty).Replace("**", string.Empty);
                title = Regex.Replace(title, @"\s+", " ").Trim();

                if (string.IsNullOrWhiteSpace(title))
                {
                    return string.Empty;
                }

                return title.Length > 90 ? $"{title[..87].TrimEnd()}..." : title;
            }
        }

        /// <summary>
        /// The shared print stylesheet. Typography sizes match the printed design point-for-point
        /// (CSS pt), so the visual hierarchy is preserved from the original format.
        /// </summary>
        private static string Stylesheet(MarkdownTheme theme)
        {
            var accent = theme.AccentPrimary;
            var accentDark = theme.PrimaryDark;
            var textMuted = theme.TextMuted;
            var borderLight = theme.BorderLight;
            var borderSubtle = theme.BorderSubtle;

            return ($@"
* {{
  -webkit-print-color-adjust: exact;
  print-color-adjust: exact;
  box-sizing: border-box;
}}

html, body {{
  margin: 0;
  /* Chromium owns the page margins; the body only adds the inner breathing room that
     keeps text off the recurring page frame. No bottom padding: together with the last
     message's cleared margin it produced a trailing blank page. */
  padding: 3pt 6pt 0;
  /* typographic fragmentation control: no single stray line at page top/bottom */
  orphans: 2;
  widows: 2;
  font-family: 'Inter', 'Segoe UI', 'SF Pro Display', Roboto, 'Helvetica Neue', Arial, Calibri, sans-serif;
  font-size: 10pt;
  line-height: 1.45;
  color: {theme.TextSecondary};
  -webkit-font-smoothing: antialiased;
}}

img {{ max-width: 100%; }}

/* ---------- document header ---------- */
.cf-dochead {{ padding: 0; border-bottom: 2.5pt solid {theme.AccentPrimary}; padding-bottom: 10pt; }}
.cf-dochead-row {{ display: flex; align-items: flex-start; gap: 10pt; }}
.cf-dochead-left {{ flex: 1 1 auto; display: flex; align-items: center; gap: 10pt; min-width: 0; }}
.cf-dochead-titles {{ display: flex; flex-direction: column; min-width: 0; }}
.cf-dochead-title {{
  font-size: 15pt; font-weight: 800; color: {theme.TextPrimary};
  overflow-wrap: anywhere; line-height: 1.25; letter-spacing: -0.2pt;
}}
.cf-dochead-sub {{ font-size: 8.5pt; color: {textMuted}; }}
.cf-dochead-meta {{
  flex: 0 0 auto; background: {borderSubtle}; border: 1pt solid {borderLight};
  border-radius: 6pt; padding: 4pt 8pt; font-size: 8pt; color: {textMuted};
  display: inline-block;
}}
.cf-dochead-meta b, .cf-dochead-meta .strong {{ color: {theme.TextSecondary}; font-weight: 700; }}
.cf-dochead-metarow {{
  display: flex; flex-wrap: wrap; gap: 6pt 14pt; margin-top: 8pt;
}}
.cf-dochead-meta-item {{ display: flex; align-items: baseline; gap: 5pt; min-width: 0; }}
.cf-dochead-meta-label {{
  font-size: 7pt; font-weight: 700; letter-spacing: 0.4pt; text-transform: uppercase;
  color: {textMuted};
}}
.cf-dochead-meta-value {{ font-size: 8pt; color: {theme.TextSecondary}; }}
.cf-dochead-link {{
  font-size: 8pt; color: {theme.PrimaryDark}; text-decoration: underline;
  overflow-wrap: anywhere; word-break: break-all;
}}
.cf-dochead-rule {{ margin-top: 9pt; border: 0; border-top: 1pt solid {borderLight}; margin-bottom: 10pt; }}

.cf-brand {{
  flex: 0 0 26pt; width: 26pt; height: 26pt; background: {theme.AccentPrimary};
  border-radius: 13pt; color: #fff;
  display: flex; align-items: center; justify-content: center;
}}
.cf-brand-small {{
  flex: 0 0 22pt; width: 22pt; height: 22pt; border-radius: 11pt;
}}

/* ---------- outline ---------- */
.cf-outline {{
  background: linear-gradient(180deg, {theme.PrimaryLight} 0%, #ffffff 40%);
  border: 1pt solid {theme.TableHeaderRule}; border-radius: 12pt;
  padding: 13pt; margin-bottom: 16pt;
  /* A long table of contents may split; its rows may not. Avoiding the whole card
     would push it to the next page and leave page 1 half empty. */
  break-inside: auto;
}}
.cf-outline-head {{ display: flex; align-items: center; gap: 9pt; padding-bottom: 10pt; }}
.cf-outline-titles {{ flex: 1 1 auto; display: flex; flex-direction: column; }}
.cf-outline-title {{ font-size: 11.5pt; font-weight: 800; color: {theme.TextPrimary}; letter-spacing: -0.1pt; }}
.cf-outline-sub {{ font-size: 7.5pt; color: {textMuted}; }}
.cf-outline-count {{
  flex: 0 0 auto; background: #fff; border: 1pt solid {borderLight}; border-radius: 9pt;
  padding: 3pt 8pt; font-size: 8pt; color: {textMuted};
}}
.cf-outline-entry {{
  display: flex; align-items: center; gap: 9pt;
  background: #fff; border: 1pt solid {theme.BorderSubtle}; border-radius: 9pt;
  padding: 8pt 11pt; margin-bottom: 5pt;
  text-decoration: none; color: {theme.TextPrimary}; font-size: 9.3pt;
  break-inside: avoid;
}}
.cf-outline-entry:hover {{ border-color: {theme.AccentPrimary}; }}
.cf-outline-entry:last-child {{ margin-bottom: 0; }}
.cf-outline-num {{
  flex: 0 0 18pt; width: 18pt; height: 18pt; border-radius: 9pt;
  background: {theme.PrimaryLight}; color: {accentDark};
  font-size: 8pt; font-weight: 700;
  display: flex; align-items: center; justify-content: center;
}}
.cf-outline-label {{ flex: 1 1 auto; line-height: 1.3; }}
/* Fixed-width page slot: the width is reserved on every row, numbered or not, so the
   numbering pass cannot change the row geometry and therefore cannot repaginate. */
.cf-outline-page {{
  flex: 0 0 30pt; width: 30pt; text-align: right;
  font-size: 8pt; font-weight: 700; color: {textMuted};
  font-variant-numeric: tabular-nums;
}}

/* ---------- recurring page frame: every printed page gets a defined border ----------
   position:fixed repeats on each printed page in Chromium; inset 0 ties the frame
   to the page content area, and body padding keeps text inside the frame. The soft
   corner radius keeps the frame looking like a document card, not a form. Color is
   literal: the stylesheet is rendered by Stylesheet(theme), which owns its own palette. */
.cf-pageframe {{
  position: fixed; top: 0; right: 0; bottom: 0; left: 0;
  border: 1.1pt solid #C0C3C9;
  border-radius: 10pt;
  pointer-events: none;
  /* never let the frame sit over the printable content edges */
  margin: 0;
}}

/* ---------- messages ---------- */
.cf-msg {{
  border: 0; border-radius: 12pt;
  padding: 11pt 14pt; margin-bottom: 12pt;
  /* Long messages must continue across pages: avoiding the break inside a whole
     message is what trapped content and produced blank pages. */
  break-inside: auto;
  overflow: visible;
  max-height: none;
}}
.cf-msg:last-child {{ margin-bottom: 0; }}
/* short message keeps its bubble together */
.cf-msg.cf-msg-short {{ break-inside: avoid; }}
.cf-user {{
  background: linear-gradient(180deg, {theme.PrimaryLight} 0%, {theme.BorderSubtle} 100%);
}}
.cf-assistant {{ background: #fff; }}
.cf-msg-head {{
  display: flex; align-items: center; gap: 8pt; padding-bottom: 6pt;
  /* the speaker header never strands alone at the bottom of a page */
  break-after: avoid;
}}
.cf-avatar {{
  flex: 0 0 22pt; width: 22pt; height: 22pt; border-radius: 11pt;
  display: flex; align-items: center; justify-content: center; font-size: 10pt;
  box-shadow: 0 1pt 2pt rgba(0,0,0,0.15);
}}
.cf-avatar-user {{ background: {theme.TextPrimary}; color: #fff; }}
.cf-avatar-assistant {{ background: {theme.AccentPrimary}; color: #fff; }}
.cf-avatar svg {{ display: block; }}

/* icon component spans carry inline SVG glyphs from the central icon registry */
.c-icon {{ display: inline-flex; align-items: center; }}
.cf-author {{ font-size: 10pt; font-weight: 700; color: {theme.TextPrimary}; letter-spacing: 0.1pt; }}
.cf-model-badge {{
  background: {theme.PrimaryLight}; border: 1pt solid {theme.PrimaryLight};
  border-radius: 4pt; padding: 1pt 5pt; font-size: 7.5pt; font-weight: 700;
  color: {accent};
}}
.cf-timestamp {{ flex: 1 0 auto; text-align: right; font-size: 8pt; color: {textMuted}; }}
.cf-msg-body {{ padding-top: 2pt; }}
.cf-msg-body > .cf-p:first-child {{ margin-top: 0; }}
.cf-msg-body > .c-h1:first-child, .cf-msg-body > .c-h2:first-child, .cf-msg-body > .c-h3:first-child {{ padding-top: 0; }}

/* ---------- text ---------- */
.cf-p {{
  margin: 0 0 4.5pt 0; text-align: justify; text-justify: inter-word; hyphens: auto;
}}
.cf-p:last-child {{ margin-bottom: 0; }}
.cf-center {{ text-align: center; }}
.cf-muted {{ color: {textMuted}; }}
.cf-strike {{ text-decoration: line-through; color: {textMuted}; }}
.cf-mdlink, .cf-link a {{
  color: {theme.PrimaryDark}; text-decoration: underline; overflow-wrap: anywhere;
}}
.cf-mdlink {{ overflow-wrap: anywhere; }}
.cf-textwrap {{ }}
.cf-code-inline {{
  font-family: 'Cascadia Code', 'Fira Code', Consolas, 'Courier New', monospace;
  font-size: 9.5pt; background: {theme.InlineCodeBg}; color: {theme.InlineCodeText};
  padding: 0 2pt; border-radius: 3pt;
  /* no overflow-wrap:anywhere: it would degrade the min-content width of table
     cells and let narrow columns split identifiers like Transport.WebRtc mid-word. */
}}

/* ---------- headings: branded hierarchy across three levels ---------- */
.c-h1 {{
  padding-top: 10pt; padding-bottom: 2pt; font-size: 15pt; font-weight: 800;
  line-height: 1.25; color: {theme.TextPrimary}; letter-spacing: -0.2pt;
  break-after: avoid;
}}
.c-h1-bar {{
  width: 54pt; height: 3.5pt; margin-top: 4pt;
  background: linear-gradient(90deg, {theme.AccentPrimary}, {theme.PrimaryDark});
  border-radius: 2pt;
}}
.c-h2 {{
  padding-top: 8pt; padding-bottom: 4pt;
  border-left: 3pt solid {theme.AccentPrimary}; padding-left: 11pt;
  font-size: 13.5pt; font-weight: 700; line-height: 1.3;
  color: {theme.PrimaryDark};
  break-after: avoid;
}}
.c-h3 {{
  padding-top: 6pt; padding-bottom: 2pt; font-size: 11pt; font-weight: 700;
  color: {theme.TextPrimary};
  break-after: avoid;
}}

/* ---------- blockquote: soft tinted callout ---------- */
.c-quote {{
  margin: 6pt 0; background: {theme.QuoteBg}; border-radius: 8pt;
  border-left: 3.5pt solid {theme.AccentPrimary};
  padding: 10pt 14pt; font-size: 10pt; font-style: italic;
  color: {theme.TextSecondary}; line-height: 1.5;
}}

/* ---------- lists ---------- */
.c-listitem {{ display: flex; align-items: flex-start; gap: 5pt; padding-bottom: 3pt; }}
.c-listmark {{ flex: 0 0 20pt; text-align: right; font-weight: 700; padding-top: 1pt; line-height: 1.5; }}
.c-listtext {{ flex: 1 1 auto; }}

/* ---------- code: dark canvas with soft contrast ---------- */
.c-code {{
  margin: 7pt 0; background: {theme.CodeDarkBg};
  border: 1pt solid {theme.CodeBorder}; border-radius: 10pt;
}}
/* Short code blocks stay intact; long blocks split cleanly at line boundaries so a
   tall listing never pushes itself onto a fresh page and leaves trapped whitespace. */
.c-code.c-code-sm {{ break-inside: avoid; }}
.c-code.c-code-long {{ break-inside: auto; }}
.c-code-line {{ break-inside: avoid; }}
.c-code-head {{
  background: {theme.CodeHeaderBg}; border-radius: 7pt 7pt 0 0;
  padding: 5pt 12pt; display: flex; align-items: center; gap: 7pt;
  break-after: avoid;
}}
.c-code-dot {{ flex: 0 0 6pt; width: 6pt; height: 6pt; border-radius: 3pt; background: {theme.AccentPrimary}; }}
.c-code-lang {{ flex: 1 1 auto; font-size: 8pt; font-weight: 700; color: {theme.CodeTextColor}; }}
.c-code-lines {{ flex: 0 0 auto; font-size: 7.5pt; color: {theme.CodeLineNumber}; }}
.c-code-body {{ padding: 6pt 12pt 8pt 12pt; }}
.c-code-line {{ display: flex; }}
.c-code-lineno {{
  flex: 0 0 22pt; text-align: right; font-size: 7.5pt;
  font-family: 'Cascadia Code', 'Fira Code', Consolas, 'Courier New', monospace;
  color: {theme.CodeLineNumber};
}}
.c-code-text {{
  flex: 1 1 auto; padding-left: 9pt;
  font-family: 'Cascadia Code', 'Fira Code', Consolas, 'Courier New', monospace;
  font-size: 8.6pt; line-height: 1.4; color: {theme.CodeTextColor};
  white-space: pre-wrap; overflow-wrap: anywhere;
}}

/* syntax tokens */
{CodeHighlighter.Classes.Keyword} {{ color: {theme.CodeKeyword}; font-weight: 700; }}
{CodeHighlighter.Classes.String_} {{ color: {theme.CodeString}; }}
{CodeHighlighter.Classes.Number} {{ color: {theme.CodeNumber}; }}
{CodeHighlighter.Classes.Comment} {{ color: {theme.CodeComment}; font-style: italic; }}

/* ---------- tables: a real ruled grid so data reads clearly on paper ---------- */
.c-table {{
  margin: 9pt 0; border-collapse: collapse; width: 100%;
  border: 1pt solid {theme.TableRule};
  break-inside: auto;
}}
/* Long tables split at row boundaries; the header row repeats on every fragment. */
.c-table thead {{ display: table-header-group; }}
.c-table tr {{ break-inside: avoid; }}
.c-table th {{
  background: {theme.TableHeaderBg};
  border: 0.6pt solid {theme.TableRule};
  padding: 7.5pt 9pt; font-size: 8.8pt; font-weight: 700; text-align: left;
  letter-spacing: 0.2pt; color: {theme.TableHeaderText}; vertical-align: top;
}}
.c-table td {{
  border: 0.6pt solid {theme.TableRule};
  padding: 6pt 9pt; font-size: 9pt; line-height: 1.45;
  vertical-align: top;
  /* overflow-wrap: normal: with break-word Chromium sizes the column as if every
     word were breakable, so labels like Transport.WebRtc split mid-word. */
  overflow-wrap: normal; word-break: normal; hyphens: auto;
}}
/* the label column gets breathing room so multi-word labels never split mid-word */
.c-table td:first-child {{ min-width: 78pt; }}
.c-table tr.c-stripe td {{ background: {theme.TableStripe}; }}
.c-table td.c-first {{ font-weight: 700; color: {theme.TextPrimary}; }}

/* ---------- layout components ---------- */
.c-flow {{ }}
.c-stack {{ display: flex; flex-direction: column; }}
.c-stack[data-center='1'] {{ align-items: center; }}
.c-box {{ }}
.c-center {{ margin-left: auto; margin-right: auto; text-align: center; }}
.c-center > .cf-p {{ text-align: center; }}
.c-compact {{ width: fit-content; margin-left: auto; margin-right: auto; }}
.c-keep {{ break-inside: avoid; }}
/* Oversized bordered cards render as plain flow: they start in the remaining page
   space and fragment naturally; their own border closes at the last fragment. */
.c-monolith {{ break-inside: auto; }}
.c-keephead {{ break-after: avoid; }}
/* Grids fragment row-by-row: the container itself may split, each item may not. */
.c-grid {{ display: grid; }}
.c-grid.c-keep {{ break-inside: avoid; }}
.c-grid-item {{ break-inside: avoid; }}
.c-grid-item c-box, .c-grid-item .c-box {{ height: 100%; }}
.c-grid-item[data-center='1'] {{ align-items: center; display: flex; flex-direction: column; }}
.c-grid-item[data-center='1'] > .c-flow {{ width: 100%; }}
.c-grid-item > .c-box {{ height: 100%; }}
.c-row {{ display: flex; align-items: flex-start; }}
.c-row[data-stretch='1'] {{ align-items: stretch; }}
.c-row-item {{ }}
.hr.c-divider {{ }}

.c-divider {{
  border: 0; border-top: 0.75pt solid {theme.BorderLight};
  margin: 7pt 0; break-inside: avoid;
}}
.c-hr {{ border: 0; border-top: 1pt solid {borderLight}; margin: 8pt 0; }}

/* ---------- buttons / radio / answer ---------- */
.c-buttonwrap {{ text-align: center; padding: 4pt 0; break-inside: avoid; }}
.c-button {{
  display: inline-block; background: {theme.BorderSubtle}; border: 1pt solid {borderLight};
  border-radius: 13pt; padding: 5pt 12pt; font-size: 9.5pt; font-weight: 700;
  color: {theme.TextSecondary};
}}
.c-radiogroup {{ padding: 4pt 0; }}
.c-radio {{ display: flex; gap: 6pt; align-items: flex-start; padding-bottom: 4pt; }}
.c-radio-mark {{ color: {textMuted}; font-size: 11pt; }}
.c-radio-label {{ flex: 1 1 auto; font-size: 10pt; line-height: 1.4; }}
.c-radio-value {{ font-weight: 700; color: {theme.TextPrimary}; }}
.c-checkbox {{ display: flex; gap: 6pt; align-items: flex-start; padding-bottom: 4pt; break-inside: avoid; }}
.c-checkbox-box {{ color: {textMuted}; font-size: 11pt; line-height: 1.3; }}
.c-checkbox-label {{ flex: 1 1 auto; font-size: 10pt; line-height: 1.4; color: {theme.TextPrimary}; }}
.c-strike {{ text-decoration: line-through; color: {textMuted}; }}
.c-checkbox-row {{ display: flex; gap: 6pt; align-items: flex-start; padding-bottom: 4pt; break-inside: avoid; }}
.c-checkbox-row-box {{ color: {textMuted}; font-size: 11pt; line-height: 1.3; }}
.c-checkbox-row-label {{ flex: 1 1 auto; font-size: 10pt; line-height: 1.4; color: {theme.TextPrimary}; }}
.c-answer {{
  margin: 4pt auto; background: {theme.QuoteBg}; border: 1pt solid #BBF7D0;
  border-radius: 10pt; padding: 5pt 10pt; font-size: 9.5pt; font-weight: 700;
  color: #15803D; width: fit-content;
}}

/* ---------- quiz / study-guide component ----------
   Detection decides what the source establishes: this block only styles the question,
   its options and the answer status derived from the evidence hierarchy. It never
   shows which option the user picked. */
.cf-quiz {{ margin: 3pt 0 2pt; }}
.cf-quiz-q {{ display: flex; align-items: flex-start; gap: 7pt; break-after: avoid; }}
.cf-quiz-qnum {{
  flex: 0 0 auto; display: inline-flex; align-items: center; justify-content: center;
  min-width: 16pt; height: 16pt; padding: 0 4pt; margin-top: 1.5pt;
  background: {theme.PrimaryLight}; color: {accentDark};
  border: 1pt solid {theme.TableHeaderRule}; border-radius: 8pt;
  font-size: 8.5pt; font-weight: 800;
}}
.cf-quiz-qtext {{
  flex: 1 1 auto; font-size: 10.5pt; font-weight: 700; line-height: 1.45;
  color: {theme.TextPrimary};
}}
.cf-quiz-opts {{ margin: 7pt 0 0 0; }}
.cf-quiz-opt {{
  display: flex; align-items: flex-start; gap: 7pt;
  padding: 3pt 0; break-inside: avoid;
}}
.cf-quiz-key {{
  flex: 0 0 auto; min-width: 15pt; width: auto; height: 15pt; margin-top: 1pt;
  padding: 0 3pt;
  display: inline-flex; align-items: center; justify-content: center;
  border: 1pt solid {theme.BorderLight}; border-radius: 4pt;
  background: {theme.BorderSubtle};
  font-size: 8pt; font-weight: 800; color: {theme.TextSecondary};
}}
.cf-quiz-opttext {{ flex: 1 1 auto; font-size: 9.8pt; line-height: 1.45; color: {theme.TextSecondary}; }}
.cf-quiz-opt.is-correct .cf-quiz-key {{
  background: #ECFDF5; border-color: #86CEA9; color: #065F46;
}}
.cf-quiz-opt.is-correct .cf-quiz-opttext {{
  color: {theme.TextPrimary}; font-weight: 600;
}}
/* the answer status: exactly one panel per question, sized by the evidence level */
.cf-quiz-panel {{
  margin-top: 8pt; border-radius: 8pt; padding: 7pt 11pt 8pt 11pt;
  break-inside: avoid;
}}
.cf-quiz-panel-correct {{ background: #F0FDF4; border: 1pt solid #A7F3D0; }}
.cf-quiz-panel-neutral {{ background: {theme.BorderSubtle}; border: 1pt solid {theme.BorderLight}; }}
.cf-quiz-panel-unclear {{ background: #FFFBEB; border: 1pt solid #FCD34D; }}
.cf-quiz-panel-head {{
  display: flex; align-items: center; gap: 5pt;
  font-size: 7.8pt; font-weight: 800; letter-spacing: 0.5pt; text-transform: uppercase;
}}
.cf-quiz-panel-correct .cf-quiz-panel-head {{ color: #15803D; }}
.cf-quiz-panel-neutral .cf-quiz-panel-head {{ color: {textMuted}; }}
.cf-quiz-panel-unclear .cf-quiz-panel-head {{ color: #92400E; }}
.cf-quiz-panel-head .c-icon {{ display: inline-flex; }}
.cf-quiz-panel-val {{
  margin-top: 4pt; display: flex; align-items: flex-start; gap: 7pt;
  font-size: 10pt; font-weight: 700; color: {theme.TextPrimary}; line-height: 1.45;
}}
.cf-quiz-panel-val .cf-quiz-key {{ margin-top: 0.5pt; background: #ECFDF5; border-color: #86CEA9; color: #065F46; }}
.cf-quiz-panel-note {{
  margin-top: 2pt; font-size: 8.3pt; line-height: 1.4; color: {textMuted};
}}
.cf-quiz-panel-unclear .cf-quiz-panel-note {{ color: #92400E; }}
.cf-quiz-inline {{
  margin-top: 8pt; padding: 6pt 11pt; border-radius: 8pt;
}}

/* ---------- titles, badges, chips ---------- */
.c-title {{ font-weight: 700; line-height: 1.15; padding-bottom: 2pt; overflow-wrap: anywhere; }}
.c-badge {{ font-size: 8.5pt; font-weight: 700; padding: 1pt 4pt; border-radius: 4pt; display: inline-block; }}

/* ---------- mermaid diagrams ----------
   The rendered SVG is inline, so it stays vector-sharp in print. The figure is sized in
   points by the renderer and never exceeds the printable width; a diagram that had to
   shrink or is taller than a comfortable share of the page gets its own page. */
.c-mermaid {{
  margin: 9pt auto 10pt auto;
  padding: 0;
  max-width: 100%;
  break-inside: avoid;
  page-break-inside: avoid;
}}
.c-mermaid-page {{ break-before: page; page-break-before: always; }}
/* A very wide diagram gets its own landscape page: correct relationships, no cropping,
   and labels stay readable instead of shrinking to a thumbnail. Chromium honours the
   named page rule per element. */
@page mermaid-wide {{ size: A4 landscape; margin: 14mm 18mm 16mm 18mm; }}
.c-mermaid-wide {{ page: mermaid-wide; break-before: page; page-break-before: always; }}
.c-mermaid svg {{ display: block; width: 100%; height: auto; max-width: 100%; margin: 0 auto; }}
.c-mermaid-note {{
  margin: 6pt 0 4pt 0; padding: 6pt 9pt;
  background: #FFFBEB; border-left: 3pt solid #FCD34D; border-radius: 3pt 8pt 8pt 3pt;
  font-size: 8.6pt; line-height: 1.45; color: #6B4A0B;
  break-inside: avoid;
}}

/* ---------- images ---------- */
.c-img {{ margin: 5pt 0; text-align: center; break-inside: avoid; }}
.c-img img {{
  border: 1pt solid {theme.BorderLight}; border-radius: 6pt;
  max-width: 100%; height: auto;
}}
.c-img figcaption {{ font-size: 8.5pt; color: {textMuted}; padding-top: 4pt; }}
.c-img-fallback {{ margin: 5pt auto; text-align: center; }}
.c-img-fallback-box {{
  background: {theme.BorderSubtle}; border: 1pt solid {borderLight};
  border-radius: 6pt; padding: 12pt;
}}
.c-img-fallback-title {{ font-size: 9pt; font-weight: 700; color: {textMuted}; }}
.c-img-fallback-note {{ font-size: 8.5pt; color: {textMuted}; padding-top: 2pt; }}
.c-img-fallback-url {{ font-size: 7.5pt; color: {textMuted}; padding-top: 3pt; overflow-wrap: anywhere; }}

/* keep long URLs and conversations from overflowing the page */
a, .c-code-text {{ overflow-wrap: anywhere; word-break: normal; }}
/* Inline code inside tables must keep its real min-content width: with anywhere
   Chromium shrinks the column below the longest identifier and splits it mid-word. */
.c-table .cf-code-inline {{ overflow-wrap: normal; }}
")
            .Replace('\n', '\n');
        }

        /// <summary>
        /// The 2026 editorial layer applied on top of the base print rules: a paper-warm canvas,
        /// a branded gradient signature, a hero document header, squared avatar chips and
        /// airy ruled cards. Only paint and spacing are touched here - the fragmentation rules
        /// that keep long conversations from producing blank pages stay in <see cref="Stylesheet"/>.
        /// </summary>
        private static string EditorialCss(MarkdownTheme theme)
        {
            var accent = theme.AccentPrimary;
            var accent2 = theme.AccentSecondary;
            var accent3 = theme.AccentTertiary;
            var accentDark = theme.PrimaryDark;
            var ink = theme.TextPrimary;
            var body = theme.TextSecondary;
            var muted = theme.TextMuted;
            var rule = theme.BorderLight;
            var soft = theme.BorderSubtle;
            var tint = theme.PrimaryLight;
            var display = "'Bahnschrift', 'Segoe UI Variable Display', 'Segoe UI', 'Helvetica Neue', Arial, sans-serif";
            var mono = "'Cascadia Mono', 'Cascadia Code', Consolas, 'Courier New', monospace";

            return ($@"
/* ============================================================
   2026 editorial refresh - paper, ink, one loud accent
   ============================================================ */
html, body {{ background: #FFFDF7; }}
html, body {{ font-size: 10pt; line-height: 1.6; color: {body}; }}

/* recurring frame: warm hairline + a printed gradient signature on every page */
.cf-pageframe {{
  border: 0.9pt solid {rule};
  border-radius: 16pt;
  overflow: hidden;
  /* The gradient signature is the frame's own background: Chromium reliably repeats a
     fixed element's background and border on every printed page, while a ::before child
     only painted on page one. */
  background-image: linear-gradient(90deg, {accent} 0%, {accent2} 55%, {accent3} 100%);
  background-repeat: no-repeat;
  background-size: 100% 3.2pt;
  background-position: left top;
}}

/* ---------- page 1 hero ---------- */
.cf-dochead {{ border-bottom: 0; padding-bottom: 0; }}
.cf-dochead-hero {{
  background: linear-gradient(158deg, {tint} 0%, #FFFFFF 58%);
  border: 0.9pt solid {rule};
  border-radius: 16pt;
  padding: 15pt 17pt 16pt;
}}
.cf-dochead-top {{ display: flex; align-items: center; justify-content: space-between; gap: 10pt; }}
.cf-dochead-brand {{ display: flex; align-items: center; gap: 7pt; }}
.cf-dochead-wordmark {{
  font-family: {display}; font-size: 10pt; font-weight: 800;
  letter-spacing: -0.3pt; color: {ink};
}}
.cf-dochead-badge {{
  font-family: {mono}; font-size: 6pt; font-weight: 700; text-transform: uppercase;
  letter-spacing: 1pt; color: {muted};
  border: 0.8pt solid {rule}; border-radius: 6pt; padding: 2pt 5pt 1.5pt;
  background: #FFFFFF;
}}
.cf-dochead-kind {{
  font-family: {mono}; font-size: 6.5pt; font-weight: 700; text-transform: uppercase;
  letter-spacing: 1.4pt; color: {muted};
}}
.cf-dochead-eyebrow {{
  margin-top: 17pt;
  font-family: {mono}; font-size: 7pt; font-weight: 700; text-transform: uppercase;
  letter-spacing: 1.5pt; color: {accentDark};
}}
.cf-dochead-title {{
  margin-top: 5pt;
  font-family: {display}; font-size: 22pt; font-weight: 800;
  line-height: 1.06; letter-spacing: -0.8pt; color: {ink};
  overflow-wrap: anywhere;
}}
.cf-dochead-chips {{ display: flex; flex-wrap: wrap; gap: 5pt; margin-top: 13pt; }}
.cf-dochead-chip {{
  font-family: {display}; font-size: 7.5pt; font-weight: 600;
  color: {body}; background: #FFFFFF; border: 0.8pt solid {rule};
  border-radius: 10pt; padding: 3pt 9pt;
}}
.cf-dochead-chip-accent {{
  background: {accent}; border-color: {accent}; color: #17170C; font-weight: 700;
}}
.cf-dochead-metarow {{ display: flex; flex-wrap: wrap; gap: 5pt 16pt; margin-top: 11pt; }}
.cf-dochead-meta-label {{
  font-family: {mono}; font-size: 6.2pt; font-weight: 700;
  letter-spacing: 1pt; text-transform: uppercase; color: {muted};
}}
.cf-dochead-meta-value {{ font-size: 8pt; color: {body}; }}
.cf-dochead-link {{ font-size: 8pt; color: {accentDark}; text-decoration: none; border-bottom: 0.7pt solid {rule}; }}
.cf-dochead-strip {{
  height: 4pt; border-radius: 3pt; margin: 12pt 1pt 18pt;
  background: linear-gradient(90deg, {accent} 0%, {accent2} 52%, {accent3} 100%);
}}

.cf-brand {{
  flex: 0 0 21pt; width: 21pt; height: 21pt; border-radius: 6pt;
  background: {accent}; color: #17170C;
  display: flex; align-items: center; justify-content: center;
}}
.cf-brand-small {{ flex: 0 0 19pt; width: 19pt; height: 19pt; border-radius: 6pt; }}

/* ---------- outline ---------- */
.cf-outline {{
  background: #FFFFFF;
  border: 0.9pt solid {rule};
  border-radius: 16pt;
  padding: 14pt 15pt 15pt;
  margin-bottom: 18pt;
}}
.cf-outline-head {{ display: flex; align-items: flex-start; gap: 9pt; padding-bottom: 11pt; }}
.cf-outline-kicker {{
  font-family: {mono}; font-size: 6.3pt; font-weight: 700; text-transform: uppercase;
  letter-spacing: 1.4pt; color: {muted};
}}
.cf-outline-title {{
  font-family: {display}; font-size: 13pt; font-weight: 800;
  letter-spacing: -0.35pt; color: {ink}; margin-top: 1pt;
}}
.cf-outline-sub {{ font-size: 7.8pt; color: {muted}; margin-top: 1pt; }}
.cf-outline-count {{
  font-family: {mono}; font-size: 6.6pt; font-weight: 700; text-transform: uppercase;
  letter-spacing: 1pt; color: #FFFFFF; background: {ink};
  border: 0; border-radius: 9pt; padding: 4pt 8pt;
}}
.cf-outline-entry {{
  background: {soft};
  border: 0.8pt solid {soft};
  border-radius: 11pt;
  padding: 7.5pt 10pt;
  margin-bottom: 4pt;
  font-size: 9.2pt; color: {ink};
}}
.cf-outline-entry:hover {{ border-color: {accent}; }}
.cf-outline-num {{
  flex: 0 0 17pt; width: 17pt; height: 17pt; border-radius: 6pt;
  background: #FFFFFF; border: 0.8pt solid {rule};
  color: {accentDark}; font-family: {display}; font-size: 7.5pt; font-weight: 700;
}}
.cf-outline-label {{ line-height: 1.35; }}
.cf-outline-page {{
  flex: 0 0 30pt; width: 30pt; text-align: right;
  font-family: {mono}; font-size: 6.9pt; font-weight: 700;
  letter-spacing: 0.6pt; color: {muted};
  font-variant-numeric: tabular-nums;
}}

/* ---------- message cards: no surrounding border, tint only ---------- */
.cf-msg {{
  border: 0;
  border-radius: 14pt;
  padding: 12pt 15pt;
  margin-bottom: 13pt;
}}
.cf-user {{
  background: {tint};
}}
.cf-assistant {{ background: #FFFFFF; }}
.cf-msg-head {{
  gap: 8pt; padding-bottom: 8pt;
  /* Chromium honours break-after on flex containers unevenly; an explicit avoid-page
     plus a guard on the first body child keeps the speaker row from stranding alone
     at the bottom of a page. */
  break-after: avoid-page; break-inside: avoid;
}}
.cf-msg-body > *:first-child {{ break-before: avoid-page; }}
.cf-avatar {{
  flex: 0 0 20pt; width: 20pt; height: 20pt; border-radius: 6pt;
  box-shadow: none; font-size: 9pt;
}}
.cf-avatar-user {{ background: {ink}; color: #FFFFFF; }}
.cf-avatar-assistant {{ background: {accent}; color: #17170C; }}
.cf-author {{
  font-family: {display}; font-size: 8.6pt; font-weight: 800;
  text-transform: uppercase; letter-spacing: 0.9pt; color: {ink};
}}
.cf-model-badge {{
  font-family: {mono}; font-size: 6.4pt; font-weight: 700; text-transform: uppercase;
  letter-spacing: 0.6pt; color: {accentDark};
  background: #FFFFFF; border: 0.7pt solid {rule};
  border-radius: 8pt; padding: 2pt 6pt;
}}
.cf-timestamp {{
  font-family: {mono}; font-size: 6.4pt; letter-spacing: 0.4pt; color: {muted};
}}

/* ---------- prose ---------- */
.cf-p {{ text-align: left; hyphens: manual; margin-bottom: 6pt; }}
.c-h1 .cf-code-inline, .c-h2 .cf-code-inline, .c-h3 .cf-code-inline {{
  font-size: 0.82em; border-radius: 5pt; padding: 0.5pt 4pt;
}}
.cf-mdlink, .cf-link a {{ color: {accentDark}; text-decoration: none; border-bottom: 0.6pt solid {rule}; }}
.cf-code-inline {{
  background: {theme.InlineCodeBg}; color: {theme.InlineCodeText};
  border-radius: 4pt; padding: 0.5pt 3pt; font-size: 9.2pt;
}}
.c-h1 {{
  font-family: {display}; font-size: 16.5pt; font-weight: 800;
  letter-spacing: -0.5pt; line-height: 1.18; padding-top: 12pt;
}}
.c-h1-bar {{
  width: 44pt; height: 3pt; margin-top: 5pt; border-radius: 2pt;
  background: linear-gradient(90deg, {accent}, {accent2});
}}
.c-h2 {{
  font-family: {display}; font-size: 13pt; font-weight: 700;
  letter-spacing: -0.25pt; line-height: 1.25;
  color: {ink};
  border-left: 4pt solid {accent};
  border-radius: 2pt;
  padding: 1pt 0 1pt 9pt;
  margin: 2pt 0 1pt;
}}
.c-h3 {{
  font-family: {display}; font-size: 10.6pt; font-weight: 700;
  letter-spacing: 0.1pt; color: {ink};
}}
.c-quote {{
  background: {theme.QuoteBg};
  border-left: 3pt solid {accent2};
  border-radius: 3pt 12pt 12pt 3pt;
  padding: 10pt 14pt;
  font-style: normal;
  color: {body};
  font-size: 9.8pt;
}}
.c-listmark {{ font-family: {display}; font-weight: 700; color: {ink}; }}
.c-listitem {{ padding-bottom: 3.5pt; }}

/* ---------- code ---------- */
.c-code {{ border-radius: 12pt; border: 0.9pt solid {theme.CodeBorder}; }}
.c-code-head {{ border-radius: 11pt 11pt 0 0; padding: 5.5pt 13pt; }}
.c-code-dot {{ border-radius: 2pt; width: 7pt; height: 7pt; background: {accent}; }}
.c-code-lang {{
  font-family: {mono}; font-size: 6.6pt; font-weight: 700; text-transform: uppercase;
  letter-spacing: 1pt; color: {theme.CodeTextColor};
}}
.c-code-lines {{ font-family: {mono}; font-size: 6.4pt; letter-spacing: 0.5pt; }}
.c-code-body {{ padding: 8pt 13pt 9pt; }}
.c-code-text {{ font-size: 8.5pt; line-height: 1.5; }}
.c-code-lineno {{ font-size: 7.2pt; }}

/* ---------- tables ---------- */
.c-table {{
  border: 0.9pt solid {rule};
  border-radius: 10pt;
  overflow: hidden;
  margin: 10pt 0;
}}
.c-table th {{
  background: {theme.TableHeaderBg};
  color: {theme.TableHeaderText};
  border: 0; border-bottom: 1pt solid {theme.TableHeaderRule};
  padding: 8pt 9.5pt;
  font-family: {display}; font-size: 8.4pt; font-weight: 700;
  text-transform: uppercase; letter-spacing: 0.8pt;
}}
.c-table td {{
  border: 0; border-bottom: 0.7pt solid {soft};
  padding: 7pt 9.5pt; font-size: 9pt; line-height: 1.5;
}}
.c-table tr:last-child td {{ border-bottom: 0; }}
.c-table tr.c-stripe td {{ background: {theme.TableStripe}; }}
.c-table td.c-first {{ color: {ink}; font-weight: 700; }}

/* ---------- quiz, answers, chips ---------- */
.c-answer {{
  background: {accent}; border: 0; color: #17170C;
  border-radius: 10pt; padding: 5pt 11pt; font-weight: 700;
}}
.cf-quiz-qnum {{ background: {accent}; border: 0; color: #17170C; border-radius: 6pt; }}
.cf-quiz-key {{ border-radius: 5pt; background: #FFFFFF; border: 0.7pt solid {rule}; }}
.cf-quiz-panel {{ border-radius: 10pt; }}
.c-button {{ background: #FFFFFF; border: 0.8pt solid {rule}; border-radius: 12pt; }}

/* ---------- images ---------- */
.c-img img {{ border: 0.9pt solid {rule}; border-radius: 10pt; }}
.c-img figcaption {{ font-family: {mono}; font-size: 7pt; letter-spacing: 0.4pt; color: {muted}; }}
");
        }

        /// <summary>
        /// The Chromium recurring page footer: a monospaced brand mark on the left and a
        /// restrained page counter on the right, so every printed page looks designed.
        /// </summary>
        public static string FooterTemplate(string provider)
        {
            var name = Escape(provider);

            return
                "<div class=\"page-footer\">" +
                "  <span class=\"pf-brand\"><span class=\"pf-dot\"></span>chat2pdf<span class=\"pf-sep\">/</span>" +
                System.Net.WebUtility.HtmlEncode(name.ToLowerInvariant()) +
                "  </span>" +
                "  <span class=\"pf-page\">Page <span class=\"pageNumber\"></span> of <span class=\"totalPages\"></span></span>" +
                "</div>" +
                "<style>" +
                "  .page-footer { display: flex; align-items: center; justify-content: space-between;" +
                "    width: 100%; padding: 0 7pt; line-height: 1;" +
                "    font-family: 'Cascadia Mono', Consolas, 'Courier New', monospace;" +
                "    font-size: 6.8pt; letter-spacing: 0.6pt; text-transform: uppercase; color: #8A887E; }" +
                "  .pf-brand { display: flex; align-items: center; gap: 5pt; font-weight: 700; color: #3B3B33; }" +
                "  .pf-dot { display: inline-block; width: 5pt; height: 5pt; border-radius: 2pt; background: #C8F24B; }" +
                "  .pf-sep { color: #BEBBAE; padding: 0 1pt; }" +
                "  .page-footer .pageNumber, .page-footer .totalPages { font-weight: 700; color: #3B3B33; }" +
                "</style>";
        }

        private static string Escape(string value)
        {
            var builder = new StringBuilder(value.Length + 16);
            foreach (var character in value)
            {
                builder.Append(character switch
                {
                    '<' => "&lt;",
                    '>' => "&gt;",
                    '&' => "&amp;",
                    '"' => "&quot;",
                    '\'' => "&#39;",
                    _ => character
                });
            }

            return builder.ToString();
        }
    }
}
