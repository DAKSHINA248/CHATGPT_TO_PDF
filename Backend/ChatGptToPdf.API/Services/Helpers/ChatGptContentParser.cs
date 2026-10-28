using System.Text;
using System.Text.RegularExpressions;

namespace ChatGptToPdf.API.Services.Helpers
{
    /// <summary>
    /// Kinds of nodes produced by <see cref="ChatGptContentParser"/>.
    /// </summary>
    public enum ContentNodeKind
    {
        /// <summary>Raw markdown text (may contain inline component tags).</summary>
        Text,
        /// <summary>Fenced code block; content must be preserved verbatim.</summary>
        CodeBlock,
        /// <summary>A block-level component element (box, row, divider, AsyncImage, radio-group, button, ...).</summary>
        Element,
        /// <summary>A static answer statement derived from a {#if answer==="X"} conditional.</summary>
        AnswerHint
    }

    /// <summary>
    /// Inline-capable component (rendered as styled spans inside a paragraph).
    /// </summary>
    public enum InlineComponentKind
    {
        Entity,
        Link,
        Badge,
        Icon,
        Title,
        StyledText,
        Checkbox,
        Citation
    }

    public sealed class ContentNode
    {
        public ContentNodeKind Kind { get; init; }
        public string Text { get; init; } = string.Empty;
        public string Language { get; init; } = string.Empty;
        public string Tag { get; init; } = string.Empty;
        public Dictionary<string, string> Attributes { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public List<ContentNode> Children { get; init; } = new();
        public string AnswerValue { get; init; } = string.Empty;

        public string? GetAttr(string name) => Attributes.TryGetValue(name, out var value) ? value : null;
    }

    /// <summary>
    /// A single item inside a grouped inline run (paragraph flow).
    /// </summary>
    public sealed class InlineItem
    {
        public string? Markdown { get; init; }
        public InlineComponentKind? Component { get; init; }
        public Dictionary<string, string> Attributes { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public string Text { get; init; } = string.Empty;

        public string? GetAttr(string name) => Attributes.TryGetValue(name, out var value) ? value : null;
    }

    /// <summary>
    /// Parses ChatGPT's serialized "DIL" component markup (the JSX-like text that appears in
    /// shared conversation message parts) into a structured node tree that the PDF renderer
    /// can draw with real layout primitives.
    ///
    /// Guarantees:
    /// - Fenced code blocks (```) are extracted before any tag parsing, so legitimate
    ///   HTML/JSX/XML examples inside code fences are always preserved verbatim.
    /// - Only known DIL component tags are treated as markup; unknown tags remain literal text.
    /// - Template directives ({@body ...}, {#if ...}, {:else}, {/if}) never leak into output.
    /// </summary>
    public static class ChatGptContentParser
    {
        private static readonly HashSet<string> BlockTags = new(StringComparer.OrdinalIgnoreCase)
        {
            "box", "row", "column", "divider", "AsyncImage", "image", "radio-group", "radio",
            "button", "example", "list", "list-item", "output", "table-wrap",
            // Layout containers: a grid lays its items out in equal columns. Without these a
            // grid (and its items) stay literal text and the diagram collapses into stacked
            // cards separated by printed markup.
            "grid", "grid-item", "card", "section", "stack", "columns"
        };

        private static readonly HashSet<string> InlineTags = new(StringComparer.OrdinalIgnoreCase)
        {
            "Entity", "Link", "badge", "icon", "title", "text", "checkbox", "cite"
        };

        // All tags we recognize as DIL markup. Anything else stays literal text.
        private static readonly HashSet<string> KnownTags = new(StringComparer.OrdinalIgnoreCase);
        static ChatGptContentParser()
        {
            KnownTags.UnionWith(BlockTags);
            KnownTags.UnionWith(InlineTags);
        }

        // Not anchored: callers verify match.Index == position to detect a tag starting at a
        // specific offset, and ContainsComponentMarkup scans the whole string.
        private static readonly Regex TagNameRegex = new(
            @"</?\s*([A-Za-z][A-Za-z0-9-]*)",
            RegexOptions.Compiled);

        private static readonly Regex BodyDirectiveRegex = new(
            @"\{@\s*body[^}]*\}",
            RegexOptions.Compiled);

        private static readonly Regex IfDirectiveRegex = new(
            @"\{#if\s+([^}]*?)\}",
            RegexOptions.Compiled);

        private const string ElseDirective = "{:else}";
        private const string ElseIfDirectivePrefix = "{:else if";
        private const string EndIfDirective = "{/if}";

        // Component markup wraps sentences across source lines. Inside the inline flow such a
        // break is a word separator, not a paragraph break, so it must survive as a space or the
        // rendered words run together.
        private static readonly Regex InlineWhitespaceRegex = new(
            @"[ \t]*\r?\n[ \t]*",
            RegexOptions.Compiled);

        private static readonly Regex TernaryRegex = new(
            @"\{\s*[^{}]*?\?\s*(?:""[^""]*""|'[^']*'|[^{}:]+?)\s*:\s*(?:""[^""]*""|'[^']*'|[^{}]+?)\s*\}",
            RegexOptions.Compiled);

        // Matches `answer==="A"` and `(answer === "A")` style answer-check conditions.
        private static readonly Regex EqualityConditionRegex = new(
            @"(?<![A-Za-z0-9_$])([A-Za-z_$][\w$]*)\s*={2,3}\s*""([^""]*)""",
            RegexOptions.Compiled);

        public static bool ContainsComponentMarkup(string content)
        {
            if (string.IsNullOrEmpty(content)) return false;
            if (BodyDirectiveRegex.IsMatch(content) || IfDirectiveRegex.IsMatch(content)) return true;
            foreach (Match match in TagNameRegex.Matches(content))
            {
                if (KnownTags.Contains(match.Groups[1].Value)) return true;
            }
            return false;
        }

        /// <summary>
        /// Parses content into a list of top-level nodes. Content that contains no component
        /// markup yields a single Text node (or Text + CodeBlock nodes for fenced sections).
        /// </summary>
        public static List<ContentNode> Parse(string content)
        {
            var nodes = new List<ContentNode>();
            if (string.IsNullOrEmpty(content))
            {
                return nodes;
            }

            content = content.Replace("\r\n", "\n");
            var cursor = 0;
            while (cursor < content.Length)
            {
                var fenceStart = content.IndexOf("```", cursor, StringComparison.Ordinal);
                if (fenceStart < 0)
                {
                    AddMarkupNodes(nodes, content[cursor..]);
                    break;
                }

                AddMarkupNodes(nodes, content[cursor..fenceStart]);

                var lineEnd = content.IndexOf('\n', fenceStart);
                var language = lineEnd > 0 ? content[(fenceStart + 3)..lineEnd].Trim() : string.Empty;
                var bodyStart = lineEnd >= 0 ? lineEnd + 1 : content.Length;
                var fenceEnd = content.IndexOf("```", bodyStart, StringComparison.Ordinal);
                if (fenceEnd < 0)
                {
                    // Unterminated fence: treat the rest as code.
                    fenceEnd = content.Length;
                }

                var code = content[bodyStart..fenceEnd].TrimEnd('\n');
                nodes.Add(new ContentNode
                {
                    Kind = ContentNodeKind.CodeBlock,
                    Text = code,
                    Language = language
                });

                cursor = fenceEnd < content.Length ? fenceEnd + 3 : content.Length;
            }

            return nodes;
        }

        /// <summary>
        /// Splits a text run (already free of code fences) into grouped inline items,
        /// separating inline components from plain markdown text.
        /// </summary>
        public static List<InlineItem> ParseInlineItems(string text)
        {
            var items = new List<InlineItem>();
            if (string.IsNullOrEmpty(text))
            {
                return items;
            }

            var cursor = 0;
            while (cursor < text.Length)
            {
                var next = FindNextInlineTag(text, cursor, out var tagStart);
                if (next == null)
                {
                    AddTextItem(items, text[cursor..]);
                    break;
                }

                AddTextItem(items, text[cursor..tagStart]);

                var tag = next.Value;
                if (tag.SelfClosing)
                {
                    items.Add(CreateInlineItem(tag.Name, tag.Attributes, string.Empty));
                    cursor = tag.EndIndex;
                }
                else
                {
                    var closeTag = FindClosingTag(text, tag.EndIndex, tag.Name);
                    if (closeTag < 0)
                    {
                        // Unbalanced: keep the raw text so nothing is lost.
                        AddTextItem(items, text[tagStart..tag.EndIndex]);
                        cursor = tag.EndIndex;
                    }
                    else
                    {
                        var inner = text[tag.EndIndex..closeTag];
                        items.Add(CreateInlineItem(tag.Name, tag.Attributes, inner));
                        cursor = closeTag + tag.Name.Length + 3; // </name>
                    }
                }
            }

            return items;
        }

        /// <summary>
        /// Resolves a JS ternary template expression to its statically meaningful text.
        /// For answer-check conditions (x==="V") the "else" text states the correct answer,
        /// so it is preferred; otherwise the "then" text is used.
        /// Returns null when the text contains no ternary expression.
        /// </summary>
        public static string? ResolveTernaries(string text)
        {
            if (string.IsNullOrEmpty(text) || !text.Contains('?'))
            {
                return null;
            }

            var changed = false;
            var result = TernaryRegex.Replace(text, match =>
            {
                changed = true;
                var body = match.Value[1..^1];
                var qIndex = FindTernarySplit(body);
                if (qIndex < 0) return string.Empty;

                var condition = body[..qIndex].Trim();
                var rest = body[(qIndex + 1)..];
                var (thenText, elseText) = SplitBranches(rest);

                var chosen = EqualityConditionRegex.IsMatch(condition) ? elseText : thenText;
                return Unquote(chosen).Trim();
            });

            return changed ? result : null;
        }

        private static readonly Regex DilAsyncImageRegex = new(
            @"""query""\s*:\s*""([^""]*)""[^{}]*?""__resolutionId""\s*:\s*__dilConstants\[""(\d+)""\]",
            RegexOptions.Compiled);

        private static readonly Regex AsyncImageTagRegex = new(
            @"<AsyncImage\b[^>]*?/?\>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex TagAttributeRegex = new(
            @"([A-Za-z][A-Za-z0-9-]*)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s/>]+))",
            RegexOptions.Compiled);

        /// <summary>
        /// Maps AsyncImage "query" values to resolved image URLs using the DIL component code
        /// (which links a query to a __dilConstants index) plus the resolved component state
        /// (constant index -&gt; resolution id, resolution id -&gt; image URL) from the conversation payload.
        /// </summary>
        public static Dictionary<string, string> BuildAsyncImageUrlMap(
            string? dilCode,
            IReadOnlyDictionary<string, string?> constants,
            IReadOnlyDictionary<string, string> resolvedByResolutionId)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(dilCode) || constants.Count == 0 || resolvedByResolutionId.Count == 0)
            {
                return map;
            }

            foreach (Match match in DilAsyncImageRegex.Matches(dilCode))
            {
                var query = UnescapeJsString(match.Groups[1].Value);
                var constantKey = match.Groups[2].Value;

                if (!constants.TryGetValue(constantKey, out var resolutionId) || string.IsNullOrEmpty(resolutionId))
                {
                    continue;
                }

                if (resolvedByResolutionId.TryGetValue(resolutionId!, out var url) && !string.IsNullOrWhiteSpace(url))
                {
                    map[query] = url;
                }
            }

            return map;
        }

        /// <summary>
        /// Adds src/alt attributes to &lt;AsyncImage&gt; tags whose query has a resolved image URL.
        /// Tags without a resolution are left untouched so the renderer can emit a fallback.
        /// </summary>
        public static string InjectImageSources(string content, IReadOnlyDictionary<string, string> queryToUrl)
        {
            if (string.IsNullOrEmpty(content) || queryToUrl.Count == 0 ||
                content.IndexOf("<AsyncImage", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return content;
            }

            var usedByQuery = new Dictionary<string, int>(StringComparer.Ordinal);

            return AsyncImageTagRegex.Replace(content, match =>
            {
                var tag = match.Value;
                var attrs = ExtractAttributes(tag);

                if (attrs.ContainsKey("src"))
                {
                    return tag;
                }

                var query = attrs.TryGetValue("query", out var q) ? UnescapeJsString(q) : string.Empty;
                if (string.IsNullOrEmpty(query))
                {
                    return tag;
                }

                if (!queryToUrl.TryGetValue(query, out var url))
                {
                    // Fall back to positional matching for duplicated queries.
                    var index = usedByQuery.TryGetValue(query, out var seen) ? seen : 0;
                    usedByQuery[query] = index + 1;
                    var candidates = queryToUrl.Where(kv => string.Equals(kv.Key, query, StringComparison.Ordinal)).ToList();
                    if (candidates.Count == 0) return tag;
                    url = candidates[0].Value;
                }
                else
                {
                    usedByQuery.TryGetValue(query, out var seen);
                    usedByQuery[query] = seen + 1;
                }

                if (string.IsNullOrWhiteSpace(url))
                {
                    return tag;
                }

                var body = tag[..^1].TrimEnd();
                if (body.EndsWith("/", StringComparison.Ordinal))
                {
                    body = body[..^1].TrimEnd();
                }

                var src = $" src=\"{EscapeAttributeValue(url)}\"";
                return tag.EndsWith("/>", StringComparison.Ordinal)
                    ? $"{body}{src}/>"
                    : $"{body}{src}>";
            });
        }

        /// <summary>
        /// Extracts attributes from a raw component tag (used for content-side tag rewriting).
        /// </summary>
        public static Dictionary<string, string> ExtractAttributes(string tag)
        {
            var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(tag))
            {
                return attrs;
            }

            foreach (Match match in TagAttributeRegex.Matches(tag))
            {
                var name = match.Groups[1].Value;
                var value = match.Groups[2].Success ? match.Groups[2].Value
                    : match.Groups[3].Success ? match.Groups[3].Value
                    : match.Groups[4].Value;

                attrs[name] = value;
            }

            return attrs;
        }

        private static string UnescapeJsString(string value) =>
            string.IsNullOrEmpty(value) ? value : value.Replace("\\\"", "\"").Replace("\\\\", "\\");

        private static string EscapeAttributeValue(string value) =>
            value.Replace("&", "&amp;").Replace("\"", "&quot;");

        private static void AddMarkupNodes(List<ContentNode> nodes, string segment)
        {
            if (string.IsNullOrWhiteSpace(segment))
            {
                return;
            }

            // Drop state-declaration directives ({@body const [...] = DIL.useState(...)}).
            segment = BodyDirectiveRegex.Replace(segment, string.Empty);

            var parser = new MarkupTreeParser();
            nodes.AddRange(parser.Parse(segment));
        }

        private static void AddTextItem(List<InlineItem> items, string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            text = InlineWhitespaceRegex.Replace(text, " ");

            var resolved = ResolveTernaries(text) ?? text;
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                items.Add(new InlineItem { Markdown = resolved });
            }
        }

        private static InlineItem CreateInlineItem(string tag, Dictionary<string, string> attrs, string inner)
        {
            var kind = tag.ToLowerInvariant() switch
            {
                "entity" => InlineComponentKind.Entity,
                "link" => InlineComponentKind.Link,
                "badge" => InlineComponentKind.Badge,
                "icon" => InlineComponentKind.Icon,
                "title" => InlineComponentKind.Title,
                "checkbox" => InlineComponentKind.Checkbox,
                "cite" => InlineComponentKind.Citation,
                _ => InlineComponentKind.StyledText
            };

            return new InlineItem
            {
                Component = kind,
                Attributes = attrs,
                Text = inner.Trim()
            };
        }

        private static (string Name, Dictionary<string, string> Attributes, bool SelfClosing, int EndIndex)? FindNextInlineTag(
            string text, int start, out int tagStart)
        {
            tagStart = -1;
            for (var i = start; i < text.Length; i++)
            {
                if (text[i] != '<') continue;
                var match = TagNameRegex.Match(text, i);
                if (!match.Success || match.Index != i) continue;

                var name = match.Groups[1].Value;
                if (!InlineTags.Contains(name)) continue;

                if (!TryParseTag(text, i, out var attrs, out var selfClosing, out var endIndex))
                {
                    continue;
                }

                tagStart = i;
                return (name, attrs, selfClosing, endIndex);
            }

            return null;
        }

        private static int FindClosingTag(string text, int start, string name)
        {
            var closing = "</" + name;
            for (var i = start; i < text.Length; i++)
            {
                if (text[i] != '<') continue;
                if (string.Compare(text, i, closing, 0, closing.Length, StringComparison.OrdinalIgnoreCase) == 0)
                {
                    var end = text.IndexOf('>', i);
                    if (end > 0) return i;
                }
            }

            return -1;
        }

        /// <summary>
        /// True when the tag is an inline component that belongs inside the text flow.
        /// </summary>
        public static bool IsInlineComponentTag(string tag) => InlineTags.Contains(tag);

        /// <summary>
        /// Converts a parsed inline element node into an inline item so it can participate in
        /// paragraph flow (entities, links, badges, icons, titles and styled text).
        /// </summary>
        public static InlineItem ToInlineItem(ContentNode element)
        {
            var kind = element.Tag.ToLowerInvariant() switch
            {
                "entity" => InlineComponentKind.Entity,
                "link" => InlineComponentKind.Link,
                "badge" => InlineComponentKind.Badge,
                "icon" => InlineComponentKind.Icon,
                "title" => InlineComponentKind.Title,
                "checkbox" => InlineComponentKind.Checkbox,
                "cite" => InlineComponentKind.Citation,
                _ => InlineComponentKind.StyledText
            };

            return new InlineItem
            {
                Component = kind,
                Attributes = element.Attributes,
                Text = InnerMarkup(element)
            };
        }

        /// <summary>
        /// A fragment of an inline run together with the emphasis state it carries.
        /// </summary>
        public readonly record struct InlineRun(InlineItem Item, bool Bold);

        /// <summary>
        /// Resolves markdown emphasis that component markup splits across sibling nodes.
        ///
        /// A title written as <c>**1. &lt;Entity value="Google Colab" /&gt;**</c> arrives as three
        /// nodes: the opening <c>**</c> in one text node, the component, and the closing <c>**</c>
        /// in another. Resolving the markers per node leaves literal asterisks in the PDF, so the
        /// whole run is walked instead and the emphasis state is carried across components.
        /// Markers are always consumed, never printed.
        /// </summary>
        public static List<InlineRun> ResolveEmphasis(IReadOnlyList<InlineItem> items)
        {
            var runs = new List<InlineRun>();
            if (items == null || items.Count == 0) return runs;

            var bold = false;

            foreach (var item in items)
            {
                if (item.Markdown == null)
                {
                    runs.Add(new InlineRun(item, bold));
                    continue;
                }

                // *** is bold+italic; the nearest single emphasis is good enough here and keeps
                // the marker pairs balanced.
                var segments = item.Markdown.Replace("***", "**").Split("**");

                for (var index = 0; index < segments.Length; index++)
                {
                    if (index > 0) bold = !bold;

                    var segment = segments[index];
                    if (segment.Length == 0) continue;

                    runs.Add(new InlineRun(
                        new InlineItem { Markdown = segment },
                        bold));
                }
            }

            return runs;
        }

        #region Component attribute values

        /// <summary>
        /// Reads a numeric component attribute. The markup is serialized from JSX, so the same
        /// value can arrive as <c>3</c>, <c>"3"</c>, <c>{3}</c>, <c>{size:3}</c>, <c>"25px"</c> or
        /// <c>{{size:2,color:"#3984E8"}}</c> depending on the component.
        /// </summary>
        public static float? ParseDimension(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;

            var text = raw.Trim().Trim('{', '}').Trim();
            if (text.Length == 0) return null;

            if (text is "true" or "false" or "none" or "auto" or "full") return null;

            // object form: {size:2, color:"#fff"} or {left:"25px"}
            var named = ReadObjectProperty(text, "size")
                        ?? ReadObjectProperty(text, "value")
                        ?? ReadObjectProperty(text, "width");
            if (named != null) text = named.Trim().Trim('{', '}').Trim();

            if (text.EndsWith("%", StringComparison.Ordinal)) return null;
            if (text.EndsWith("px", StringComparison.OrdinalIgnoreCase)) text = text[..^2].Trim();

            return float.TryParse(
                       text,
                       System.Globalization.NumberStyles.Float,
                       System.Globalization.CultureInfo.InvariantCulture,
                       out var value) && value > 0
                ? value
                : null;
        }

        /// <summary>
        /// Reads one property out of an object-form attribute value, e.g. <c>color</c> from
        /// <c>{size:2,color:"#3984E8"}</c>. Returns null when the attribute is not an object
        /// literal or does not carry the property.
        /// </summary>
        public static string? ReadObjectProperty(string? raw, string property)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;

            var match = Regex.Match(
                raw,
                $@"(?<![A-Za-z0-9-]){Regex.Escape(property)}\s*:\s*(?<value>""[^""]*""|'[^']*'|[^,}}\s]+)",
                RegexOptions.IgnoreCase);

            if (!match.Success) return null;

            var value = match.Groups["value"].Value.Trim().Trim('"', '\'');
            return value.Length == 0 ? null : value;
        }

        /// <summary>
        /// Reads a border declaration: <c>true</c>/<c>solid</c> for the default hairline, or an
        /// object literal carrying its own width and colour (<c>{size:2,color:"#3984E8"}</c>).
        /// Returns false when the component asks for no border at all.
        /// </summary>
        public static bool TryReadBorder(string? raw, out float width, out string? color)
        {
            width = 1f;
            color = null;

            if (string.IsNullOrWhiteSpace(raw)) return false;

            var text = raw.Trim();
            if (text is "false" or "0" or "none") return false;

            // The tag parser hands object values over with the outer braces already stripped
            // (border={size:2,color:'#3984E8'} becomes size:2,color:'#3984E8'); the object form
            // must still be recognized as an object declaration.
            if (!text.StartsWith('{') &&
                (text.Contains("size:", StringComparison.OrdinalIgnoreCase) ||
                 text.Contains("color:", StringComparison.OrdinalIgnoreCase) ||
                 text.Contains("width:", StringComparison.OrdinalIgnoreCase)))
            {
                return TryReadBorder($"{{{text}}}", out width, out color);
            }

            if (text.StartsWith('{'))
            {
                var size = ReadObjectProperty(text, "size") ?? ReadObjectProperty(text, "width");
                if (size != null && float.TryParse(
                        size,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var parsed))
                {
                    if (parsed <= 0) return false;
                    width = Math.Clamp(parsed, 0.5f, 4f);
                }

                color = NormalizeColor(ReadObjectProperty(text, "color"));
                return true;
            }

            return text.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                   text.Equals("solid", StringComparison.OrdinalIgnoreCase) ||
                   text.Equals("1", StringComparison.Ordinal);
        }

        /// <summary>
        /// Normalizes a literal CSS colour so the renderer can draw it: <c>#RGB</c> and <c>#RRGGBB</c>
        /// pass through, translucent <c>rgb()/rgba()</c> values are flattened over white.
        /// Returns null for design tokens ("success", "surface") which the theme resolves.
        /// </summary>
        public static string? NormalizeColor(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;

            var value = raw.Trim().Trim('"', '\'');
            if (value.Length == 0) return null;

            if (value.StartsWith('#'))
            {
                if (value.Length == 4)
                {
                    return $"#{value[1]}{value[1]}{value[2]}{value[2]}{value[3]}{value[3]}";
                }

                return value.Length is 7 or 9 ? value[..7] : value;
            }

            if (value.StartsWith("rgb", StringComparison.OrdinalIgnoreCase) && value.Contains('(') && value.EndsWith(')'))
            {
                var numbers = value[(value.IndexOf('(') + 1)..^1].Split(',');
                if (numbers.Length >= 3 &&
                    int.TryParse(numbers[0].Trim(), out var red) &&
                    int.TryParse(numbers[1].Trim(), out var green) &&
                    int.TryParse(numbers[2].Trim(), out var blue))
                {
                    var alpha = 1d;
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

            return null;
        }

        #endregion

        /// <summary>
        /// Expands an inline item whose text still contains component markup (for example a
        /// <c>&lt;text&gt;</c> wrapper holding a <c>&lt;Link /&gt;</c>) into the nested items it
        /// represents, so no raw tag is ever drawn as text. Plain items come back unchanged.
        /// </summary>
        public static List<InlineItem> ExpandNestedComponents(InlineItem item)
        {
            var single = new List<InlineItem> { item };

            if (item.Markdown != null || string.IsNullOrEmpty(item.Text)) return single;
            if (item.Text.IndexOf('<') < 0) return single;

            var nested = ParseInlineItems(item.Text);
            if (nested.Count == 0) return single;

            // Only worth expanding when the nested parse actually recognised a component;
            // otherwise the component's own styling would be replaced by plain text.
            return nested.Any(child => child.Markdown == null) ? nested : single;
        }

        /// <summary>
        /// Reconstructs the markup of an element's children so nested inline components keep
        /// being understood by the inline parser.
        /// </summary>
        public static string InnerMarkup(ContentNode node)
        {
            var builder = new StringBuilder();

            foreach (var child in node.Children)
            {
                switch (child.Kind)
                {
                    case ContentNodeKind.Text:
                    case ContentNodeKind.CodeBlock:
                        builder.Append(child.Text);
                        break;

                    case ContentNodeKind.Element:
                        builder.Append(ToMarkup(child));
                        break;
                }
            }

            return builder.ToString().Trim();
        }

        private static string ToMarkup(ContentNode element)
        {
            var builder = new StringBuilder();
            builder.Append('<').Append(element.Tag);

            foreach (var attribute in element.Attributes)
            {
                builder.Append(' ').Append(attribute.Key)
                    .Append("=\"").Append(attribute.Value.Replace("\"", "'")).Append('\"');
            }

            var inner = InnerMarkup(element);

            if (inner.Length == 0)
            {
                builder.Append(" />");
            }
            else
            {
                builder.Append('>').Append(inner).Append("</").Append(element.Tag).Append('>');
            }

            return builder.ToString();
        }

        internal static bool TryParseTag(
            string text, int start,
            out Dictionary<string, string> attributes,
            out bool selfClosing,
            out int endIndex)
        {
            attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            selfClosing = false;
            endIndex = -1;

            var i = start + 1;
            // Skip tag name.
            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '-' or '_'))
            {
                i++;
            }

            var quote = '\0';
            var braceDepth = 0;

            while (i < text.Length)
            {
                var c = text[i];

                if (quote != '\0')
                {
                    if (c == '\\' && i + 1 < text.Length)
                    {
                        i += 2;
                        continue;
                    }
                    if (c == quote) quote = '\0';
                    i++;
                    continue;
                }

                if (c is '"' or '\'')
                {
                    quote = c;
                    i++;
                    continue;
                }

                if (c == '{')
                {
                    braceDepth++;
                    i++;
                    continue;
                }

                if (c == '}')
                {
                    braceDepth = Math.Max(0, braceDepth - 1);
                    i++;
                    continue;
                }

                if (c == '>' && braceDepth == 0)
                {
                    // Look back past any whitespace for the self-closing slash.
                    var probe = i - 1;
                    while (probe > start && char.IsWhiteSpace(text[probe])) probe--;

                    selfClosing = probe > start && text[probe] == '/';
                    endIndex = i + 1;
                    return true;
                }

                if (char.IsWhiteSpace(c))
                {
                    i++;
                    continue;
                }

                // Attribute name
                var nameStart = i;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '-' or '_' or ':'))
                {
                    i++;
                }

                if (i == nameStart)
                {
                    i++;
                    continue;
                }

                var name = text[nameStart..i];

                // Skip whitespace around =
                var j = i;
                while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
                if (j < text.Length && text[j] == '=')
                {
                    j++;
                    while (j < text.Length && char.IsWhiteSpace(text[j])) j++;

                    string value;
                    if (j < text.Length && text[j] is '"' or '\'')
                    {
                        var q = text[j];
                        j++;
                        var sb = new StringBuilder();
                        while (j < text.Length && text[j] != q)
                        {
                            if (text[j] == '\\' && j + 1 < text.Length)
                            {
                                sb.Append(text[j + 1]);
                                j += 2;
                                continue;
                            }
                            sb.Append(text[j]);
                            j++;
                        }
                        j++; // closing quote
                        value = sb.ToString();
                    }
                    else if (j < text.Length && text[j] == '{')
                    {
                        var depth = 0;
                        var sb = new StringBuilder();
                        while (j < text.Length)
                        {
                            var cc = text[j];

                            if (cc == '{')
                            {
                                depth++;

                                // Do not keep the outer braces of an expression value.
                                if (depth == 1)
                                {
                                    j++;
                                    continue;
                                }
                            }

                            if (cc == '}')
                            {
                                depth--;
                                if (depth == 0)
                                {
                                    j++;
                                    break;
                                }
                            }

                            sb.Append(cc);
                            j++;
                        }

                        value = sb.ToString().Trim();
                    }
                    else
                    {
                        var valueStart = j;
                        while (j < text.Length && !char.IsWhiteSpace(text[j]) && text[j] != '>' && text[j] != '/')
                        {
                            j++;
                        }
                        value = text[valueStart..j];
                    }

                    attributes[name] = value;
                    i = j;
                }
                else
                {
                    // Boolean attribute
                    attributes[name] = "true";
                    i = j;
                }
            }

            return false;
        }

        private static int FindTernarySplit(string body)
        {
            var quote = '\0';
            var depth = 0;
            for (var i = 0; i < body.Length; i++)
            {
                var c = body[i];
                if (quote != '\0')
                {
                    if (c == '\\' && i + 1 < body.Length) { i++; continue; }
                    if (c == quote) quote = '\0';
                    continue;
                }
                if (c is '"' or '\'') { quote = c; continue; }
                if (c is '(' or '[' or '{') depth++;
                else if (c is ')' or ']' or '}') depth--;
                else if (c == '?' && depth == 0) return i;
            }
            return -1;
        }

        private static (string Then, string Else) SplitBranches(string rest)
        {
            var quote = '\0';
            var depth = 0;
            for (var i = 0; i < rest.Length; i++)
            {
                var c = rest[i];
                if (quote != '\0')
                {
                    if (c == '\\' && i + 1 < rest.Length) { i++; continue; }
                    if (c == quote) quote = '\0';
                    continue;
                }
                if (c is '"' or '\'') { quote = c; continue; }
                if (c is '(' or '[' or '{') depth++;
                else if (c is ')' or ']' or '}') depth--;
                else if (c == ':' && depth == 0)
                {
                    return (rest[..i], rest[(i + 1)..]);
                }
            }
            return (rest, string.Empty);
        }

        private static string Unquote(string value)
        {
            value = value.Trim();
            if (value.Length >= 2 && value[0] == value[^1] && value[0] is '"' or '\'')
            {
                return value[1..^1];
            }
            return value;
        }

        /// <summary>
        /// Recursive-descent parser for block-level markup outside code fences.
        /// Builds a nested node tree so container components keep their children.
        /// </summary>
        private sealed class MarkupTreeParser
        {
            private readonly List<ContentNode> _root = new();
            private readonly Stack<ContentNode> _open = new();

            private List<ContentNode> Current => _open.Count == 0 ? _root : _open.Peek().Children;

            public List<ContentNode> Parse(string segment)
            {
                var i = 0;
                var textStart = 0;

                while (i < segment.Length)
                {
                    // Template directives
                    if (segment[i] == '{')
                    {
                        var ifMatch = IfDirectiveRegex.Match(segment, i);
                        if (ifMatch.Success && ifMatch.Index == i)
                        {
                            FlushText(segment, textStart, i);
                            i = ifMatch.Index + ifMatch.Length;

                            var (thenNodes, elseNodes, endIndex) = ReadConditionalBody(segment, i);
                            i = endIndex;

                            var condition = ifMatch.Groups[1].Value.Trim();
                            var equality = EqualityConditionRegex.Match(condition);
                            var target = Current;

                            if (equality.Success)
                            {
                                // e.g. {#if answer==="A"} - statically the meaningful
                                // information is the correct answer itself.
                                target.Add(new ContentNode
                                {
                                    Kind = ContentNodeKind.AnswerHint,
                                    AnswerValue = equality.Groups[2].Value
                                });
                            }
                            else
                            {
                                // Boolean gate (for example {#if checked}): keep the "then"
                                // content, which carries the answer feedback and explanation.
                                target.AddRange(thenNodes);
                            }

                            textStart = i;
                            continue;
                        }

                        // Other { ... } template expressions: a ternary carries real content
                        // (for example the answer explanation), while state, callbacks and
                        // handler expressions must never leak into the PDF.
                        var close = FindExpressionEnd(segment, i);
                        if (close > 0)
                        {
                            FlushText(segment, textStart, i);

                            var resolved = ResolveTernaries(segment[i..(close + 1)]);
                            if (!string.IsNullOrWhiteSpace(resolved))
                            {
                                Current.Add(new ContentNode
                                {
                                    Kind = ContentNodeKind.Text,
                                    Text = resolved
                                });
                            }

                            i = close + 1;
                            textStart = i;
                            continue;
                        }
                    }

                    if (segment[i] == '<')
                    {
                        var tagMatch = TagNameRegex.Match(segment, i);
                        if (tagMatch.Success && tagMatch.Index == i)
                        {
                            var name = tagMatch.Groups[1].Value;
                            var isClosing = segment[i + 1] == '/';

                            if (isClosing)
                            {
                                // Only known components are treated as markup: an unknown closing
                                // tag is legitimate text (for example an HTML example in prose).
                                if (KnownTags.Contains(name))
                                {
                                    var end = segment.IndexOf('>', i);
                                    if (end > 0)
                                    {
                                        FlushText(segment, textStart, i);
                                        CloseTag(name);
                                        i = end + 1;
                                        textStart = i;
                                        continue;
                                    }
                                }
                            }
                            else if (KnownTags.Contains(name) &&
                                     TryParseTag(segment, i, out var attrs, out var selfClosing, out var tagEnd))
                            {
                                FlushText(segment, textStart, i);

                                var node = new ContentNode
                                {
                                    Kind = ContentNodeKind.Element,
                                    Tag = name,
                                    Attributes = attrs,
                                    Children = new List<ContentNode>()
                                };

                                Current.Add(node);

                                if (!selfClosing)
                                {
                                    _open.Push(node);
                                }

                                i = tagEnd;
                                textStart = i;
                                continue;
                            }
                        }
                    }

                    i++;
                }

                FlushText(segment, textStart, segment.Length);
                return _root;
            }

            /// <summary>
            /// Finds the closing brace of a { ... } expression, respecting quotes and nesting.
            /// </summary>
            private static int FindExpressionEnd(string text, int start)
            {
                var depth = 0;
                var quote = '\0';

                for (var i = start; i < text.Length; i++)
                {
                    var c = text[i];

                    if (quote != '\0')
                    {
                        if (c == '\\' && i + 1 < text.Length)
                        {
                            i++;
                            continue;
                        }

                        if (c == quote) quote = '\0';
                        continue;
                    }

                    if (c is '"' or '\'')
                    {
                        quote = c;
                        continue;
                    }

                    if (c == '{')
                    {
                        depth++;
                        continue;
                    }

                    if (c == '}')
                    {
                        depth--;
                        if (depth == 0) return i;
                    }
                }

                return -1;
            }

            /// <summary>
            /// Pops to the nearest matching open container so slightly
            /// unbalanced markup still produces a usable tree.
            /// </summary>
            private void CloseTag(string name)
            {
                if (_open.Count == 0) return;

                if (string.Equals(_open.Peek().Tag, name, StringComparison.OrdinalIgnoreCase))
                {
                    _open.Pop();
                    return;
                }

                foreach (var open in _open)
                {
                    if (!string.Equals(open.Tag, name, StringComparison.OrdinalIgnoreCase)) continue;

                    while (_open.Count > 0)
                    {
                        var popped = _open.Pop();
                        if (ReferenceEquals(popped, open)) break;
                    }

                    return;
                }
            }

            /// <summary>
            /// Reads then/else branches of a {#if} block starting after the {#if ...} marker.
            /// Returns parsed node lists and the index just past {/if}.
            /// </summary>
            private (List<ContentNode> Then, List<ContentNode> Else, int EndIndex) ReadConditionalBody(string text, int start)
            {
                var thenEnd = -1;
                var elseStart = -1;

                var i = start;
                while (i < text.Length)
                {
                    var ifMatch = IfDirectiveRegex.Match(text, i);
                    var elseIdx = text.IndexOf(ElseDirective, i, StringComparison.Ordinal);
                    var endIdx = text.IndexOf(EndIfDirective, i, StringComparison.Ordinal);

                    var candidates = new List<(int Index, int Length, string Kind)>();
                    if (ifMatch.Success) candidates.Add((ifMatch.Index, ifMatch.Length, "if"));
                    if (elseIdx >= 0) candidates.Add((elseIdx, ElseDirective.Length, "else"));
                    if (endIdx >= 0) candidates.Add((endIdx, EndIfDirective.Length, "end"));

                    if (candidates.Count == 0)
                    {
                        thenEnd = text.Length;
                        i = text.Length;
                        break;
                    }

                    var next = candidates.OrderBy(c => c.Index).First();

                    if (next.Kind == "if")
                    {
                        // Consume a nested conditional whole so its branches do not
                        // bleed into the enclosing one.
                        var nested = ReadConditionalBody(text, next.Index + next.Length);
                        i = nested.EndIndex;
                        continue;
                    }

                    if (next.Kind == "else")
                    {
                        if (elseStart < 0)
                        {
                            thenEnd = next.Index;
                            elseStart = next.Index + next.Length;
                        }

                        i = next.Index + next.Length;
                        continue;
                    }

                    // {/if}
                    if (elseStart < 0)
                    {
                        thenEnd = next.Index;
                        i = next.Index + next.Length;
                        return (new MarkupTreeParser().Parse(text[start..thenEnd]), new List<ContentNode>(), i);
                    }

                    i = next.Index + next.Length;
                    return (
                        new MarkupTreeParser().Parse(text[start..thenEnd]),
                        new MarkupTreeParser().Parse(text[elseStart..next.Index]),
                        i);
                }

                var bodyEnd = thenEnd >= 0 ? thenEnd : text.Length;
                return (new MarkupTreeParser().Parse(text[start..bodyEnd]), new List<ContentNode>(), i);
            }

            private void FlushText(string segment, int start, int end)
            {
                if (end <= start) return;
                var text = segment[start..end];
                if (string.IsNullOrWhiteSpace(text)) return;

                var resolved = ResolveTernaries(text) ?? text;
                if (string.IsNullOrWhiteSpace(resolved)) return;

                Current.Add(new ContentNode
                {
                    Kind = ContentNodeKind.Text,
                    Text = resolved
                });
            }
        }
    }
}
