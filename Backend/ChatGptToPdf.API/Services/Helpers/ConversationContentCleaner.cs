using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace ChatGptToPdf.API.Services.Helpers
{
    /// <summary>
    /// Guards the conversation model against page markup leaking into the PDF.
    ///
    /// Extraction sources differ: the rendered DOM, serialized share-page payloads and
    /// reader-proxy text all describe a conversation in different ways, and some of them
    /// can hand back rendered page markup (<c>&lt;div class="…"&gt;</c>, React hydration
    /// comments such as <c>&lt;!--]--&gt;</c>, code-block wrappers) instead of text.
    ///
    /// The cleaner converts any such markup into real Markdown with a DOM-aware pass and
    /// deletes comments, scripts and controls. Fenced code and inline code are never
    /// touched, so a message that intentionally shares HTML stays exactly as written.
    /// </summary>
    public static class ConversationContentCleaner
    {
        /// <summary>
        /// Code fences and inline code spans: extracted verbatim, never sanitized.
        /// </summary>
        private static readonly Regex ProtectedCodeRegex = new(
            "```[\\s\\S]*?(?:```|\\z)|`[^`\\n]+`",
            RegexOptions.Compiled);

        /// <summary>
        /// A tag that can only come from page markup. Plain text like "a &lt; b" or a
        /// generic such as <c>List&lt;T&gt;</c> does not match, so genuine prose is left alone.
        /// </summary>
        private static readonly Regex MarkupTagRegex = new(
            @"<\s*(?:!--|/?(?:html|head|body|script|style|template|noscript|svg|div|span|p|pre|code|table|thead|tbody|tr|td|th|ul|ol|li|h[1-6]|br|img|a|strong|b|em|i|button|section|article|header|footer|nav|figure|figcaption|blockquote|hr|path|use|source|picture)\b)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex CommentRegex = new(@"<!--[\s\S]*?-->", RegexOptions.Compiled);

        private static readonly Regex EmbeddedDocumentRegex = new(
            @"<(script|style|template|noscript)\b[^>]*>[\s\S]*?</\1\s*>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex SvgBlockRegex = new(
            @"<svg\b[^>]*>[\s\S]*?</svg\s*>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex WhitespaceNoiseRegex = new(@"[ \t]+\r?\n", RegexOptions.Compiled);

        private static readonly Regex BlankLineRegex = new(@"\r?\n{3,}", RegexOptions.Compiled);

        private static readonly Regex TablePipeRegex = new(@"\|", RegexOptions.Compiled);

        /// <summary>
        /// True when <paramref name="content"/> carries page markup outside its code blocks.
        /// </summary>
        public static bool ContainsMarkupOutsideCode(string? content)
        {
            if (string.IsNullOrEmpty(content))
            {
                return false;
            }

            foreach (var segment in SplitAroundCode(content))
            {
                if (!segment.IsCode && MarkupTagRegex.IsMatch(segment.Text))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Rewrites any page markup in <paramref name="content"/> into Markdown and removes
        /// hydration comments, scripts and controls. Code fences/spans are preserved exactly.
        /// </summary>
        public static string Clean(string? content)
        {
            if (string.IsNullOrEmpty(content))
            {
                return string.Empty;
            }

            var builder = new StringBuilder(content.Length);
            var changed = false;

            foreach (var segment in SplitAroundCode(content))
            {
                if (segment.IsCode)
                {
                    builder.Append(segment.Text);
                    continue;
                }

                if (!MarkupTagRegex.IsMatch(segment.Text))
                {
                    builder.Append(segment.Text);
                    continue;
                }

                changed = true;
                builder.Append(ConvertMarkupSegment(segment.Text));
            }

            var result = builder.ToString();
            result = WhitespaceNoiseRegex.Replace(result, "\n");
            result = BlankLineRegex.Replace(result, "\n\n");

            return changed ? result.Trim() : result;
        }

        /// <summary>
        /// Describes why <paramref name="content"/> still looks like page markup, or null when
        /// it is clean. Used by extraction validation to fail loudly instead of printing HTML.
        /// </summary>
        public static string? DescribeMarkupLeak(string? content)
        {
            if (string.IsNullOrEmpty(content))
            {
                return null;
            }

            foreach (var segment in SplitAroundCode(content))
            {
                if (segment.IsCode)
                {
                    continue;
                }

                if (EmbeddedDocumentRegex.IsMatch(segment.Text))
                {
                    return "embedded page script/style block";
                }

                if (CommentRegex.IsMatch(segment.Text))
                {
                    return "HTML comment / hydration marker";
                }

                var match = MarkupTagRegex.Match(segment.Text);
                if (match.Success)
                {
                    return $"page markup <{match.Value.Trim().TrimStart('<', '/')}>";
                }
            }

            return null;
        }

        private static string ConvertMarkupSegment(string segment)
        {
            var withoutDocuments = EmbeddedDocumentRegex.Replace(segment, string.Empty);
            withoutDocuments = SvgBlockRegex.Replace(withoutDocuments, string.Empty);
            withoutDocuments = CommentRegex.Replace(withoutDocuments, string.Empty);

            if (string.IsNullOrWhiteSpace(withoutDocuments))
            {
                return string.Empty;
            }

            try
            {
                var document = new HtmlDocument();
                document.LoadHtml(withoutDocuments);
                var markdown = ConvertChildren(document.DocumentNode);
                return markdown.Length == 0 ? string.Empty : markdown;
            }
            catch
            {
                // Never let cleanup break an export: fall back to the de-marked-up text.
                var text = CommentRegex.Replace(withoutDocuments, " ");
                text = Regex.Replace(text, @"<[^>]+>", " ");
                return HtmlEntity.DeEntitize(text);
            }
        }

        private static string ConvertChildren(HtmlNode parent)
        {
            if (parent == null || !parent.HasChildNodes)
            {
                return string.Empty;
            }

            var builder = new StringBuilder();
            foreach (var child in parent.ChildNodes)
            {
                builder.Append(ConvertNode(child));
            }

            return builder.ToString();
        }

        private static string ConvertNode(HtmlNode node)
        {
            switch (node.NodeType)
            {
                case HtmlNodeType.Comment:
                    return string.Empty;
                case HtmlNodeType.Text:
                    return HtmlEntity.DeEntitize(node.InnerText ?? string.Empty);
                case HtmlNodeType.Element:
                    break;
                default:
                    return string.Empty;
            }

            var name = node.Name.ToLowerInvariant();
            if (name is "script" or "style" or "noscript" or "template" or "svg" or "button"
                or "input" or "select" or "textarea" or "path" or "use" or "meta" or "link")
            {
                return string.Empty;
            }

            if (node.GetAttributeValue("aria-hidden", string.Empty) is "true")
            {
                return string.Empty;
            }

            if (node.GetAttributeValue("data-message-content-controls", string.Empty) is not null
                && node.Attributes.Contains("data-message-content-controls"))
            {
                return string.Empty;
            }

            switch (name)
            {
                case "br":
                    return "\n";
                case "hr":
                    return "\n\n---\n\n";
                case "pre":
                    return RenderCodeBlock(node);
                case "code":
                    return IsInsideCodeBlock(node)
                        ? ConvertChildren(node)
                        : RenderInlineCode(node);
                case "table":
                    return "\n\n" + RenderTable(node) + "\n\n";
                case "img":
                    return RenderImage(node);
                case "a":
                {
                    var inner = ConvertChildren(node).Trim();
                    var href = node.GetAttributeValue("href", string.Empty);
                    return string.IsNullOrWhiteSpace(href) || string.IsNullOrWhiteSpace(inner)
                        ? inner
                        : $"[{inner}]({href})";
                }
                case "h1":
                case "h2":
                case "h3":
                case "h4":
                case "h5":
                case "h6":
                {
                    var level = name[1] - '0';
                    var text = ConvertChildren(node).Trim();
                    return text.Length == 0 ? string.Empty : $"\n\n{new string('#', level)} {text}\n\n";
                }
                case "blockquote":
                {
                    var inner = ConvertChildren(node).Trim();
                    if (inner.Length == 0) return string.Empty;
                    var quoted = string.Join("\n", inner.Split('\n').Select(line => "> " + line));
                    return $"\n\n{quoted}\n\n";
                }
                case "ul":
                case "ol":
                    return "\n\n" + RenderList(node, name == "ol") + "\n\n";
                // Inline markers hug their text: the surrounding text nodes already carry
                // the spacing, and extra padding prints as "**bold** ," in the PDF.
                case "strong":
                case "b":
                {
                    var text = ConvertChildren(node).Trim();
                    return text.Length == 0 ? string.Empty : $"**{text}**";
                }
                case "em":
                case "i":
                {
                    var text = ConvertChildren(node).Trim();
                    return text.Length == 0 ? string.Empty : $"*{text}*";
                }
                case "del":
                case "s":
                case "strike":
                {
                    var text = ConvertChildren(node).Trim();
                    return text.Length == 0 ? string.Empty : $"~~{text}~~";
                }
                case "p":
                case "div":
                case "section":
                case "article":
                case "header":
                case "footer":
                case "figure":
                case "figcaption":
                case "li":
                {
                    var inner = ConvertChildren(node).Trim();
                    return inner.Length == 0 ? string.Empty : $"\n\n{inner}\n\n";
                }
                default:
                    return ConvertChildren(node);
            }
        }

        private static bool IsInsideCodeBlock(HtmlNode node) =>
            node.Ancestors("pre").Any();

        private static string RenderInlineCode(HtmlNode node)
        {
            var text = HtmlEntity.DeEntitize(node.InnerText ?? string.Empty).Trim();
            return text.Length == 0 ? string.Empty : $"`{text}`";
        }

        private static string RenderCodeBlock(HtmlNode pre)
        {
            var code = pre.SelectSingleNode(".//code") ?? pre;
            var text = HtmlEntity.DeEntitize(code.InnerText ?? string.Empty)
                .Replace("\r\n", "\n")
                .Replace('\r', '\n')
                .TrimEnd();
            var language = ExtractLanguage(pre, code);
            return $"\n\n```{language}\n{text}\n```\n\n";
        }

        private static string ExtractLanguage(HtmlNode pre, HtmlNode code)
        {
            foreach (var node in new[] { code, pre })
            {
                var direct = node.GetAttributeValue("data-code-language", string.Empty);
                if (!string.IsNullOrWhiteSpace(direct)) return direct.Trim().ToLowerInvariant();

                var classes = node.GetAttributeValue("class", string.Empty);
                var match = Regex.Match(classes, @"language-([A-Za-z0-9_+#-]+)");
                if (match.Success) return match.Groups[1].Value.ToLowerInvariant();
            }

            return string.Empty;
        }

        private static string RenderList(HtmlNode list, bool ordered)
        {
            var builder = new StringBuilder();
            var index = 1;

            foreach (var item in list.ChildNodes.Where(child => child.NodeType == HtmlNodeType.Element && child.Name.Equals("li", StringComparison.OrdinalIgnoreCase)))
            {
                var prefix = ordered ? $"{index++}. " : "* ";
                var nested = new StringBuilder();
                var inlineText = new StringBuilder();

                foreach (var child in item.ChildNodes)
                {
                    if (child.NodeType == HtmlNodeType.Element &&
                        (child.Name.Equals("ul", StringComparison.OrdinalIgnoreCase) ||
                         child.Name.Equals("ol", StringComparison.OrdinalIgnoreCase)))
                    {
                        var nestedBody = RenderList(child, child.Name.Equals("ol", StringComparison.OrdinalIgnoreCase));
                        foreach (var line in nestedBody.Split('\n'))
                        {
                            if (line.Length > 0) nested.Append("  ").Append(line);
                            nested.Append('\n');
                        }

                        continue;
                    }

                    inlineText.Append(ConvertNode(child));
                }

                var text = WhitespaceNoiseRegex.Replace(inlineText.ToString(), "\n").Trim();
                if (text.Length == 0 && nested.Length == 0)
                {
                    // Control-only list items must not leave an empty bullet.
                    continue;
                }

                if (text.Length > 0)
                {
                    builder.Append(prefix).Append(text).Append('\n');
                }

                if (nested.Length > 0)
                {
                    builder.Append(nested);
                }
            }

            return builder.ToString().TrimEnd();
        }

        private static string RenderTable(HtmlNode table)
        {
            var rows = table.SelectNodes(".//tr");
            if (rows == null || rows.Count == 0)
            {
                return string.Empty;
            }

            var grid = rows
                .Select(row => row.ChildNodes
                    .Where(cell => cell.NodeType == HtmlNodeType.Element &&
                                   (cell.Name.Equals("td", StringComparison.OrdinalIgnoreCase) ||
                                    cell.Name.Equals("th", StringComparison.OrdinalIgnoreCase)))
                    .Select(CellText)
                    .ToList())
                .Where(cells => cells.Count > 0)
                .ToList();

            if (grid.Count == 0)
            {
                return string.Empty;
            }

            var columns = grid.Max(cells => cells.Count);
            var builder = new StringBuilder();

            builder.Append("| ").Append(string.Join(" | ", Pad(grid[0], columns))).Append(" |\n");
            builder.Append("| ").Append(string.Join(" | ", Enumerable.Repeat("---", columns))).Append(" |\n");

            foreach (var row in grid.Skip(1))
            {
                builder.Append("| ").Append(string.Join(" | ", Pad(row, columns))).Append(" |\n");
            }

            return builder.ToString().TrimEnd();

            static IEnumerable<string> Pad(List<string> cells, int columns)
            {
                for (var i = 0; i < columns; i++)
                {
                    yield return i < cells.Count ? cells[i] : string.Empty;
                }
            }
        }

        private static string CellText(HtmlNode cell)
        {
            var text = ConvertChildren(cell);
            text = WhitespaceNoiseRegex.Replace(text, " ");
            text = Regex.Replace(text, @"\s+", " ").Trim();
            return TablePipeRegex.Replace(text, "\\|");
        }

        private static string RenderImage(HtmlNode image)
        {
            var source = image.GetAttributeValue("src", string.Empty);
            if (string.IsNullOrWhiteSpace(source))
            {
                source = image.GetAttributeValue("data-src", string.Empty);
            }

            if (!source.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            var alt = image.GetAttributeValue("alt", "Image");
            return $"\n\n![{alt}]({source})\n\n";
        }

        private sealed record Segment(string Text, bool IsCode);

        private static IEnumerable<Segment> SplitAroundCode(string content)
        {
            var position = 0;

            foreach (Match match in ProtectedCodeRegex.Matches(content))
            {
                if (match.Index > position)
                {
                    yield return new Segment(content[position..match.Index], false);
                }

                yield return new Segment(match.Value, true);
                position = match.Index + match.Length;
            }

            if (position < content.Length)
            {
                yield return new Segment(content[position..], false);
            }
        }
    }
}
