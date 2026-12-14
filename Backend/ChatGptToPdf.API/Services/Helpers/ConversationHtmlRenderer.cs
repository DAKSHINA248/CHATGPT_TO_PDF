using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using ChatGptToPdf.API.Models.Enums;
using ChatGptToPdf.API.Services.Rendering;

namespace ChatGptToPdf.API.Services.Helpers
{
    /// <summary>
    /// Design palettes for the conversation document, shared by the HTML renderer and the
    /// document template. Derived from the original printed design.
    /// </summary>
    public static class PdfDesign
    {
        public static class ChatGptColors
        {
            public const string Primary = "#10A37F";
            public const string BadgeBorder = "#BBF7D0";
            public const string AnswerBg = "#F0FDF4";
            public const string TextPrimary = "#09090B";
        }

        public static class GeminiColors
        {
            public const string ModelBadgeBg = "#EEF4FF";
            public const string ModelBadgeBorder = "#D2E3FC";
            public const string ModelBadgeText = "#1A73E8";
            public const string UserAvatarBg = "#3C4043";
        }
    }    /// <summary>
    /// Converts inline component tags embedded in plain-text regions (markdown table cells,
    /// where the component tree cannot carry them) into their printable text. Entity tags
    /// render as their value plus optional disambiguation; citation markers and icon slots
    /// vanish; everything else is left untouched.
    /// </summary>
    internal static class InlineTagTextStripper
    {
        private static readonly Regex EntityTagRegex = new(
            @"<Entity\b[^>]*?value\s*=\s*""([^""]+)""[^>]*?/?>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex CiteTagRegex = new(
            @"<Cite\b[^>]*?/?>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex IconTagRegex = new(
            @"<icon\b[^>]*?/?>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static string StripToPrintableText(string text)
        {
            if (string.IsNullOrEmpty(text) || !text.Contains('<')) return text;

            var result = CiteTagRegex.Replace(text, " ");
            result = EntityTagRegex.Replace(result, match =>
            {
                var value = match.Groups[1].Value;
                var disambig = Regex.Match(match.Value, @"disambig\s*=\s*""([^""]*)""");
                return disambig.Success && disambig.Groups[1].Value.Length > 0
                    ? $"{value} ({disambig.Groups[1].Value})"
                    : value;
            });
            result = IconTagRegex.Replace(result, string.Empty);
            return result;
        }
    }

    /// <summary>
        /// Renders a full conversation document as a self-contained HTML page that Chromium can
    /// print to PDF. All conversation text is HTML-escaped before it enters the markup, so
    /// message content is displayed, never executed and never re-parsed as HTML.
    ///
    /// Component markup (the DIL serialization: grid, box, row, card, AsyncImage, ...) is
    /// parsed with <see cref="ChatGptContentParser"/> and drawn with real CSS layout - the same
    /// vocabulary the previous QuestPDF renderer used, but expressed in HTML/CSS so grids,
    /// cards, columns and diagrams render exactly instead of approximated.
    /// </summary>
    public static class ConversationHtmlRenderer
    {
        // CSS pixels used by the component markup -> print points.
        private const float PxToPoint = 0.75f;

        // Printable width/height budget so a long conversation never overflows a page.
        private const float MaxPrintWidthPt = 440f;
        private const float MaxImageHeightPt = 360f;

        private static readonly string[] InlineFonts =
        {
            "Inter", "Segoe UI", "Arial"
        };

        private static readonly Regex StandaloneImageRegex = new(
            @"^[ \t]*!\[([^\]]*)\]\(\s*(https?://[^\s)]+)\s*\)[ \t]*$",
            RegexOptions.Compiled | RegexOptions.Multiline);

        private static readonly Regex BlockMarkdownRegex = new(
            @"^[ \t]*(#{1,6}\s|>\s|[-*+]\s|\d+[.)]\s|\||-{3,}[ \t]*$|\*{3,}[ \t]*$|_{3,}[ \t]*$|```)",
            RegexOptions.Compiled | RegexOptions.Multiline);

        private static readonly Regex InlineTokenRegex = new(
            @"(\*\*\*[^*]+\*\*\*|\*\*[^*]+\*\*|\*[^*]+\*|~~[^~]+~~|`[^`]+`|\[[^\]]+\]\([^)]+\))",
            RegexOptions.Compiled);

        private static readonly Regex LinkTokenRegex = new(
            @"^\[([^\]]+)\]\(([^)]+)\)$",
            RegexOptions.Compiled);

        private static readonly Regex ImageTokenRegex = new(
            @"^!\[([^\]]*)\]\(([^)]+)\)$",
            RegexOptions.Compiled);

        private static readonly Regex TagAttributeRegex = new(
            @"([A-Za-z][A-Za-z0-9-]*)\s*=\s*(""([^""]*)""|'([^']*)'|([^\s>]+))",
            RegexOptions.Compiled);

        // ---------------------------------------------------------------- document assembly

        /// <summary>
        /// Renders the whole conversation document. <paramref name="images"/> maps the resolved
        /// image URLs to their bytes; anything it does not contain is drawn as a fallback.
        /// </summary>
        public static string RenderDocument(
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
            return RenderDocumentWithDiagnostics(
                title, provider, messages, theme, images, logWarning, sharedUrl, exportedAt, mermaidDiagrams, outlinePageNumbers).Html;
        }

        /// <summary>
        /// Renders the document and additionally returns the per-export image diagnostics:
        /// how many image references were discovered, resolved to real assets, loaded by the
        /// browser, and represented by fallbacks, split by failure category.
        /// </summary>
        public static (string Html, ImageDiagnostics ImageDiagnostics, MermaidDiagnostics MermaidDiagnostics) RenderDocumentWithDiagnostics(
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
            var discovered = CountImageReferenceOccurrences(messages);

            var (html, mermaidDiagnostics) = ConversationDocumentHtml.BuildHtml(
                title, provider, messages, theme, images, logWarning, sharedUrl, exportedAt, mermaidDiagrams, outlinePageNumbers);

            // The fallback counters live in the produced markup, so callers do not need the
            // render context instance to summarize the export.
            var sourceUnavailable = pyeRegexCount(html, "Image could not be retrieved for this reference");
            var queryWithoutAsset = pyeRegexCount(html, "Illustration not available in the shared conversation");
            var fallbacks = sourceUnavailable + queryWithoutAsset;

            var diagnostics = new ImageDiagnostics(
                Discovered: discovered,
                Resolved: images.Count,
                LoadedByBrowser: images.Count,
                Failed: sourceUnavailable + queryWithoutAsset,
                SourceUnavailable: sourceUnavailable,
                QueryWithoutAsset: queryWithoutAsset,
                FallbackPlaceholders: fallbacks);

            return (html, diagnostics, mermaidDiagnostics);
        }

        private static int pyeRegexCount(string text, string needle)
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

        /// <summary>
        /// Counts every <c>&lt;AsyncImage&gt;</c> tag occurrence plus standalone markdown
        /// images (non-distinct, per-position references).
        /// </summary>
        public static int CountImageReferenceOccurrences(IReadOnlyList<ChatMessage> messages)
        {
            var regex = new Regex(@"<AsyncImage\b[^>]*?>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
            var markdownImage = new Regex(
                @"^\s*!\[([^\]]*)\]\(\s*(https?://[^\s)]+)\s*\)\s*$",
                RegexOptions.Compiled | RegexOptions.Multiline);

            var total = 0;
            foreach (var message in messages)
            {
                if (string.IsNullOrWhiteSpace(message.Content)) continue;
                total += regex.Matches(message.Content).Count;
                total += markdownImage.Matches(message.Content).Count;
            }

            return total;
        }

        internal static string RenderMessagesArea(
            string provider,
            IReadOnlyList<ChatMessage> messages,
            MarkdownTheme theme,
            IReadOnlyDictionary<string, byte[]> images,
            Action<string>? logWarning,
            IReadOnlyDictionary<string, MermaidRenderResult>? mermaidDiagrams = null)
        {
            var context = new RenderContext(images, theme, logWarning, mermaidDiagrams);
            var builder = new StringBuilder();

            // Quiz detection runs once, ahead of rendering: detection decides what the
            // conversation establishes, the loop below only presents it. It is a ChatGPT
            // convention (question + lettered options + a stated answer key); Gemini and Grok
            // answers routinely use plain numbered lists that look option-shaped, and lifting
            // those into an "answer" panel would misrepresent ordinary content.
            IReadOnlyDictionary<int, QuizQuestion> quizzes = provider.Contains("ChatGPT", StringComparison.OrdinalIgnoreCase)
                ? QuizAnswerDetector.Analyze(messages)
                : new Dictionary<int, QuizQuestion>();

            for (var index = 0; index < messages.Count; index++)
            {
                var message = messages[index];
                var isUser = message.SenderType == SenderType.User;

                builder.Append("<div class=\"cf-msg ");
                builder.Append(isUser ? "cf-user" : "cf-assistant");
                // Short bubbles stay on one page; long answers are allowed to flow so a
                // multi-page response never leaves a trapped blank page behind.
                if ((message.Content?.Length ?? 0) <= 600)
                {
                    builder.Append(" cf-msg-short");
                }
                builder.Append("\">");

                builder.Append("<div class=\"cf-msg-head\">");
                builder.Append("<span class=\"cf-avatar ");
                builder.Append(isUser
                    ? "cf-avatar-user"
                    : "cf-avatar-assistant");
                builder.Append("\">");
                builder.Append(isUser
                    ? PrintIcons.Svg("user", 10.5f)
                    : PrintIcons.Svg("sparkles", 10.5f));
                builder.Append("</span>");
                builder.Append("<span class=\"cf-author\">");
                builder.Append(Escape(isUser ? "You" : provider));
                builder.Append("</span>");

                if (!isUser)
                {
                    builder.Append("<span class=\"cf-model-badge\">");
                    builder.Append(provider.Contains("Gemini", StringComparison.OrdinalIgnoreCase)
                        ? "Gemini 2.0"
                        : provider.Contains("Grok", StringComparison.OrdinalIgnoreCase)
                            ? "Grok"
                            : "GPT-4o");
                    builder.Append("</span>");
                }

                if (message.SenderType == SenderType.User)
                {
                    builder.Append("<span class=\"cf-section-anchor\" id=\"question-")
                        .Append(index)
                        .Append("\"></span>");
                }

                if (message.Timestamp.HasValue)
                {
                    builder.Append("<span class=\"cf-timestamp\">");
                    builder.Append(Escape(message.Timestamp.Value.ToString("MMM dd, yyyy \u2022 HH:mm")));
                    builder.Append("</span>");
                }

                builder.Append("</div>");
                builder.Append("<div class=\"cf-msg-body\">");
                if (quizzes.TryGetValue(index, out var quizQuestion))
                {
                    RenderQuizMessageBody(builder, message, quizQuestion, context);
                }
                else
                {
                    builder.Append(RenderContent(message.Content ?? string.Empty, context, alignCenter: false));
                }
                builder.Append("</div>");
                builder.Append("</div>");
            }

            return builder.ToString();
        }

        /// <summary>
        /// Quiz message body: the question stem and its options are lifted from the raw
        /// message into the study-guide layout, and the answer status panel is sized by
        /// the detected evidence level. With component markup the original content stays
        /// untouched and only the status panel is appended after it. The user's picked
        /// option is never rendered here - the conversation's evidence alone decides what
        /// appears under "Correct Answer".
        /// </summary>
        private static void RenderQuizMessageBody(
            StringBuilder builder,
            ChatMessage message,
            QuizQuestion quiz,
            RenderContext context)
        {
            builder.Append("<div class=\"cf-quiz\">");

            // A long explanation can hold a numbered list that looks like a quiz. The quiz
            // layout only prints the stem and the options, so using it for a message that is
            // far larger than those parts would drop the rest of the message from the PDF.
            // Such a message keeps its original content and only gains the status panel.
            // Real quiz messages are short. A long message that merely contains a numbered list
            // is an explanation, and its whole text must print.
            var rawContent = message.Content ?? string.Empty;
            var isMostlyQuiz = rawContent.Length <= 1200;

            if (!quiz.HasComponentMarkup && !isMostlyQuiz)
            {
                builder.Append(RenderContent(rawContent, context, alignCenter: false));
                RenderQuizStatusPanel(builder, quiz, context);
                builder.Append("</div>");
                return;
            }

            if (!quiz.HasComponentMarkup)
            {
                // stem (original questions keep every word; only option lines are lifted)
                var stem = (quiz.StemMarkdown ?? string.Empty).Trim();
                if (stem.Length > 0)
                {
                    builder.Append("<div class=\"cf-quiz-q\">");
                    builder.Append("<span class=\"cf-quiz-qnum\">").Append(quiz.Number).Append("</span>");
                    builder.Append("<span class=\"cf-quiz-qtext\">");
                    if (BlockMarkdownRegex.IsMatch(stem))
                    {
                        var stemHtml = new StringBuilder();
                        RenderMarkdownBlocks(stemHtml, stem, context);
                        builder.Append(stemHtml.ToString());
                    }
                    else
                    {
                        var stemHtml = new StringBuilder();
                        RenderInlineSpans(stemHtml, stem, context);
                        builder.Append(stemHtml.ToString());
                    }
                    builder.Append("</span>");
                    builder.Append("</div>");
                }

                // options as a clean vertical list (labels stay exactly as they arrived)
                if (quiz.Options.Count > 0)
                {
                    builder.Append("<div class=\"cf-quiz-opts\">");
                    foreach (var option in quiz.Options)
                    {
                        var isCorrect = quiz.Confidence == QuizConfidence.Confirmed &&
                                        option.Label.Equals(quiz.CorrectAnswerLabel, StringComparison.OrdinalIgnoreCase);
                        builder.Append("<div class=\"cf-quiz-opt");
                        builder.Append(isCorrect ? " is-correct\"" : "\"");
                        builder.Append(">");
                        builder.Append("<span class=\"cf-quiz-key\">").Append(Escape(option.Label)).Append("</span>");
                        builder.Append("<span class=\"cf-quiz-opttext\">");
                        var optionHtml = new StringBuilder();
                        RenderInlineSpans(optionHtml, option.Text, context);
                        builder.Append(optionHtml.ToString());
                        builder.Append("</span>");
                        builder.Append("</div>");
                    }
                    builder.Append("</div>");
                }
            }
            else
            {
                // structured content: the original markup renders itself, unchanged
                builder.Append(RenderContent(message.Content ?? string.Empty, context, alignCenter: false));
            }

            RenderQuizStatusPanel(builder, quiz, context);
            builder.Append("</div>");
        }

        /// <summary>
        /// Exactly one status panel per detected question, chosen purely by confidence:
        /// green Correct Answer, neutral "not confirmed", or amber "unclear" for conflicts.
        /// </summary>
        private static void RenderQuizStatusPanel(
            StringBuilder builder,
            QuizQuestion quiz,
            RenderContext context)
        {
            switch (quiz.Confidence)
            {
                case QuizConfidence.Confirmed:
                {
                    builder.Append("<div class=\"cf-quiz-panel cf-quiz-panel-correct\">");
                    builder.Append("<div class=\"cf-quiz-panel-head\">");
                    builder.Append("<span class=\"c-icon\">").Append(PrintIcons.Svg("check", 9f)).Append("</span>");
                    builder.Append("Correct Answer");
                    builder.Append("</div>");
                    builder.Append("<div class=\"cf-quiz-panel-val\">");
                    if (!string.IsNullOrEmpty(quiz.CorrectAnswerLabel) &&
                        quiz.CorrectAnswerText != quiz.CorrectAnswerLabel)
                    {
                        builder.Append("<span class=\"cf-quiz-key\">").Append(Escape(quiz.CorrectAnswerLabel!)).Append("</span>");
                    }
                    builder.Append("<span>");
                    var answerHtml = new StringBuilder();
                    RenderInlineSpans(answerHtml, quiz.CorrectAnswerText ?? quiz.CorrectAnswerLabel ?? string.Empty, context);
                    builder.Append(answerHtml.ToString());
                    builder.Append("</span>");
                    builder.Append("</div>");
                    if (quiz.EvidenceKind == QuizEvidenceKind.Explanation)
                    {
                        builder.Append("<div class=\"cf-quiz-panel-note\">");
                        builder.Append(Escape("Established by the assistant's explanation below."));
                        builder.Append("</div>");
                    }
                    builder.Append("</div>");
                    break;
                }

                case QuizConfidence.Unconfirmed:
                    builder.Append("<div class=\"cf-quiz-panel cf-quiz-panel-neutral\">");
                    builder.Append("<div class=\"cf-quiz-panel-head\">");
                    builder.Append("<span class=\"c-icon\">").Append(PrintIcons.Svg("info", 9f)).Append("</span>");
                    builder.Append("Answer not confirmed in conversation");
                    builder.Append("</div>");
                    builder.Append("</div>");
                    break;

                case QuizConfidence.Ambiguous:
                    builder.Append("<div class=\"cf-quiz-panel cf-quiz-panel-unclear\">");
                    builder.Append("<div class=\"cf-quiz-panel-head\">");
                    builder.Append("<span class=\"c-icon\">").Append(PrintIcons.Svg("shield-alert", 9f)).Append("</span>");
                    builder.Append("Answer unclear");
                    builder.Append("</div>");
                    builder.Append("<div class=\"cf-quiz-panel-note\">");
                    builder.Append(Escape(string.IsNullOrEmpty(quiz.ConflictNote)
                        ? "The conversation's evidence is ambiguous."
                        : $"Conflicting answers in the conversation ({quiz.ConflictNote})."));
                    builder.Append("</div>");
                    builder.Append("</div>");
                    break;
            }
        }

        /// <summary>
        /// Renders message content: component markup goes through the component pipeline and
        /// plain markdown goes through the block renderer, exactly like the previous design.
        /// </summary>
        internal static string RenderContent(
            string markdown,
            RenderContext context,
            bool alignCenter)
        {
            if (string.IsNullOrWhiteSpace(markdown))
            {
                return string.Empty;
            }

            // Rendered provider markup can carry a Mermaid container instead of a fence.
            // Normalizing it here keeps both markdown and component content on one path.
            markdown = MermaidSupport.NormalizeHtmlContainers(markdown);
            markdown = NormalizeTablesInlineTags(markdown);

            var builder = new StringBuilder();

            if (ChatGptContentParser.ContainsComponentMarkup(markdown) || StandaloneImageRegex.IsMatch(markdown))
            {
                RenderNodes(builder, ChatGptContentParser.Parse(markdown), context, alignCenter);
                return builder.ToString();
            }

            RenderMarkdownBlocks(builder, markdown, context);
            return builder.ToString();
        }

        // ---------------------------------------------------------------- inline tags in tables

        private static readonly Regex TableBlockLineRegex = new(
            @"(?m)^[ \t]*\|.*$",
            RegexOptions.Compiled);

        /// <summary>
        /// Markdown table lines that embed inline component tags (Entity, Cite, icon) are
        /// normalized to their printable text before parsing. Otherwise the component-tree
        /// parser shatters the table into text fragments and only its header row survives.
        /// </summary>
        private static string NormalizeTablesInlineTags(string markdown)
        {
            if (string.IsNullOrEmpty(markdown) ||
                !markdown.Contains('|') ||
                !markdown.Contains('<'))
            {
                return markdown;
            }

            var hasTable = markdown.Split('\n').Any(line => line.TrimStart().StartsWith('|'));
            if (!hasTable) return markdown;

            return TableBlockLineRegex.Replace(markdown, line =>
                InlineTagTextStripper.StripToPrintableText(line.Value));
        }

        // ---------------------------------------------------------------- component tree flow

        /// <summary>
        /// Mirrors the block flow of the previous renderer: sibling inline components merge
        /// into the surrounding paragraph unless the markup placed them on separate lines.
        /// </summary>
        private static void RenderNodes(
            StringBuilder builder,
            List<ContentNode> nodes,
            RenderContext context,
            bool alignCenter)
        {
            var inline = new List<InlineItem>();
            var previousWasInlineElement = false;
            var inlineBreakPending = false;

            void FlushInline()
            {
                previousWasInlineElement = false;
                inlineBreakPending = false;

                if (inline.Count == 0) return;

                var centerText = alignCenter || inline.Any(IsTextCentered);
                builder.Append("<p class=\"cf-p");
                builder.Append(centerText ? " cf-center" : string.Empty);
                builder.Append("\">");
                AppendInlineRun(builder, inline, context);
                builder.Append("</p>");

                inline.Clear();
            }

            foreach (var node in nodes)
            {
                if (node.Kind == ContentNodeKind.Element && ChatGptContentParser.IsInlineComponentTag(node.Tag))
                {
                    if (previousWasInlineElement || inlineBreakPending) FlushInline();

                    inline.Add(ChatGptContentParser.ToInlineItem(node));
                    previousWasInlineElement = true;
                    continue;
                }

                switch (node.Kind)
                {
                    case ContentNodeKind.Text:
                    {
                        if (inline.Count > 0 && StartsWithBlankLine(node.Text)) FlushInline();
                        else if (inline.Count > 0 &&
                                 inline[^1].Component == InlineComponentKind.Icon &&
                                 StartsWithLineBreak(node.Text))
                        {
                            FlushInline();
                        }

                        foreach (var chunk in SplitParagraphChunks(node.Text))
                        {
                            if (IsStandaloneImage(chunk))
                            {
                                FlushInline();
                                AppendStandaloneImage(builder, chunk, context);
                                continue;
                            }

                            if (IsBlockMarkdown(chunk))
                            {
                                FlushInline();
                                RenderMarkdownBlocks(builder, chunk, context);
                                continue;
                            }

                            inline.AddRange(ChatGptContentParser.ParseInlineItems(chunk));
                            previousWasInlineElement = false;
                        }

                        inlineBreakPending = EndsWithLineBreak(node.Text);
                        break;
                    }

                    case ContentNodeKind.CodeBlock:
                        FlushInline();
                        AppendCodeBlock(builder, node.Text, node.Language, context);
                        break;

                    case ContentNodeKind.AnswerHint:
                        FlushInline();
                        AppendAnswerHint(builder, node);
                        break;

                    default:
                        FlushInline();
                        AppendElement(builder, node, context);
                        break;
                }
            }

            FlushInline();
        }

        private static void AppendElement(StringBuilder builder, ContentNode element, RenderContext context)
        {
            switch (element.Tag.ToLowerInvariant())
            {
                case "box":
                case "column":
                case "example":
                case "table-wrap":
                    AppendBox(builder, element, context);
                    break;

                case "row":
                    AppendRow(builder, element, context);
                    break;

                case "grid":
                    AppendGrid(builder, element, context);
                    break;

                case "grid-item":
                case "card":
                case "section":
                case "stack":
                case "columns":
                case "list":
                case "list-item":
                case "output":
                    builder.Append("<div class=\"c-flow\">");
                    RenderNodes(builder, element.Children, context, false);
                    builder.Append("</div>");
                    break;

                case "divider":
                    builder.Append("<hr class=\"c-divider\">");
                    break;

                case "asyncimage":
                case "image":
                    AppendImage(builder, element, context);
                    break;

                case "radio-group":
                    builder.Append("<div class=\"c-radiogroup\">");
                    RenderNodes(builder, element.Children, context, false);
                    builder.Append("</div>");
                    break;

                case "radio":
                    AppendRadio(builder, element, context);
                    break;

                case "button":
                    AppendButton(builder, element);
                    break;

                case "title":
                    AppendTitle(builder, element, context);
                    break;

                case "text":
                    AppendStyledText(builder, element, context);
                    break;

                default:
                    builder.Append("<div class=\"c-flow\">");
                    RenderNodes(builder, element.Children, context, false);
                    builder.Append("</div>");
                    break;
            }
        }

        // ---------------------------------------------------------------- layout containers

        // ---------------------------------------------------------------- pagination sizing

        /// <summary>
        /// Blocks may stay whole across page breaks only while their estimated printed
        /// height stays inside this budget, in body-text lines (~15pt each, so roughly a
        /// third of a printed page). Anything taller fragments naturally instead of being
        /// pushed onto a fresh page and leaving trapped whitespace.
        /// </summary>
        private const float SmallKeepBudgetLines = 20f;

        /// <summary>
        /// Rough printed height of a rendered node tree, in body-text lines. Used only for
        /// pagination class decisions (keep-together vs allow-fragmentation), never for
        /// content layout.
        /// </summary>
        private static float EstimateNodeLines(ContentNode node)
        {
            switch (node.Kind)
            {
                case ContentNodeKind.Text:
                    return 1f + (node.Text?.Length ?? 0) / 80f;

                case ContentNodeKind.CodeBlock:
                    var codeLines = string.IsNullOrEmpty(node.Text) ? 1 : node.Text.Split('\n').Length;
                    return Math.Min(codeLines, 40) * 0.8f;

                case ContentNodeKind.AnswerHint:
                    return 1.5f;

                case ContentNodeKind.Element:
                    return EstimateElementLines(node);

                default:
                    return 1f;
            }
        }

        private static float EstimateNodesLines(IEnumerable<ContentNode> nodes) =>
            nodes.Sum(EstimateNodeLines);

        private static float EstimateElementLines(ContentNode element)
        {
            var tag = (element.Tag ?? string.Empty).ToLowerInvariant();
            if (ChatGptContentParser.IsInlineComponentTag(tag)) return 1f;

            switch (tag)
            {
                case "row":
                    // Row children sit side by side: height is the tallest child.
                    return element.Children.Select(EstimateNodeLines).DefaultIfEmpty(0f).Max() + 1f;

                case "asyncimage":
                case "image":
                    return 12f;

                case "divider":
                    return 1f;

                case "button":
                    return 2f;

                case "title":
                    return 1.5f;

                case "radio-group":
                    return 1f + EstimateNodesLines(element.Children);

                case "radio":
                    return 1.5f;

                default:
                    return EstimateNodesLines(element.Children) + 0.5f;
            }
        }

        /// <summary>
        /// Estimated height of a grid: the tallest item in each row accumulates, because
        /// grid rows are the fragmentation boundary Chromium aligns to.
        /// </summary>
        private static float EstimateGridLines(IReadOnlyList<ContentNode> items, int columns)
        {
            var rowMax = 0f;
            var total = 0f;
            var inRow = 0;
            foreach (var item in items)
            {
                rowMax = Math.Max(rowMax, EstimateNodeLines(item));
                if (++inRow == columns)
                {
                    total += rowMax;
                    rowMax = 0f;
                    inRow = 0;
                }
            }
            if (inRow > 0) total += rowMax;
            return total + 1f;
        }

        private static void AppendBox(StringBuilder builder, ContentNode box, RenderContext context)
        {
            var background = TokenBackgroundValue(box.GetAttr("background"), context.Theme);
            var hasBorder = ChatGptContentParser.TryReadBorder(box.GetAttr("border"), out var borderWidth, out var borderColor);
            var radiusToken = box.GetAttr("radius");
            var radius = radiusToken == null ? 0f : RadiusValue(radiusToken);
            var padding = ResolvePadding(box.GetAttr("padding"), 4f);
            var centered = IsCentered(box);

            var size = box.GetAttr("size");
            var width = box.GetAttr("width");

            float? chipSize = TryParsePx(size, out var parsedChip) ? parsedChip : null;
            float? boxWidth = TryParsePx(width, out var parsedWidth) ? parsedWidth : null;

            // An icon-only box (single icon child, no declared size) is an icon chip in
            // practice: without a declared square it would otherwise take its share of the
            // row and render as a full-width gray pill behind the glyph.
            var iconChip = chipSize is null && boxWidth is null ? IconChipWidth(box) : null;
            if (iconChip > 0)
            {
                padding = padding.Cap(iconChip.Value * 0.22f);
            }

            if (chipSize.HasValue)
            {
                var chipPt = chipSize.Value * PxToPoint;

                // A badge chip must keep its own padding from consuming its fixed size.
                padding = padding.Cap(chipPt * 0.14f);
            }
            else if (boxWidth.HasValue)
            {
                var boxWidthPt = Math.Clamp(boxWidth.Value * PxToPoint, 40f, MaxPrintWidthPt);
                padding = padding.Cap(boxWidthPt * 0.2f);
            }

            var decorated = background != null || hasBorder || centered || size != null;
            // Keep-together budget: short decorated blocks stay intact (Category A). Blocks
            // of two or more body-text pages (Category C) also stay intact but render as
            // plain flow so their own border runs one page and content continues.
            var keep = decorated &&
                       box.Children.Count >= 2 &&
                       EstimateNodeLines(box) <= SmallKeepBudgetLines;
            var isMonolithCard = decorated &&
                                 box.Children.Count >= 2 &&
                                 EstimateNodeLines(box) > SmallKeepBudgetLines;

            var style = new StringBuilder();

            if (background != null) style.Append("background:").Append(background).Append(';');
            if (hasBorder)
            {
                style.Append("border:").Append(FormatPt(borderWidth)).Append("pt solid ")
                    .Append(borderColor ?? context.Theme.BorderLight).Append(';');
            }
            if (radius > 0) style.Append("border-radius:").Append(FormatPt(radius)).Append("pt;");
            if (decorated)
            {
                style.Append("padding:").Append(PaddingCss(padding)).Append(';');
            }

            if (TryParsePx(size, out var chip) && chip > 0)
            {
                // Icon-chip containers: the declaration is a square icon slot, not a page
                // card. Give it a close fit (content-centered within a compact square) so a
                // row of chips does not stretch into tall gray pills next to text.
                var chipPt = chip * PxToPoint;
                style.Append("width:").Append(FormatPt(chipPt))
                    .Append("pt;min-height:").Append(FormatPt(chipPt))
                    .Append("pt;flex:0 0 auto;max-width:100%;overflow:hidden;");
            }
            else if (iconChip.HasValue && iconChip.Value > 0)
            {
                style.Append("width:").Append(FormatPt(iconChip.Value))
                    .Append("pt;min-height:").Append(FormatPt(iconChip.Value))
                    .Append("pt;flex:0 0 auto;display:inline-flex;align-items:center;justify-content:center;");
            }
            else if (TryParsePx(width, out var w) && w > 0)
            {
                style.Append("width:").Append(FormatPt(Math.Clamp(w * PxToPoint, 40f, MaxPrintWidthPt))).Append("pt;");
            }

            var classes = new StringBuilder("c-box");
            if (centered) classes.Append(" c-center");
            if (centered && size == null && background == null && !hasBorder && IsCompactDiagram(box))
                classes.Append(" c-compact");
            if (keep) classes.Append(" c-keep");
            if (isMonolithCard)
            {
                // Block-level host so it cannot merge into an inline flow, but no keep rule:
                // the card is allowed to split if it starts near a page break.
                classes.Append(" c-monolith");
                style.Append("display:block;");
            }

            builder.Append("<div class=\"").Append(classes).Append("\" style=\"").Append(style).Append('\"');
            if (box.Children.Count == 0)
            {
                builder.Append("></div>");
                return;
            }

            var childGap = SpacingValue(box.GetAttr("gap"), 1.33f);

            builder.Append(">");
            if (childGap > 0.01f)
            {
                builder.Append("<div class=\"c-stack\" style=\"gap:").Append(FormatPt(childGap)).Append("pt\">");
                RenderNodes(builder, box.Children, context, centered);
                builder.Append("</div>");
            }
            else
            {
                RenderNodes(builder, box.Children, context, centered);
            }

            builder.Append("</div>");
        }

        private static void AppendGrid(StringBuilder builder, ContentNode grid, RenderContext context)
        {
            var items = grid.Children.Where(HasRenderableContent).ToList();
            if (items.Count == 0)
            {
                builder.Append("<div class=\"c-flow\">");
                RenderNodes(builder, grid.Children, context, false);
                builder.Append("</div>");
                return;
            }

            var columns = Math.Clamp(
                (int)(ChatGptContentParser.ParseDimension(grid.GetAttr("columns")) ?? 2f),
                1,
                4);

            var gap = SpacingValue(grid.GetAttr("gap"), 2f);
            var centered = IsCentered(grid);
            var gridKeep = EstimateGridLines(items, columns) <= SmallKeepBudgetLines;

            builder.Append("<div class=\"c-grid");
            if (gridKeep) builder.Append(" c-keep");
            builder.Append("\" style=\"grid-template-columns:repeat(")
                .Append(columns)
                .Append(",1fr);gap:").Append(FormatPt(gap)).Append("pt;\">");

            foreach (var item in items)
            {
                builder.Append("<div class=\"c-grid-item\"");
                if (centered) builder.Append(" data-center=\"1\"");
                builder.Append(">");

                // A grid item usually wraps exactly one card: render that card straight into
                // the cell so bordered cards share the row height instead of hugging their text.
                var soleChild = item.Kind == ContentNodeKind.Element &&
                                item.Tag.Equals("grid-item", StringComparison.OrdinalIgnoreCase) &&
                                item.Children.Count == 1
                    ? item.Children[0]
                    : item;

                AppendNode(builder, soleChild, context, centered);
                builder.Append("</div>");
            }

            builder.Append("</div>");
        }

        private static void AppendRow(StringBuilder builder, ContentNode row, RenderContext context)
        {
            var children = row.Children.Where(HasRenderableContent).ToList();
            if (children.Count == 0) return;

            var gap = SpacingValue(row.GetAttr("gap"), 1f);
            var align = (row.GetAttr("align") ?? string.Empty).Trim().ToLowerInvariant();
            var centered = align.Contains("center");
            var topAligned = align.Contains("start") || align.Contains("top");
            var flexed = children.Any(child => FlexValue(child) > 0);

            if (!flexed && !children.Any(IsFixedWidthChild))
            {
                // Nothing declares a horizontal layout: stacking keeps the text readable.
                builder.Append("<div class=\"c-stack\"");
                if (centered) builder.Append(" data-center=\"1\"");
                builder.Append(" style=\"gap:").Append(FormatPt(gap)).Append("pt\">");
                RenderNodes(builder, children, context, centered);
                builder.Append("</div>");
                return;
            }

            var rowBackground = TokenBackgroundValue(row.GetAttr("background"), context.Theme);
            var rowPadding = SpacingValue(row.GetAttr("padding"), 0f);

            var hostStyle = new StringBuilder();
            if (rowBackground != null)
            {
                hostStyle.Append("background:").Append(rowBackground).Append(';');
                var hostKeep = EstimateNodeLines(row) <= SmallKeepBudgetLines;
                builder.Append("<div class=\"");
                if (hostKeep) builder.Append("c-keep ");
                builder.Append("\" style=\"").Append(hostStyle);
                if (rowPadding > 0)
                {
                    builder.Append("padding:").Append(FormatPt(rowPadding)).Append("pt;");
                }
                builder.Append('"').Append('>');
            }

            builder.Append("<div class=\"c-row\" data-stretch=").Append(topAligned ? "\"0\"" : "\"1\"").Append(" style=\"gap:").Append(FormatPt(gap)).Append("pt");
            if (centered) builder.Append(";align-items:center");
            else if (topAligned) builder.Append(";align-items:flex-start");
            builder.Append("\">");

            foreach (var child in children)
            {
                var cellStyle = new StringBuilder();

                var fixedWidth = FixedWidthFor(child);
                if (fixedWidth.HasValue)
                {
                    cellStyle.Append("flex:0 0 ").Append(FormatPt(fixedWidth.Value)).Append("pt;width:")
                        .Append(FormatPt(fixedWidth.Value)).Append("pt;");
                }
                else
                {
                    // flex={n} asks for a share of the row width: side-by-side columns and
                    // split panels all express themselves this way.
                    var weight = Math.Clamp(FlexValue(child), 1, 12);
                    cellStyle.Append("flex:").Append(weight).Append(" 1 0%;min-width:0;");
                }

                builder.Append("<div class=\"c-row-item\" style=\"").Append(cellStyle).Append("\">");
                AppendNode(builder, child, context, centered);
                builder.Append("</div>");
            }

            builder.Append("</div>");

            if (rowBackground != null) builder.Append("</div>");
        }

        private static void AppendNode(StringBuilder builder, ContentNode node, RenderContext context, bool alignCenter)
        {
            switch (node.Kind)
            {
                case ContentNodeKind.CodeBlock:
                    AppendCodeBlock(builder, node.Text, node.Language, context);
                    break;

                case ContentNodeKind.AnswerHint:
                    AppendAnswerHint(builder, node);
                    break;

                case ContentNodeKind.Text:
                case ContentNodeKind.Element when ChatGptContentParser.IsInlineComponentTag(node.Tag):
                    RenderNodes(builder, new List<ContentNode> { node }, context, alignCenter);
                    break;

                default:
                    AppendElement(builder, node, context);
                    break;
            }
        }

        // ---------------------------------------------------------------- images

        private static void AppendImage(StringBuilder builder, ContentNode image, RenderContext context)
        {
            var url = image.GetAttr("src");
            var caption = image.GetAttr("query") ?? image.GetAttr("alt");

            if (context.TryGetImageBytes(url, out var bytes))
            {
                var dataUri = BuildDataUri(bytes);

                var widthStyle = ResolveImageWidthCss(image);

                builder.Append("<figure class=\"c-img c-keep\">");
                builder.Append("<img src=\"").Append(EscapeAttr(dataUri)).Append("\" alt=\"")
                    .Append(EscapeAttr(WebUtility.HtmlDecode(caption ?? string.Empty)))
                    .Append("\" style=\"").Append(widthStyle).Append("\" loading=\"eager\">");

                if (!string.IsNullOrWhiteSpace(caption))
                {
                    builder.Append("<figcaption>").Append(Escape(WebUtility.HtmlDecode(caption))).Append("</figcaption>");
                }

                builder.Append("</figure>");
                return;
            }

            var hasSource = !string.IsNullOrWhiteSpace(url);

            if (hasSource)
            {
                context.LogWarning?.Invoke(
                    $"Image not embedded in PDF (source unavailable): {PdfImageFetcher.DescribeForLog(url!)}");
                context.RecordImageFailure(ImageFailureCategory.SourceUnavailable);
            }
            else
            {
                // A query-declared illustration slot with no resolved asset. Rendering the
                // query text as-if-it-were-an-image is forbidden; the content that used the
                // image remains in the surrounding message, so the placeholder is a small,
                // neutral note instead of a large error box.
                context.LogWarning?.Invoke(
                    $"No image asset resolved for query reference: {PdfImageFetcher.DescribeForLog(caption ?? "unknown")}");
                context.RecordImageFailure(ImageFailureCategory.QueryWithoutAsset);
            }

            context.RecordImageFallback();

            builder.Append("<div class=\"c-img-fallback c-keep\">");
            builder.Append("<div class=\"c-img-fallback-box c-img-fallback-notebox\"><span class=\"c-icon\" style=\"color:#71717A\">")
                .Append(PrintIcons.Svg("image", 9f)).Append("</span>&nbsp;");
            if (hasSource)
            {
                // A real URL existed but the asset could not be embedded. Naming the
                // reference keeps the failure legible (and is never a substituted image).
                builder.Append(" Image unavailable");
                if (!string.IsNullOrWhiteSpace(caption))
                {
                    builder.Append(" — ").Append(Escape(WebUtility.HtmlDecode(caption)));
                }
                builder.Append('.');
            }
            else
            {
                builder.Append(" (Illustration not available in the shared conversation.)");
            }
            builder.Append("</div></div>");
        }

        /// <summary>
        /// Width declaration for a resolved image. <c>width="100%"</c> or unset fills the
        /// printable width; both constraints keep the image inside the printed page.
        /// </summary>
        private static string ResolveImageWidthCss(ContentNode image)
        {
            var maxWidth = image.GetAttr("maxWidth");
            if (TryParsePx(maxWidth, out var small) && small > 0)
            {
                return $"width:{FormatPt(Math.Clamp(small * PxToPoint, 40f, MaxPrintWidthPt))}pt;height:auto;";
            }

            var width = image.GetAttr("width");
            if (TryParsePx(width, out var explicitWidth) && explicitWidth > 0)
            {
                var requested = Math.Clamp(explicitWidth * PxToPoint, 40f, MaxPrintWidthPt);
                return $"width:{FormatPt(requested)}pt;height:auto;";
            }

            return $"width:{FormatPt(MaxPrintWidthPt)}pt;height:auto;max-height:{FormatPt(MaxImageHeightPt)}pt;object-fit:contain;";
        }

        private static void AppendStandaloneImage(StringBuilder builder, string chunk, RenderContext context)
        {
            if (!IsStandaloneImage(chunk)) return;

            var match = StandaloneImageRegex.Match(chunk.Trim());
            var alt = match.Groups[1].Value;
            var url = WebUtility.HtmlDecode(match.Groups[2].Value);

            var synthetic = new ContentNode
            {
                Kind = ContentNodeKind.Element,
                Tag = "AsyncImage",
                Attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["src"] = url,
                    ["alt"] = alt
                }
            };

            AppendImage(builder, synthetic, context);
        }

        private static string BuildDataUri(byte[] bytes)
        {
            var mime = DetectImageMime(bytes);
            return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
        }

        private static string DetectImageMime(byte[] bytes)
        {
            if (bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            {
                return "image/png";
            }

            if (bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8)
            {
                return "image/jpeg";
            }

            if (bytes.Length is 6 && bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46)
            {
                return "image/gif";
            }

            if (bytes.Length > 12 &&
                bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
                bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
            {
                return "image/webp";
            }

            if (bytes.Length > 5 &&
                bytes[0] == 0x3C && // '<'
                bytes[1] == 0x73 && // 's'
                bytes[2] == 0x76 && // 'v'
                bytes[3] == 0x67)
            {
                return "image/svg+xml";
            }

            return "image/png";
        }

        // ---------------------------------------------------------------- simple elements

        private static void AppendCodeBlock(StringBuilder builder, string code, string? language, RenderContext context)
        {
            // A Mermaid fence is a diagram, not a listing: print the rendered SVG (or its
            // labelled source when rendering was not possible), never both.
            if (MermaidSupport.IsMermaidLanguage(language))
            {
                AppendMermaidDiagram(builder, code, context);
                return;
            }

            AppendPlainCodeBlock(builder, code, language);
        }

        private static void AppendPlainCodeBlock(StringBuilder builder, string? code, string? language)
        {
            var langLabel = string.IsNullOrWhiteSpace(language) ? "text" : language.Trim().ToLowerInvariant();

            var normalized = (code ?? string.Empty).Replace("\r\n", "\n").Replace('\t', "    "[0]);
            var lines = normalized.Split('\n');

            // Trailing blank lines would only add empty gutter rows to the block.
            var lastContentLine = lines.Length;
            while (lastContentLine > 1 && string.IsNullOrWhiteSpace(lines[lastContentLine - 1]))
            {
                lastContentLine--;
            }

            if (lastContentLine != lines.Length)
            {
                lines = lines[..lastContentLine];
            }

            var lineCount = lines.Length;

            // Short listings stay intact; tall ones split between lines (each row keeps its
            // own gutter and highlight) so a long code block never traps a page of space.
            // First 10 lines ride with the current page even when a longer block has to
            // split past it (the row-level keep rule keeps each printed line intact).
            var codeClass = lineCount <= 10 ? "c-code c-code-sm c-keep"
                : lineCount < 30 ? "c-code c-code-long"
                : "c-code";

            builder.Append("<div class=\"").Append(codeClass).Append("\">");
            builder.Append("<div class=\"c-code-head\">");
            builder.Append("<span class=\"c-code-dot\"></span>");
            builder.Append("<span class=\"c-code-lang\">").Append(Escape(langLabel)).Append("</span>");
            builder.Append("<span class=\"c-code-lines\">").Append(lineCount == 1 ? "1 line" : $"{lineCount} lines").Append("</span>");
            builder.Append("</div>");
            builder.Append("<div class=\"c-code-body\">");

            foreach (var (line, index) in lines.Select((l, i) => (l, i)))
            {
                var display = line.Length == 0 ? "&nbsp;" : CodeHighlighter.HighlightToHtml(line, langLabel);

                builder.Append("<div class=\"c-code-line\">");
                builder.Append("<span class=\"c-code-lineno\">").Append(index + 1).Append("</span>");
                builder.Append("<span class=\"c-code-text\">").Append(display).Append("</span>");
                builder.Append("</div>");
            }

            builder.Append("</div>");
            builder.Append("</div>");
        }

        /// <summary>
        /// Prints one Mermaid block. A successfully rendered diagram becomes an inline SVG
        /// figure at its exact position in the message, sized to the printable page. If the
        /// renderer had no result or failed, the complete source is printed as a labelled
        /// mermaid code block with a visible note explaining the fallback: nothing is dropped.
        /// </summary>
        private static void AppendMermaidDiagram(StringBuilder builder, string code, RenderContext context)
        {
            var source = (code ?? string.Empty).Trim();
            context.RecordMermaidDetected();

            if (context.TryGetMermaidResult(source, out var result) && result.Success)
            {
                var svg = MermaidSvgSanitizer.PrepareForPrint(result.Svg);
                if (svg.Length > 0)
                {
                    var layout = MermaidSupport.ComputeLayout(result.WidthPt, result.HeightPt);
                    context.RecordMermaidEmbedded();

                    if (layout.Degraded)
                    {
                        context.LogWarning?.Invoke(
                            $"Mermaid diagram scaled to {layout.Scale:P0} to fit the printable page; labels may be small.");
                    }

                    builder.Append("<figure class=\"c-mermaid");
                    if (layout.Landscape) builder.Append(" c-mermaid-wide");
                    else if (layout.DedicatedPage) builder.Append(" c-mermaid-page");
                    builder.Append("\" style=\"width:").Append(FormatPt(layout.WidthPt)).Append("pt;\">");
                    builder.Append(svg);
                    builder.Append("</figure>");
                    return;
                }
            }

            var reason = context.TryGetMermaidResult(source, out var failed) && !failed.Success
                ? failed.Error
                : "the diagram renderer was not available";

            context.RecordMermaidFallback(failed: true);
            // The document gets a short statement; the full parse detail stays in the log.
            context.LogWarning?.Invoke($"Mermaid diagram printed as source: {reason}");

            builder.Append("<div class=\"c-mermaid-note\">");
            builder.Append("<b>Mermaid diagram.</b> The visual diagram could not be rendered (");
            builder.Append(Escape(SummarizeDiagramError(reason)));
            builder.Append("). The full diagram source is printed below.");
            builder.Append("</div>");

            AppendPlainCodeBlock(builder, code, "mermaid");
        }

        /// <summary>
        /// A one-line, printable version of a rendering failure. Mermaid's parse errors carry
        /// multi-line token lists; those belong in the diagnostic log, not in the PDF.
        /// </summary>
        private static string SummarizeDiagramError(string? reason)
        {
            if (string.IsNullOrWhiteSpace(reason)) return "unknown error";

            var line = reason.Replace("\r", " ").Split('\n')[0].Trim();
            if (line.Length > 120) line = line[..117].TrimEnd() + "...";
            return line;
        }

        private static void AppendAnswerHint(StringBuilder builder, ContentNode hint)
        {
            if (string.IsNullOrWhiteSpace(hint.AnswerValue)) return;

            var value = hint.AnswerValue.Trim();
            var label = value.Length == 1 ? value.ToUpperInvariant() : value;

            builder.Append("<div class=\"c-answer c-keep\">Correct answer: ").Append(Escape(label)).Append("</div>");
        }

        private static void AppendRadio(StringBuilder builder, ContentNode radio, RenderContext context)
        {
            var value = radio.GetAttr("value");
            var label = InlineText(radio);

            // Options are frequently labelled with their own letter (<radio value="A">A. ...</radio>).
            // Printing the value as well produced "A. A. Hello, Satya!".
            if (StartsWithOptionLetter(label, value))
            {
                label = label.TrimStart()[2..].TrimStart();
            }

            builder.Append("<div class=\"c-radio\">");
            builder.Append("<span class=\"c-radio-mark\">\u25CB</span>");
            builder.Append("<span class=\"c-radio-label\">");

            if (!string.IsNullOrWhiteSpace(value))
            {
                builder.Append("<b class=\"c-radio-value\">").Append(Escape(value.Trim().ToUpperInvariant()))
                    .Append(".&nbsp;</b>");
            }

            AppendInlineItems(builder, ChatGptContentParser.ParseInlineItems(label), context);
            builder.Append("</span>");
            builder.Append("</div>");
        }

        private static void AppendButton(StringBuilder builder, ContentNode button)
        {
            var label = InlineText(button);
            if (string.IsNullOrWhiteSpace(label)) return;

            builder.Append("<div class=\"c-buttonwrap\"><span class=\"c-button\">").Append(Escape(label)).Append("</span></div>");
        }

        private static void AppendTitle(StringBuilder builder, ContentNode title, RenderContext context)
        {
            var text = InlineText(title);
            if (string.IsNullOrWhiteSpace(text)) return;

            var size = ScaledSize(title.GetAttr("size"), 12.5f);
            var color = TokenColor(title.GetAttr("color"), context, context.Theme.TextPrimary);

            builder.Append("<div class=\"c-title\" style=\"font-size:").Append(FormatPt(size))
                .Append("pt;color:").Append(color).Append("\">")
                .Append(Escape(text))
                .Append("</div>");
        }

        private static void AppendStyledText(StringBuilder builder, ContentNode textNode, RenderContext context)
        {
            var items = InlineItemsFromNode(textNode);
            if (items.Count == 0) return;

            var size = ScaledSize(textNode.GetAttr("size"), 10.4f);
            var color = TokenColor(textNode.GetAttr("color"), context, context.Theme.TextSecondary);
            var emphasised = IsEmphasised(textNode.GetAttr("weight"));

            var centered = (textNode.GetAttr("textAlign") ?? string.Empty)
                .Trim().ToLowerInvariant().Contains("center");

            builder.Append("<p class=\"cf-p")
                .Append(centered ? " cf-center" : string.Empty)
                .Append("\" style=\"font-size:").Append(FormatPt(size))
                .Append("pt;color:").Append(color).Append("\">");

            AppendInlineRun(builder, items, context, emphasised);
            builder.Append("</p>");
        }

        // ---------------------------------------------------------------- inline flow

        private static void AppendInlineRun(
            StringBuilder builder,
            IReadOnlyList<InlineItem> items,
            RenderContext context,
            bool forceBold = false)
        {
            foreach (var run in ChatGptContentParser.ResolveEmphasis(items))
            {
                AppendInlineItem(builder, run.Item, context, run.Bold || forceBold);
            }
        }

        private static void AppendInlineItems(
            StringBuilder builder,
            IReadOnlyList<InlineItem> items,
            RenderContext context)
        {
            foreach (var item in items)
            {
                AppendInlineItem(builder, item, context, bold: false);
            }
        }

        private static void AppendInlineItem(
            StringBuilder builder,
            InlineItem item,
            RenderContext context,
            bool bold)
        {
            AppendInlineItem(builder, item, context, bold, inheritSize: null, inheritColor: null, inheritBold: false);
        }

        private static void AppendInlineItem(
            StringBuilder builder,
            InlineItem item,
            RenderContext context,
            bool bold,
            float? inheritSize,
            string? inheritColor,
            bool inheritBold)
        {
            if (item.Markdown != null)
            {
                AppendMarkdownInline(builder, item.Markdown, context, bold);
                return;
            }

            // Wrapper components (<text>, <title>) can hold other components. Expanding them
            // keeps their markup out of the text flow while preserving the wrapper's styling.
            var nested = ChatGptContentParser.ExpandNestedComponents(item);
            if (nested.Count != 1 || !ReferenceEquals(nested[0], item))
            {
                var isTitle = item.Component == InlineComponentKind.Title;
                var wrapperSize = ScaledSize(item.GetAttr("size"), isTitle ? 12.5f : 10.4f);
                var wrapperColor = TokenColor(item.GetAttr("color"), context, context.Theme.TextSecondary);
                var wrapperBold = isTitle || IsEmphasised(item.GetAttr("weight"));

                foreach (var child in nested)
                {
                    AppendInlineItem(builder, child, context, bold, wrapperSize, wrapperColor, wrapperBold);
                }

                return;
            }

            var emphasized = bold || inheritBold;

            switch (item.Component)
            {
                case InlineComponentKind.Entity:
                {
                    var value = item.GetAttr("value") ?? item.Text;
                    if (string.IsNullOrWhiteSpace(value)) return;

                    var style = $"font-weight:600;color:{context.Theme.TextPrimary};";
                    builder.Append("<span style=\"").Append(style).Append('"').Append('>');
                    AppendMarkdownInline(builder, value, context, emphasized);
                    builder.Append("</span>");

                    var disambiguation = item.GetAttr("disambig");
                    if (!string.IsNullOrWhiteSpace(disambiguation))
                    {
                        builder.Append("<span class=\"cf-muted\" style=\"font-size:9pt\"> (")
                            .Append(Escape(disambiguation))
                            .Append(")</span>");
                    }

                    break;
                }

                case InlineComponentKind.Link:
                {
                    var url = item.GetAttr("url") ?? string.Empty;
                    var label = item.GetAttr("title");
                    if (string.IsNullOrWhiteSpace(label)) label = url;
                    if (string.IsNullOrWhiteSpace(label)) return;

                    var normalized = NormalizeLinkUrl(url);
                    builder.Append("<span class=\"cf-link\">");

                    if (normalized != null)
                    {
                        builder.Append("<a href=\"").Append(EscapeAttr(normalized))
                            .Append("\" style=\"color:").Append(context.Theme.PrimaryDark);
                    }
                    else
                    {
                        builder.Append("<span style=\"color:").Append(context.Theme.PrimaryDark);
                    }

                    builder.Append(";font-size:9.5pt");
                    if (emphasized) builder.Append(";font-weight:600");
                    builder.Append("\">");

                    var labelBuilder = new StringBuilder();
                    RenderInlineSpans(labelBuilder, label!, context);
                    builder.Append(labelBuilder.ToString());

                    builder.Append("</a>");
                    builder.Append("</span>");

                    break;
                }

                case InlineComponentKind.Badge:
                {
                    var label = string.IsNullOrWhiteSpace(item.Text) ? item.GetAttr("label") : item.Text;
                    if (string.IsNullOrWhiteSpace(label)) return;

                    builder.Append("<span class=\"c-badge\" style=\"background:")
                        .Append(TokenBackground(item.GetAttr("color"), context.Theme))
                        .Append(";color:")
                        .Append(TokenColor(item.GetAttr("color"), context, context.Theme.TextPrimary))
                        .Append("\">")
                        .Append(Escape(label!.Trim()))
                        .Append("</span>");

                    break;
                }

                case InlineComponentKind.Icon:
                {
                    var size = ScaledSize(item.GetAttr("size"), 11f);

                    builder.Append("<span class=\"c-icon\" style=\"color:")
                        .Append(TokenColor(item.GetAttr("color"), context))
                        .Append("\">")
                        .Append(PrintIcons.Svg(item.GetAttr("name"), size))
                        .Append("</span>");

                    break;
                }

                case InlineComponentKind.Title:
                {
                    if (string.IsNullOrWhiteSpace(item.Text)) return;

                    var size = inheritSize ?? ScaledSize(item.GetAttr("size"), 12.5f);
                    var color = inheritColor ?? TokenColor(item.GetAttr("color"), context, context.Theme.TextPrimary);

                    builder.Append("<span style=\"font-weight:600;font-size:").Append(FormatPt(size))
                        .Append("pt;color:").Append(color).Append("\">");
                    AppendMarkdownInline(builder, item.Text, context, emphasized);
                    builder.Append("</span>");

                    break;
                }

                case InlineComponentKind.Checkbox:
                {
                    AppendCheckboxItem(builder, item, context);
                    break;
                }

                case InlineComponentKind.Citation:
                {
                    // A citation marker is decorative in print: the sources themselves live
                    // outside the conversation. A restrained superscript marker preserves the
                    // meaning without printing serialized component syntax.
                    builder.Append("<sup class=\"c-cite\" title=\"cited source\">");
                    builder.Append(PrintIcons.Svg("link", 7.5f));
                    builder.Append("</sup>");
                    break;
                }

                default:
                {
                    if (string.IsNullOrWhiteSpace(item.Text)) return;

                    var size = inheritSize ?? ScaledSize(item.GetAttr("size"), 10.4f);
                    var color = inheritColor ?? TokenColor(item.GetAttr("color"), context);
                    var wrapped = emphasized || IsEmphasised(item.GetAttr("weight"));

                    builder.Append("<span class=\"cf-textwrap\"");
                    if (wrapped) builder.Append(" style=\"font-weight:600\"");
                    builder.Append('>');
                    AppendMarkdownInline(builder, item.Text, context, wrapped);
                    builder.Append("</span>");

                    break;
                }
            }
        }

        /// <summary>
        /// Draws an interactive checkbox as a static, printable control: a bordered square
        /// when unchecked, a filled tick square when checked, plus its label. Component
        /// properties (key, onChange, disabled, ...) never appear as text.
        /// </summary>
        private static void AppendCheckboxItem(StringBuilder builder, InlineItem item, RenderContext context)
        {
            // The serialized JSX prefers defaultChecked (the static initial state); a bare
            // checked= attribute is usually a live JS expression, not a printable state.
            var isChecked = IsTruthyCheckboxAttribute(
                item.GetAttr("checkedValue") ?? item.GetAttr("defaultChecked"));
            var strike = IsTruthyCheckboxAttribute(item.GetAttr("lineThrough") ?? item.GetAttr("line-through"));

            var label = item.Text;

            // A checkbox whose state is a JS expression (features.includes(...) etc.) carries no
            // printable label and no static default state: skip it entirely rather than
            // printing a bare box plus stray expression fragments.
            var boundState = item.GetAttr("checked");
            if (string.IsNullOrWhiteSpace(label) && !isChecked && boundState != null)
            {
                return;
            }

            builder.Append("<span class=\"c-checkbox\">");
            builder.Append("<span class=\"c-checkbox-box c-icon\" style=\"color:");
            builder.Append(isChecked ? context.Theme.AccentPrimary : context.Theme.TextMuted);
            builder.Append("\">");
            builder.Append(PrintIcons.Svg(isChecked ? "checkbox-checked" : "checkbox-empty", 10f));
            builder.Append("</span>");
            builder.Append("<span class=\"c-checkbox-label");
            if (strike) builder.Append(" c-strike");
            builder.Append("\">");
            if (!string.IsNullOrWhiteSpace(label))
            {
                AppendMarkdownInline(builder, label, context, bold: false);
            }
            builder.Append("</span>");
            builder.Append("</span>");
        }


        private static bool IsTruthyCheckboxAttribute(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;

            var text = value.Trim().Trim('{', '}', '"', '\'').Trim();
            return text is "true" or "1" or "True" or "yes";
        }

        private static void AppendMarkdownInline(
            StringBuilder builder,
            string markdown,
            RenderContext context,
            bool bold)
        {
            var inner = new StringBuilder();
            RenderInlineSpans(inner, markdown, context);
            var html = inner.ToString();

            if (bold && html.Length > 0)
            {
                builder.Append("<b>").Append(html).Append("</b>");
            }
            else
            {
                builder.Append(html);
            }
        }

        /// <summary>
        /// Emits one markdown text run as escaped HTML: emphasis, strikethrough, inline code
        /// and links produce their styled elements; everything else is escaped text. Markup
        /// that spans printed lines never leaks: by the time anything is escaped here the
        /// component parser has already separated real components from literal text.
        /// </summary>
        private static void RenderInlineSpans(
            StringBuilder builder,
            string text,
            RenderContext context,
            bool allowEmphasis = true)
        {
            var normalized = NormalizeInlineWhitespace(text);
            var parts = InlineTokenRegex.Split(normalized);
            var cursor = 0;

            string Append(string value)
            {
                var escaped = EscapeBodyText(context, value);
                builder.Append(escaped);
                return escaped;
            }

            foreach (var part in parts)
            {
                if (string.IsNullOrEmpty(part)) continue;

                var start = normalized.IndexOf(part, cursor, StringComparison.Ordinal);
                if (start < 0) start = cursor;
                cursor = start + part.Length;

                var before = start > 0 ? normalized[start - 1] : '\0';
                var after = cursor < normalized.Length ? normalized[cursor] : '\0';

                if (part.StartsWith("***") && part.EndsWith("***") && part.Length > 6)
                {
                    if (!allowEmphasis) { Append(part.Substring(3, part.Length - 6)); }
                    else AppendBoldItalic(builder, part.Substring(3, part.Length - 6), context);
                }
                else if (part.StartsWith("**") && part.EndsWith("**") && part.Length > 4)
                {
                    if (!allowEmphasis)
                    {
                        Append(part.Substring(2, part.Length - 4));
                    }
                    else
                    {
                        builder.Append("<b style=\"color:").Append(context.Theme.TextPrimary).Append("\">");
                        // Emphasis may contain inline code and links; only further emphasis
                        // markers are treated as text so they never print literally.
                        RenderInlineSpans(builder, part.Substring(2, part.Length - 4), context, allowEmphasis: false);
                        builder.Append("</b>");
                    }
                }
                else if (part.StartsWith("~~") && part.EndsWith("~~") && part.Length > 4)
                {
                    if (!allowEmphasis) { Append(part.Substring(2, part.Length - 4)); }
                    else
                    {
                        builder.Append("<span class=\"cf-strike\">");
                        RenderInlineSpans(builder, part.Substring(2, part.Length - 4), context, allowEmphasis: false);
                        builder.Append("</span>");
                    }
                }
                else if (part.StartsWith("*") && part.EndsWith("*") && part.Length > 2)
                {
                    if (!allowEmphasis) { Append(part.Substring(1, part.Length - 2)); }
                    else
                    {
                        builder.Append("<i>");
                        RenderInlineSpans(builder, part.Substring(1, part.Length - 2), context, allowEmphasis: false);
                        builder.Append("</i>");
                    }
                }
                else if (part.StartsWith("`") && part.EndsWith("`") && part.Length > 2)
                {
                    var inner = part.Substring(1, part.Length - 2);

                    // The tinted background needs breathing room, but only where the code is
                    // pressed against a word.
                    var leading = NeedsInlineCodeGap(before) ? " " : string.Empty;
                    var trailing = NeedsInlineCodeGap(after) ? " " : string.Empty;

                    builder.Append("<code class=\"cf-code-inline\">")
                        .Append(Escape($"{leading}{inner}{trailing}"))
                        .Append("</code>");
                }
                else if (part.StartsWith("![") && part.Contains("](") && part.EndsWith(")"))
                {
                    // Inline images cannot be embedded mid-sentence: keep the caption text.
                    var imageMatch = ImageTokenRegex.Match(part);
                    if (imageMatch.Success)
                    {
                        var alt = imageMatch.Groups[1].Value;
                        builder.Append("<i class=\"cf-muted\">");
                        Append(string.IsNullOrWhiteSpace(alt) ? "image" : alt);
                        builder.Append("</i>");
                    }
                    else
                    {
                        Append(part);
                    }
                }
                else if (part.StartsWith("[") && part.Contains("](") && part.EndsWith(")"))
                {
                    var linkMatch = LinkTokenRegex.Match(part);
                    if (linkMatch.Success)
                    {
                        var label = linkMatch.Groups[1].Value;
                        var url = NormalizeLinkUrl(linkMatch.Groups[2].Value);

                        if (url != null)
                        {
                            builder.Append("<a href=\"").Append(EscapeAttr(url)).Append("\" class=\"cf-mdlink\">");
                            Append(label);
                            builder.Append("</a>");
                        }
                        else
                        {
                            builder.Append("<span class=\"cf-mdlink\">");
                            Append(label);
                            builder.Append("</span>");
                        }
                    }
                    else
                    {
                        Append(part);
                    }
                }
                else
                {
                    Append(part);
                }
            }
        }

        private static void AppendBoldItalic(StringBuilder builder, string inner, RenderContext context)
        {
            builder.Append("<b><i>");
            RenderInlineSpans(builder, inner, context, allowEmphasis: false);
            builder.Append("</i></b>");
        }

        // ---------------------------------------------------------------- markdown blocks

        private static void RenderMarkdownBlocks(StringBuilder builder, string markdown, RenderContext context)
        {
            foreach (var block in SplitIntoBlocks(markdown))
            {
                switch (block.Type)
                {
                    case MarkdownBlockType.Paragraph:
                        builder.Append("<p class=\"cf-p\">");
                        RenderInlineSpans(builder, block.Content, context);
                        builder.Append("</p>");
                        break;

                    case MarkdownBlockType.Heading:
                        AppendHeading(builder, block.Content, block.HeadingLevel, context);
                        break;

                    case MarkdownBlockType.CodeBlock:
                        AppendCodeBlock(builder, block.Content, block.Language, context);
                        break;

                    case MarkdownBlockType.Blockquote:
                        builder.Append("<blockquote class=\"c-quote\">");
                        RenderInlineSpans(builder, block.Content, context);
                        builder.Append("</blockquote>");
                        break;

                    case MarkdownBlockType.ListItem:
                        AppendListItem(builder, block, context);
                        break;

                    case MarkdownBlockType.Table:
                        AppendTable(builder, block, context);
                        break;

                    case MarkdownBlockType.HorizontalRule:
                        builder.Append("<hr class=\"c-hr\">");
                        break;
                }
            }
        }

        private static void AppendHeading(StringBuilder builder, string text, int level, RenderContext context)
        {
            // Headings go through the inline renderer so `code`, **bold** and links keep their
            // formatting inside a title. Escaping the raw text left visible backticks in headings
            // such as "What is a `.csproj` File?".
            if (level == 1)
            {
                // H1: large title with a short accent bar underneath
                builder.Append("<div class=\"c-h1 c-keephead\">");
                RenderInlineSpans(builder, text, context);
                builder.Append("<div class=\"c-h1-bar\"></div></div>");
                return;
            }

            if (level == 2)
            {
                // H2: accent left rule
                builder.Append("<div class=\"c-h2 c-keephead\">");
                RenderInlineSpans(builder, text, context);
                builder.Append("</div>");
                return;
            }

            // H3+
            builder.Append("<div class=\"c-h3 c-keephead\">");
            RenderInlineSpans(builder, text, context);
            builder.Append("</div>");
        }

        private static void AppendListItem(StringBuilder builder, MarkdownBlock block, RenderContext context)
        {
            var prefix = block.ListPrefix;
            var isCheckbox = prefix is "\u2713" or "\u25CB";
            var markerColor = prefix is "\u2713" or "\u2022" or "-" or "*"
                ? context.Theme.AccentPrimary
                : context.Theme.PrimaryDark;
            if (prefix == "\u25CB") markerColor = context.Theme.TextMuted;

            builder.Append("<div class=\"c-listitem\" style=\"padding-left:")
                .Append(Math.Max(block.IndentLevel, 0) * 14).Append("pt\">");
            builder.Append("<span class=\"c-listmark\" style=\"color:").Append(markerColor)
                .Append(";font-size:").Append(FormatPt(isCheckbox ? 10f : prefix.Length > 1 ? 9.5f : 11f))
                .Append("pt\">").Append(Escape(prefix)).Append("</span>");
            builder.Append("<span class=\"c-listtext\">");
            RenderInlineSpans(builder, block.Content, context);
            builder.Append("</span>");
            builder.Append("</div>");
        }

        private static void AppendTable(StringBuilder builder, MarkdownBlock block, RenderContext context)
        {
            var columnCount = block.TableHeaders.Count;
            if (columnCount == 0) return;

            // A long table fragments with a repeating header row instead of hoisting
            // itself onto a fresh page and trapping the remaining space of the current one.
            var estimatedLines = 0f;
            if (block.TableRows.Count > 0)
            {
                estimatedLines = block.TableRows.Count *
                    (block.TableRows.Max(r => r.Sum(c => (c ?? string.Empty).Length) / 60f) + 1f);
            }
            builder.Append("<table class=\"c-table");
            if (estimatedLines <= 12f) builder.Append(" c-keep");
            builder.Append("\">");
            builder.Append("<thead><tr>");

            foreach (var cell in block.TableHeaders)
            {
                builder.Append("<th>");
                RenderInlineSpans(builder, cell, context);
                builder.Append("</th>");
            }

            builder.Append("</tr></thead>");
            builder.Append("<tbody>");

            for (var rowIndex = 0; rowIndex < block.TableRows.Count; rowIndex++)
            {
                // Inline component tags inside table cells (<Entity>, <Cite>, <icon>, ...)
                // resolve to their printable text instead of leaking raw serialized markup
                // into the printed cell.
                var row = block.TableRows[rowIndex]
                    .Select(cell => InlineTagTextStripper.StripToPrintableText(cell ?? string.Empty))
                    .ToList();
                var stripe = rowIndex % 2 == 1;

                builder.Append(stripe ? "<tr class=\"c-stripe\">" : "<tr>");

                for (var columnIndex = 0; columnIndex < columnCount; columnIndex++)
                {
                    var cell = columnIndex < row.Count ? row[columnIndex] : string.Empty;
                    builder.Append(columnIndex == 0 ? "<td class=\"c-first\">" : "<td>");
                    if (string.IsNullOrWhiteSpace(cell))
                    {
                        builder.Append("&nbsp;");
                    }
                    else
                    {
                        RenderInlineSpans(builder, cell, context);
                    }

                    builder.Append("</td>");
                }

                builder.Append("</tr>");
            }

            builder.Append("</tbody></table>");
        }

        // ---------------------------------------------------------------- markdown splitting

        private static List<MarkdownBlock> SplitIntoBlocks(string markdown)
        {
            var blocks = new List<MarkdownBlock>();
            var lines = markdown.Replace("\r\n", "\n").Split('\n');
            int i = 0;

            while (i < lines.Length)
            {
                var line = lines[i];
                var trimmed = line.Trim();

                if (string.IsNullOrWhiteSpace(trimmed))
                {
                    i++;
                    continue;
                }

                // 1. Code block
                if (trimmed.StartsWith("```"))
                {
                    var lang = trimmed.Substring(3).Trim();
                    var codeLines = new List<string>();
                    i++;

                    while (i < lines.Length && !lines[i].Trim().StartsWith("```"))
                    {
                        codeLines.Add(lines[i]);
                        i++;
                    }

                    if (i < lines.Length) i++; // skip closing ```

                    blocks.Add(new MarkdownBlock
                    {
                        Type = MarkdownBlockType.CodeBlock,
                        Content = string.Join("\n", codeLines),
                        Language = lang
                    });
                    continue;
                }

                // 2. Heading
                if (trimmed.StartsWith('#'))
                {
                    int level = 0;
                    while (level < trimmed.Length && trimmed[level] == '#') level++;

                    var content = trimmed.Substring(level).Trim();
                    blocks.Add(new MarkdownBlock
                    {
                        Type = MarkdownBlockType.Heading,
                        Content = content,
                        HeadingLevel = Math.Min(level, 3)
                    });
                    i++;
                    continue;
                }

                // 3. Horizontal rule
                if (trimmed is "---" or "***" or "___")
                {
                    blocks.Add(new MarkdownBlock { Type = MarkdownBlockType.HorizontalRule });
                    i++;
                    continue;
                }

                // 4. Blockquote
                if (trimmed.StartsWith('>'))
                {
                    var quoteLines = new List<string>();
                    while (i < lines.Length && lines[i].Trim().StartsWith('>'))
                    {
                        quoteLines.Add(lines[i].Trim().TrimStart('>').Trim());
                        i++;
                    }

                    blocks.Add(new MarkdownBlock
                    {
                        Type = MarkdownBlockType.Blockquote,
                        Content = string.Join(" ", quoteLines)
                    });
                    continue;
                }

                // 5. List items
                var listMatch = Regex.Match(trimmed, @"^(\*|-|\+|\d+\.)\s+(.+)$");
                if (listMatch.Success)
                {
                    var rawPrefix = listMatch.Groups[1].Value;
                    var itemPrefix = rawPrefix.EndsWith('.') ? rawPrefix : "\u2022";
                    var itemContent = listMatch.Groups[2].Value;

                    // Task list checkboxes: [ ] / [x]
                    var taskMatch = Regex.Match(itemContent, @"^\[([ xX])\]\s+(.*)$");
                    if (taskMatch.Success)
                    {
                        itemPrefix = taskMatch.Groups[1].Value == " " ? "\u25CB" : "\u2713";
                        itemContent = taskMatch.Groups[2].Value;
                    }

                    var leadingWhitespace = line.Length - line.TrimStart().Length;
                    var indentLevel = leadingWhitespace switch
                    {
                        >= 8 => 3,
                        >= 4 => 2,
                        >= 2 => 1,
                        _ => 0
                    };

                    blocks.Add(new MarkdownBlock
                    {
                        Type = MarkdownBlockType.ListItem,
                        Content = itemContent,
                        ListPrefix = itemPrefix,
                        IndentLevel = indentLevel
                    });
                    i++;
                    continue;
                }

                // 6. Tables
                if (i + 1 < lines.Length && IsTableSeparator(lines[i + 1]))
                {
                    var headers = ParseTableRow(line);
                    var rows = new List<List<string>>();
                    i += 2;

                    while (i < lines.Length && IsTableRow(lines[i]))
                    {
                        rows.Add(ParseTableRow(lines[i]));
                        i++;
                    }

                    if (headers.Count > 0)
                    {
                        blocks.Add(new MarkdownBlock
                        {
                            Type = MarkdownBlockType.Table,
                            TableHeaders = headers,
                            TableRows = rows
                        });
                        continue;
                    }
                }

                // 7. Regular paragraph
                var paraLines = new List<string> { line.Trim() };
                i++;

                while (i < lines.Length &&
                       !string.IsNullOrWhiteSpace(lines[i]) &&
                       !lines[i].Trim().StartsWith("```") &&
                       !lines[i].Trim().StartsWith('#') &&
                       !lines[i].Trim().StartsWith('>') &&
                       !lines[i].Trim().StartsWith("---") &&
                       !(i + 1 < lines.Length && IsTableSeparator(lines[i + 1])) &&
                       !Regex.IsMatch(lines[i].Trim(), @"^(\*|-|\+|\d+\.)\s+"))
                {
                    paraLines.Add(lines[i].Trim());
                    i++;
                }

                blocks.Add(new MarkdownBlock
                {
                    Type = MarkdownBlockType.Paragraph,
                    Content = string.Join(" ", paraLines)
                });
            }

            return blocks;
        }

        private static bool IsTableSeparator(string line)
        {
            if (!IsTableRow(line)) return false;

            return ParseTableRow(line).All(cell => Regex.IsMatch(cell.Trim(), @"^:?-{3,}:?$"));
        }

        private static bool IsTableRow(string line)
        {
            return line.Contains('|') && ParseTableRow(line).Count >= 2;
        }

        private static List<string> ParseTableRow(string line)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith('|')) trimmed = trimmed[1..];
            if (trimmed.EndsWith('|')) trimmed = trimmed[..^1];

            var cells = new List<string>();
            var current = new StringBuilder();
            var escaped = false;

            foreach (var character in trimmed)
            {
                if (character == '|' && !escaped)
                {
                    cells.Add(current.ToString().Trim().Replace("\\|", "|"));
                    current.Clear();
                    continue;
                }

                current.Append(character);
                escaped = character == '\\' && !escaped;
                if (character != '\\') escaped = false;
            }

            cells.Add(current.ToString().Trim().Replace("\\|", "|"));
            return cells;
        }

        private enum MarkdownBlockType
        {
            Paragraph,
            Heading,
            CodeBlock,
            Blockquote,
            ListItem,
            Table,
            HorizontalRule
        }

        private sealed class MarkdownBlock
        {
            public MarkdownBlockType Type { get; set; }
            public string Content { get; set; } = string.Empty;
            public string? Language { get; set; }
            public int HeadingLevel { get; set; } = 1;
            public string ListPrefix { get; set; } = "\u2022";
            public int IndentLevel { get; set; }
            public List<string> TableHeaders { get; set; } = new();
            public List<List<string>> TableRows { get; set; } = new();
        }

        // ---------------------------------------------------------------- explain text helpers

        /// <summary>
        /// True when a container holds only short, component-sized content (the shapes used for
        /// flow diagrams and chip rows) and may therefore be laid out at its natural width.
        /// </summary>
        private static bool IsCompactDiagram(ContentNode box)
        {
            if (box.Children.Count == 0) return false;

            foreach (var child in box.Children)
            {
                if (!IsCompactDiagramPart(child, 0)) return false;
            }

            return true;
        }

        private static bool IsCompactDiagramPart(ContentNode node, int depth)
        {
            if (depth > 4) return false;

            switch (node.Kind)
            {
                case ContentNodeKind.Text:
                    // Long prose would end up in a very narrow column when the box shrinks.
                    return node.Text.Trim().Length <= 120;

                case ContentNodeKind.Element:
                    switch (node.Tag.ToLowerInvariant())
                    {
                        case "asyncimage":
                        case "image":
                        case "example":
                        case "table-wrap":
                        case "radio-group":
                        case "radio":
                        case "list":
                        case "list-item":
                        case "output":
                        case "box":
                        case "column":
                        case "row":
                        case "icon":
                        case "badge":
                        case "title":
                        case "text":
                        case "divider":
                        case "entity":
                        case "link":
                            return node.Children.All(child => IsCompactDiagramPart(child, depth + 1));

                        default:
                            return false;
                    }

                default:
                    return false;
            }
        }

        private static bool IsFixedWidthChild(ContentNode node)
        {
            if (node.Kind != ContentNodeKind.Element) return false;

            switch (node.Tag.ToLowerInvariant())
            {
                case "asyncimage":
                case "image":
                case "icon":
                case "badge":
                    return true;

                case "box":
                case "column":
                    if (IconChipWidth(node) is { } chipBox)
                    {
                        _ = chipBox;
                        return true;
                    }

                    return node.GetAttr("size") != null || TryParsePx(node.GetAttr("width"), out _);

                default:
                    return false;
            }
        }

        private static float? FixedWidthFor(ContentNode node)
        {
            if (node.Kind != ContentNodeKind.Element) return null;

            switch (node.Tag.ToLowerInvariant())
            {
                case "asyncimage":
                case "image":
                {
                    var maxWidth = node.GetAttr("maxWidth");
                    if (TryParsePx(maxWidth, out var small) && small > 0)
                    {
                        return Math.Clamp(small * PxToPoint, 40f, MaxPrintWidthPt);
                    }

                    var width = node.GetAttr("width");
                    if (TryParsePx(width, out var wide) && wide > 0)
                    {
                        return Math.Clamp(wide * PxToPoint, 40f, MaxPrintWidthPt * 0.6f);
                    }

                    return 112f * PxToPoint;
                }

                case "icon":
                    return 18f;

                case "badge":
                    return 56f;

                default:
                {
                    if (IconChipWidth(node) is { } chipBox)
                    {
                        return chipBox;
                    }

                    if (TryParsePx(node.GetAttr("size"), out var chip) && chip > 0)
                    {
                        return chip * PxToPoint;
                    }

                    if (TryParsePx(node.GetAttr("width"), out var width) && width > 0)
                    {
                        return Math.Clamp(width * PxToPoint, 30f, 220f);
                    }

                    // A declared minWidth on a small box (numbered step chips and similar
                    // compact markers) is a width intent, not a floor: without it the box
                    // takes a full row share and renders as a wide gray slab.
                    if (TryParsePx(node.GetAttr("minWidth"), out var minW) && minW > 0 && minW <= 120)
                    {
                        return Math.Clamp(minW * PxToPoint, 20f, 120f);
                    }

                    return null;
                }
            }
        }

        /// <summary>
        /// Declares the square size of an icon-chip box: a box whose only rendered child is
        /// an inline icon element. Returns the square side in points, or null when the box
        /// is a normal content card that should fill its row share.
        /// </summary>
        private static float? IconChipWidth(ContentNode box)
        {
            if (box.Children.Count == 0) return null;

            var rendered = box.Children.Where(HasRenderableContent).ToList();
            if (rendered.Count != 1) return null;

            var only = rendered[0];
            if (only.Kind != ContentNodeKind.Element ||
                !only.Tag.Equals("icon", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            // Glyph size plus breathing room, expressed as the chip's square in points.
            return Math.Clamp(ScaledSize(only.GetAttr("size"), 11f) + 14f, 18f, 32f);
        }

        private static bool HasRenderableContent(ContentNode node) => node.Kind switch
        {
            ContentNodeKind.Text => !string.IsNullOrWhiteSpace(node.Text),
            _ => true
        };

        private static string NormalizeInlineWhitespace(string text) =>
            string.IsNullOrEmpty(text) || text.IndexOfAny(new[] { '\n', '\r', '\t' }) < 0
                ? text
                : text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\t', ' ');

        private static bool StartsWithLineBreak(string? text)
        {
            if (string.IsNullOrEmpty(text)) return false;

            var index = 0;
            while (index < text.Length && (text[index] == ' ' || text[index] == '\t')) index++;
            if (index < text.Length && text[index] == '\r') index++;

            return index < text.Length && text[index] == '\n';
        }

        private static bool StartsWithBlankLine(string? text)
        {
            if (string.IsNullOrEmpty(text)) return false;

            var index = 0;
            for (var line = 0; line < 2; line++)
            {
                while (index < text.Length && (text[index] == ' ' || text[index] == '\t')) index++;
                if (index < text.Length && text[index] == '\r') index++;
                if (index >= text.Length || text[index] != '\n') return false;
                index++;
            }

            return true;
        }

        private static bool EndsWithLineBreak(string? text)
        {
            if (string.IsNullOrEmpty(text)) return false;

            var trimmed = text.TrimEnd(' ', '\t');
            return trimmed.EndsWith('\n');
        }

        private static bool IsStandaloneImage(string chunk) =>
            !string.IsNullOrWhiteSpace(chunk) && StandaloneImageRegex.IsMatch(chunk.Trim());

        private static bool IsBlockMarkdown(string chunk) =>
            !string.IsNullOrWhiteSpace(chunk) && BlockMarkdownRegex.IsMatch(chunk);

        private static List<string> SplitParagraphChunks(string text)
        {
            var chunks = new List<string>();
            if (string.IsNullOrWhiteSpace(text)) return chunks;

            foreach (var part in Regex.Split(text.Replace("\r\n", "\n"), @"\n[ \t]*\n"))
            {
                if (!string.IsNullOrWhiteSpace(part)) chunks.Add(part);
            }

            return chunks;
        }

        private static List<InlineItem> InlineItemsFromNode(ContentNode node)
        {
            var markup = ChatGptContentParser.InnerMarkup(node);

            if (string.IsNullOrWhiteSpace(markup))
            {
                markup = node.Text;
            }

            return ChatGptContentParser.ParseInlineItems(markup);
        }

        private static string InlineText(ContentNode node)
        {
            if (node.Kind == ContentNodeKind.Text) return node.Text.Trim();

            var builder = new StringBuilder();
            foreach (var child in node.Children)
            {
                if (child.Kind == ContentNodeKind.Text)
                {
                    builder.Append(child.Text);
                }
                else if (child.Kind == ContentNodeKind.Element)
                {
                    builder.Append(InlineText(child));
                }
            }

            return builder.ToString().Trim();
        }

        // ---------------------------------------------------------------- value resolution

        private static bool IsEmphasised(string? weight) => (weight ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "medium" or "semibold" or "bold" or "600" or "700" or "800" => true,
            _ => false
        };

        private static bool IsCentered(ContentNode node)
        {
            var align = (node.GetAttr("align") ?? string.Empty).Trim().ToLowerInvariant();
            var justify = (node.GetAttr("justify") ?? string.Empty).Trim().ToLowerInvariant();
            return align.Contains("center") || justify.Contains("center");
        }

        private static bool IsTextCentered(InlineItem item) =>
            (item.GetAttr("textAlign") ?? string.Empty).Trim().ToLowerInvariant().Contains("center");

        private static float ScaledSize(string? token, float baseSize) => (token ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "xs" => baseSize * 0.82f,
            "sm" => baseSize * 0.9f,
            "md" => baseSize,
            "lg" => baseSize * 1.18f,
            "xl" => baseSize * 1.35f,
            "2xl" => baseSize * 1.6f,
            "3xl" => baseSize * 1.9f,
            _ => baseSize
        };

        private static float RadiusValue(string? token) => (token ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "none" or "0" => 0f,
            "sm" => 4f,
            "md" => 6f,
            "lg" => 8f,
            "xl" => 10f,
            "full" => 13f,
            _ => 8f
        };

        private static float SpacingValue(string? token, float fallbackSteps)
        {
            var steps = fallbackSteps;

            if (!string.IsNullOrWhiteSpace(token))
            {
                var text = token.Trim().Trim('{', '}').Trim();
                if (float.TryParse(text, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                {
                    steps = parsed;
                }
            }

            return Math.Clamp(steps, 0f, 8f) * 3f;
        }

        private static bool TryParsePx(string? value, out float pixels)
        {
            pixels = 0f;
            if (string.IsNullOrWhiteSpace(value)) return false;

            var text = value.Trim().Trim('{', '}').Trim();
            if (text.Length == 0 || text.EndsWith("%", StringComparison.Ordinal)) return false;

            if (text.EndsWith("px", StringComparison.OrdinalIgnoreCase))
            {
                text = text[..^2].Trim();
            }

            return float.TryParse(text, System.Globalization.NumberStyles.Float,
                       System.Globalization.CultureInfo.InvariantCulture,
                       out pixels) && pixels > 0;
        }

        private static bool StartsWithOptionLetter(string? label, string? value)
        {
            if (string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(value)) return false;

            var letter = value.Trim();
            if (letter.Length != 1 || !char.IsLetter(letter[0])) return false;

            var trimmed = label.TrimStart();
            if (trimmed.Length < 2) return false;
            if (char.ToUpperInvariant(trimmed[0]) != char.ToUpperInvariant(letter[0])) return false;

            return trimmed[1] is '.' or ')' or ':' or '-';
        }

        private static bool NeedsInlineCodeGap(char neighbour) =>
            neighbour != '\0' &&
            !char.IsWhiteSpace(neighbour) &&
            (char.IsLetterOrDigit(neighbour) || neighbour is '\'' or '"');

        private static string? NormalizeLinkUrl(string raw)
        {
            var url = WebUtility.HtmlDecode(raw).Trim();

            if (url.StartsWith('<') && url.EndsWith('>'))
            {
                url = url[1..^1].Trim();
            }

            return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                   (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                ? uri.ToString()
                : null;
        }

        private static string TokenColor(string? token, RenderContext context, string? fallback = null)
        {
            // Explicit CSS colours from the markup (color="#3984E8") win over theme tokens.
            if (ChatGptContentParser.NormalizeColor(token) is { } literal) return literal;

            return TryTokenColor(token, context.Theme, out var color)
                ? color
                : fallback ?? context.Theme.TextSecondary;
        }

        private static bool TryTokenColor(string? token, MarkdownTheme theme, out string color)
        {
            switch ((token ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "success":
                case "green":
                    color = "#15803D";
                    return true;

                case "danger":
                case "red":
                    color = "#B91C1C";
                    return true;

                case "warning":
                case "amber":
                case "yellow":
                    color = "#B45309";
                    return true;

                case "info":
                case "blue":
                    color = theme.AccentPrimary;
                    return true;

                case "purple":
                    color = "#6D28D9";
                    return true;

                case "secondary":
                case "muted":
                case "subtle":
                    color = theme.TextMuted;
                    return true;

                default:
                    color = string.Empty;
                    return false;
            }
        }

        private static string TokenBackground(string? token, MarkdownTheme theme)
        {
            return (token ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "success" or "green" => "#DCFCE7",
                "danger" or "red" => "#FEE2E2",
                "warning" or "amber" or "yellow" => "#FEF3C7",
                "info" or "blue" => "#DBEAFE",
                "purple" => "#EDE9FE",
                _ => theme.BorderSubtle
            };
        }

        private static string? TokenBackgroundValue(string? token, MarkdownTheme theme)
        {
            var value = (token ?? string.Empty).Trim();
            if (value.Length == 0) return null;

            switch (value.ToLowerInvariant())
            {
                case "surface":
                case "white":
                case "#fff":
                case "#ffffff":
                    return "#FFFFFF";

                case "surface-secondary":
                case "secondary":
                case "muted":
                case "transparent":
                    return value == "transparent" ? null : theme.BorderSubtle;
            }

            if (value.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase))
            {
                var open = value.IndexOf('(');
                var numbers = value[(open + 1)..^1].Split(',');

                if (numbers.Length >= 3 &&
                    int.TryParse(numbers[0].Trim(), out var red) &&
                    int.TryParse(numbers[1].Trim(), out var green) &&
                    int.TryParse(numbers[2].Trim(), out var blue))
                {
                    var alpha = 1.0;
                    if (numbers.Length >= 4)
                    {
                        double.TryParse(
                            numbers[3].Trim(),
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture,
                            out alpha);
                    }

                    alpha = Math.Clamp(alpha, 0, 1);

                    byte Blend(int channel) => (byte)Math.Round(channel * alpha + 255 * (1 - alpha));

                    return $"#{Blend(red):X2}{Blend(green):X2}{Blend(blue):X2}";
                }
            }

            if (value.StartsWith('#')) return SanitizeHexColor(value);

            return TryTokenColor(value, theme, out _) ? TokenBackground(value, theme) : null;
        }

        private static string SanitizeHexColor(string value)
        {
            // Only #rgb / #rrggbb / #rrggbbaa colour literals are allowed through.
            return value.Length is 4 or 7 or 9 &&
                   value.Skip(1).All(c => Uri.IsHexDigit(c))
                ? value.Length == 9 ? value[..7] : value
                : "#FFFFFF";
        }

        private readonly record struct PaddingSides(float Top, float Right, float Bottom, float Left)
        {
            /// <summary>Limits every side, used when a fixed chip size must stay intact.</summary>
            public PaddingSides Cap(float maximum) => new(
                Math.Min(Top, maximum),
                Math.Min(Right, maximum),
                Math.Min(Bottom, maximum),
                Math.Min(Left, maximum));
        }

        private static PaddingSides ResolvePadding(string? raw, float fallbackSteps)
        {
            var uniform = SpacingValue(null, fallbackSteps);

            if (string.IsNullOrWhiteSpace(raw)) return new PaddingSides(uniform, uniform, uniform, uniform);

            var text = raw.Trim();
            if (!text.StartsWith('{'))
            {
                var single = SpacingToken(text, fallbackSteps);
                return new PaddingSides(single, single, single, single);
            }

            var hasNamedSide = new[] { "top", "right", "bottom", "left" }
                .Any(side => ChatGptContentParser.ReadObjectProperty(text, side) != null);

            if (!hasNamedSide)
            {
                var single = SpacingToken(ChatGptContentParser.ParseDimension(text)?.ToString(
                    System.Globalization.CultureInfo.InvariantCulture), fallbackSteps);
                return new PaddingSides(single, single, single, single);
            }

            float Side(string name) => SpacingToken(
                ChatGptContentParser.ReadObjectProperty(text, name),
                0f);

            return new PaddingSides(Side("top"), Side("right"), Side("bottom"), Side("left"));
        }

        private static float SpacingToken(string? token, float fallbackSteps)
        {
            if (string.IsNullOrWhiteSpace(token)) return SpacingValue(null, fallbackSteps);

            var text = token.Trim().Trim('{', '}').Trim();

            if (text.EndsWith("px", StringComparison.OrdinalIgnoreCase) &&
                float.TryParse(
                    text[..^2].Trim(),
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var pixels) &&
                pixels > 0)
            {
                return Math.Clamp(pixels * PxToPoint, 0f, 48f);
            }

            return SpacingValue(text, fallbackSteps);
        }

        private static int FlexValue(ContentNode node)
        {
            if (node.Kind != ContentNodeKind.Element) return 0;

            var raw = (node.GetAttr("flex") ?? string.Empty).Trim().Trim('{', '}').Trim();
            if (raw.Length == 0) return 0;
            if (raw.Equals("true", StringComparison.OrdinalIgnoreCase)) return 1;
            if (raw.Equals("false", StringComparison.OrdinalIgnoreCase) || raw == "0") return 0;

            return int.TryParse(raw, System.Globalization.NumberStyles.Integer,
                       System.Globalization.CultureInfo.InvariantCulture, out var flex) && flex > 0
                ? flex
                : 1;
        }

        private static string PaddingCss(PaddingSides padding)
        {
            return $"{FormatPt(padding.Top)}pt {FormatPt(padding.Right)}pt {FormatPt(padding.Bottom)}pt {FormatPt(padding.Left)}pt";
        }

        private static string FormatPt(float value)
        {
            return value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;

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

        private static string EscapeAttr(string value) => Escape(value);

        /// <summary>
        /// Escapes body text and replaces the plain unicode checkbox glyphs that appear in
        /// conversation content with the same inline SVG set the rest of the document uses,
        /// so the printed checkboxes are crisp vectors, never font-dependent symbols.
        /// Never used for attribute values: it injects markup.
        /// </summary>
        private static string EscapeBodyText(RenderContext context, string value)
        {
            var escaped = Escape(value);
            if (escaped.IndexOf('☑') < 0 && escaped.IndexOf('☐') < 0 && escaped.IndexOf('☒') < 0)
            {
                return escaped;
            }

            var checkColor = context.Theme.AccentPrimary;
            var emptyColor = context.Theme.TextMuted;

            return escaped
                .Replace("☑", $"<span class=\"c-icon\" style=\"color:{checkColor}\">" +
                               $"{PrintIcons.Svg("checkbox-checked", 9f)}</span>")
                .Replace("☐", $"<span class=\"c-icon\" style=\"color:{emptyColor}\">" +
                               $"{PrintIcons.Svg("checkbox-empty", 9f)}</span>")
                .Replace("☒", $"<span class=\"c-icon\" style=\"color:{emptyColor}\">" +
                               $"{PrintIcons.Svg("checkbox-crossed", 9f)}</span>");
        }

        /// <summary>
        /// Per-export rendering state shared by the HTML emitter: resolved image bytes and the
        /// active design theme.
        /// </summary>
        /// <summary>
        /// The per-export image diagnostics aggregate (immutable snapshot).
        /// </summary>
        public sealed record ImageDiagnostics(
            int Discovered,
            int Resolved,
            int LoadedByBrowser,
            int Failed,
            int SourceUnavailable,
            int QueryWithoutAsset,
            int FallbackPlaceholders)
        {
            public override string ToString() =>
                $"discovered={Discovered} resolved={Resolved} chromiumLoaded={LoadedByBrowser} " +
                $"failed={Failed} (sourceUnavailable={SourceUnavailable} queryWithoutAsset={QueryWithoutAsset}) " +
                $"fallbacks={FallbackPlaceholders}";
        }

        /// <summary>
        /// Why an image reference did not end up as a rendered image.
        /// </summary>
        public enum ImageFailureCategory
        {
            /// <summary>The component could not be paired with any image asset in the source payload.</summary>
            QueryWithoutAsset,
            /// <summary>A real URL existed but was not fetched (allowlist, size, timeout, unreachable).</summary>
            SourceUnavailable
        }

        public sealed class RenderContext
        {
            private readonly IReadOnlyDictionary<string, byte[]> _images;
            private readonly IReadOnlyDictionary<string, MermaidRenderResult>? _mermaid;

            /// <summary>Per-export Mermaid accounting.</summary>
            public int MermaidDetected { get; private set; }
            public int MermaidEmbedded { get; private set; }
            public int MermaidFallbacks { get; private set; }

            public void RecordMermaidDetected() => MermaidDetected++;
            public void RecordMermaidEmbedded() => MermaidEmbedded++;
            public void RecordMermaidFallback(bool failed)
            {
                MermaidFallbacks++;
                if (failed) MermaidFailed++;
            }

            public int MermaidFailed { get; private set; }

            public MermaidDiagnostics BuildMermaidDiagnostics() => new(
                Detected: MermaidDetected,
                EmbeddedVisually: MermaidEmbedded,
                SourceFallback: MermaidFallbacks,
                Failed: MermaidFailed,
                Omitted: Math.Max(0, MermaidDetected - MermaidEmbedded - MermaidFallbacks));

            public bool TryGetMermaidResult(string source, out MermaidRenderResult result)
            {
                result = MermaidRenderResult.Failure("no rendered diagram");
                if (_mermaid == null || source.Length == 0) return false;
                if (_mermaid.TryGetValue(source, out var match))
                {
                    result = match;
                    return true;
                }

                return false;
            }

            /// <summary>Per-export image diagnostics, surfaced in the final report.</summary>
            public int DiscoveredImageReferences { get; set; }
            public int ResolvedImageAssets { get; set; }
            public int FallbackImages { get; private set; }
            public int SourceUnavailableFailures { get; private set; }
            public int QueryWithoutAssetFailures { get; private set; }

            public void RecordImageFallback() => FallbackImages++;
            public void RecordImageFailure(ImageFailureCategory category)
            {
                if (category == ImageFailureCategory.SourceUnavailable) SourceUnavailableFailures++;
                else QueryWithoutAssetFailures++;
            }

            public ImageDiagnostics BuildImageDiagnostics() => new ImageDiagnostics(
                Discovered: DiscoveredImageReferences,
                Resolved: ResolvedImageAssets,
                LoadedByBrowser: ResolvedImageAssets,
                Failed: SourceUnavailableFailures + QueryWithoutAssetFailures,
                SourceUnavailable: SourceUnavailableFailures,
                QueryWithoutAsset: QueryWithoutAssetFailures,
                FallbackPlaceholders: FallbackImages);

            public RenderContext(
                IReadOnlyDictionary<string, byte[]> images,
                MarkdownTheme theme,
                Action<string>? logWarning,
                IReadOnlyDictionary<string, MermaidRenderResult>? mermaid = null)
            {
                _images = images;
                _mermaid = mermaid;
                Theme = theme;
                LogWarning = logWarning;
                ResolvedImageAssets = images.Count;
            }

            public MarkdownTheme Theme { get; }

            public Action<string>? LogWarning { get; }

            public bool TryGetImageBytes(string? url, out byte[] bytes)
            {
                bytes = Array.Empty<byte>();
                if (string.IsNullOrWhiteSpace(url)) return false;

                var normalized = url!.Replace("&amp;", "&", StringComparison.Ordinal);

                if (_images.TryGetValue(normalized, out var match) && match.Length > 0)
                {
                    bytes = match;
                    return true;
                }

                foreach (var pair in _images)
                {
                    if (string.Equals(pair.Key.Replace("&amp;", "&", StringComparison.Ordinal), normalized, StringComparison.Ordinal))
                    {
                        bytes = pair.Value;
                        return true;
                    }
                }

                return false;
            }
        }
    }
}
