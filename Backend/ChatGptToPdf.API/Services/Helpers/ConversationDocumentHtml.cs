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
        private static readonly Regex OutlineTitleCleanup = new(@"[`*_>#\[\]]", RegexOptions.Compiled);

        public static string BuildHtml(
            string title,
            string provider,
            IReadOnlyList<ChatMessage> messages,
            MarkdownTheme theme,
            IReadOnlyDictionary<string, byte[]> images,
            Action<string>? logWarning)
        {
            var isGemini = provider.Contains("Gemini", StringComparison.OrdinalIgnoreCase);
            var providerLabel = isGemini ? "Google Gemini" : "ChatGPT";
            var accent = theme.AccentPrimary;
            var accentDark = theme.PrimaryDark;
            var textMuted = theme.TextMuted;
            var borderLight = theme.BorderLight;
            var borderSubtle = theme.BorderSubtle;

            var builder = new StringBuilder(64 * 1024);

            builder.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\">");
            builder.Append("<title>").Append(Escape(title)).Append("</title>");
            builder.Append("<style>").Append(Stylesheet(theme)).Append("</style>");
            builder.Append("</head><body>");

            // ------------------------------------------------ recurring page frame (every page)
            // position:fixed repeats the frame on every printed page in Chromium.
            builder.Append("<div class=\"cf-pageframe\" aria-hidden=\"true\"></div>");

            // ---------------------------------------------------------- document header (page 1)
            builder.Append("<div class=\"cf-dochead\">");
            builder.Append("<div class=\"cf-dochead-row\">");
            builder.Append("<div class=\"cf-dochead-left\">");
            builder.Append("<span class=\"cf-brand\">")
                .Append(PrintIcons.Svg("sparkles", 12f))
                .Append("</span>");
            builder.Append("<span class=\"cf-dochead-titles\">");
            builder.Append("<span class=\"cf-dochead-title\">").Append(Escape(title)).Append("</span>");
            builder.Append("<span class=\"cf-dochead-sub\">").Append("A conversation with ")
                .Append(Escape(providerLabel)).Append("</span>");
            builder.Append("</span>");
            builder.Append("</div>");
            builder.Append("<span class=\"cf-dochead-meta\">")
                .Append(Escape($"{messages.Count} messages  |  {DateTime.Now:MMM dd, yyyy \u2022 HH:mm}"))
                .Append("</span>");
            builder.Append("</div>");
            builder.Append("<div class=\"cf-dochead-rule\"></div>");
            builder.Append("</div>");

            // ---------------------------------------------------------- conversation outline
            builder.Append(BuildOutlineHtml(messages, accent, accentDark, textMuted, borderLight, borderSubtle));

            // ---------------------------------------------------------- messages
            builder.Append(ConversationHtmlRenderer.RenderMessagesArea(provider, messages, theme, images, logWarning));

            builder.Append("</body></html>");
            return builder.ToString();
        }

        private static string BuildOutlineHtml(
            IReadOnlyList<ChatMessage> messages,
            string accent,
            string accentDark,
            string textMuted,
            string borderLight,
            string borderSubtle)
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
            builder.Append("<span class=\"cf-outline-title\">Conversation Outline</span>");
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
                builder.Append("</a>");
            }

            builder.Append("</div>");
            return builder.ToString();

            static string BuildOutlineTitle(string content)
            {
                var title = OutlineTitleCleanup.Replace(content ?? string.Empty, string.Empty);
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
  padding: 9pt 12pt 12pt;
  /* typographic fragmentation control: no single stray line at page top/bottom */
  orphans: 3;
  widows: 3;
  font-family: 'Inter', 'Segoe UI', 'SF Pro Display', Roboto, 'Helvetica Neue', Arial, Calibri, sans-serif;
  font-size: 10.5pt;
  line-height: 1.5;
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
.cf-dochead-rule {{ margin-top: 10pt; border: 0; border-top: 1pt solid {borderLight}; margin-bottom: 10pt; }}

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
  break-inside: avoid;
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

/* ---------- recurring page frame: every printed page gets a defined border ----------
   position:fixed repeats on each printed page in Chromium; inset 0 ties the frame
   to the page content area, and body padding keeps text inside the frame. The soft
   corner radius keeps the frame looking like a document card, not a form. Color is
   literal: the stylesheet is rendered by Stylesheet(theme), which owns its own palette. */
.cf-pageframe {{
  position: fixed; top: 0; right: 0; bottom: 0; left: 0;
  border: 1.3pt solid #C0C3C9;
  border-radius: 14pt;
  pointer-events: none;
}}

/* ---------- messages ---------- */
.cf-msg {{
  border: 1pt solid {borderLight}; border-radius: 12pt;
  padding: 12pt 15pt; margin-bottom: 14pt;
}}
.cf-user {{
  background: linear-gradient(180deg, {theme.PrimaryLight} 0%, {theme.BorderSubtle} 100%);
  border-color: {theme.TableHeaderRule};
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
.cf-p {{ margin: 0 0 5.5pt 0; text-align: justify; text-justify: inter-word; hyphens: auto; }}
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
  padding-top: 12pt; padding-bottom: 3pt; font-size: 16pt; font-weight: 800;
  line-height: 1.25; color: {theme.TextPrimary}; letter-spacing: -0.2pt;
}}
.c-h1-bar {{
  width: 54pt; height: 3.5pt; margin-top: 4pt;
  background: linear-gradient(90deg, {theme.AccentPrimary}, {theme.PrimaryDark});
  border-radius: 2pt;
}}
.c-h2 {{
  padding-top: 10pt; padding-bottom: 5pt;
  border-left: 3pt solid {theme.AccentPrimary}; padding-left: 11pt;
  font-size: 13.5pt; font-weight: 700; line-height: 1.3;
  color: {theme.PrimaryDark};
}}
.c-h3 {{
  padding-top: 8pt; padding-bottom: 3pt; font-size: 11.5pt; font-weight: 700;
  color: {theme.TextPrimary};
}}

/* ---------- blockquote: soft tinted callout ---------- */
.c-quote {{
  margin: 6pt 0; background: {theme.QuoteBg}; border-radius: 8pt;
  border-left: 3.5pt solid {theme.AccentPrimary};
  padding: 10pt 14pt; font-size: 10pt; font-style: italic;
  color: {theme.TextSecondary}; line-height: 1.5;
}}

/* ---------- lists ---------- */
.c-listitem {{ display: flex; align-items: flex-start; gap: 5pt; padding-bottom: 4pt; }}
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
        /// The Chromium recurring page footer: a restrained centered page number. No branding,
        /// no logos - the page frame carries the structure around it.
        /// </summary>
        public static string FooterTemplate(string provider)
        {
            return
                "<div style=\"width:100%;text-align:center;\" class=\"page-footer\">" +
                "  <span style=\"font-size:8pt;font-family:'Segoe UI',Arial,sans-serif;color:#71717A;\">" +
                "    Page <span class=\"pageNumber\"></span> of <span class=\"totalPages\"></span>" +
                "  </span>" +
                "</div>" +
                "<style>" +
                "  .page-footer { line-height: 1; }" +
                "  .page-footer .pageNumber, .page-footer .totalPages { font-weight: 600; color: #3F3F46; }" +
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
