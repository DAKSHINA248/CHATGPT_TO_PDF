import io

NL = '\r\n'
path = 'Backend/ChatGptToPdf.API/Services/Helpers/MarkdownPdfHelper.cs'
s = io.open(path, encoding='utf-8', newline='').read()

# ---------------------------------------------------------------- (a) entry point
old_entry = '''        public static void RenderMarkdown(ColumnDescriptor column, string markdown, MarkdownTheme? theme = null)
        {
            if (string.IsNullOrWhiteSpace(markdown)) return;

            theme ??= MarkdownTheme.ChatGPT;
            if (LayoutTagRegex.IsMatch(markdown))
            {
                RenderChatGptLayout(column, markdown, theme);
                return;
            }

            markdown = ChatParserHelper.NormalizeChatGptLayoutMarkup(markdown);
            var blocks = SplitIntoBlocks(markdown);
'''.replace('\n', NL)

new_entry = '''        public static void RenderMarkdown(
            ColumnDescriptor column,
            string markdown,
            MarkdownTheme? theme = null,
            PdfRenderContext? context = null)
        {
            if (string.IsNullOrWhiteSpace(markdown)) return;

            theme ??= MarkdownTheme.ChatGPT;

            // Anything carrying component markup (or referencing an image) goes through the
            // component pipeline so nothing is ever printed as a declaration.
            if (ChatGptContentParser.ContainsComponentMarkup(markdown) || ContainsStandaloneImage(markdown))
            {
                RenderChildrenIntoColumn(column, ChatGptContentParser.Parse(markdown), theme, context, false, 6f);
                return;
            }

            RenderMarkdownBlocks(column, markdown, theme, context);
        }

        private static bool ContainsStandaloneImage(string markdown) =>
            !string.IsNullOrEmpty(markdown) && StandaloneImageRegex.IsMatch(markdown);

        /// <summary>
        /// Plain markdown rendering: text, headings, lists, tables, quotes and code fences.
        /// Inline components that survive into a block run are flattened to text first.
        /// </summary>
        private static void RenderMarkdownBlocks(
            ColumnDescriptor column,
            string markdown,
            MarkdownTheme theme,
            PdfRenderContext? context)
        {
            markdown = FlattenInlineComponents(ChatParserHelper.NormalizeChatGptLayoutMarkup(markdown));
            var blocks = SplitIntoBlocks(markdown);
'''.replace('\n', NL)

assert s.count(old_entry) == 1
s = s.replace(old_entry, new_entry, 1)

# ---------------------------------------------------------------- (b) inline spans
start_marker = '        private static void RenderInlineSpans(TextDescriptor textDescriptor, string text, MarkdownTheme theme)'
end_marker = '        private static readonly Regex LayoutTagRegex = new('
start = s.index(start_marker)
end = s.index(end_marker)

new_spans = '''        private static void RenderInlineSpans(
            TextDescriptor textDescriptor,
            string text,
            MarkdownTheme theme,
            Action<TextSpanDescriptor>? decorate = null)
        {
            var parts = InlineTokenRegex.Split(text);

            TextSpanDescriptor Span(string value)
            {
                var span = textDescriptor.Span(value);
                decorate?.Invoke(span);
                return span;
            }

            foreach (var part in parts)
            {
                if (string.IsNullOrEmpty(part)) continue;

                if (part.StartsWith("***") && part.EndsWith("***") && part.Length > 6)
                {
                    var inner = part.Substring(3, part.Length - 6);
                    Span(inner).Bold().Italic();
                }
                else if (part.StartsWith("**") && part.EndsWith("**") && part.Length > 4)
                {
                    var inner = part.Substring(2, part.Length - 4);
                    Span(inner).Bold().FontColor(theme.TextPrimary);
                }
                else if (part.StartsWith("~~") && part.EndsWith("~~") && part.Length > 4)
                {
                    var inner = part.Substring(2, part.Length - 4);
                    Span(inner).Strikethrough().FontColor(theme.TextMuted);
                }
                else if (part.StartsWith("*") && part.EndsWith("*") && part.Length > 2)
                {
                    var inner = part.Substring(1, part.Length - 2);
                    Span(inner).Italic();
                }
                else if (part.StartsWith("`") && part.EndsWith("`") && part.Length > 2)
                {
                    var inner = part.Substring(1, part.Length - 2);
                    Span($" {inner} ")
                        .FontFamily(CodeFonts)
                        .FontSize(9.5f)
                        .FontColor(theme.InlineCodeText)
                        .BackgroundColor(theme.InlineCodeBg);
                }
                else if (part.StartsWith("![") && part.Contains("](") && part.EndsWith(")"))
                {
                    // Inline images cannot be embedded mid-sentence: keep the caption text.
                    var imageMatch = ImageTokenRegex.Match(part);
                    if (imageMatch.Success)
                    {
                        var alt = imageMatch.Groups[1].Value;
                        Span(string.IsNullOrWhiteSpace(alt) ? "image" : alt).Italic().FontColor(theme.TextMuted);
                    }
                    else
                    {
                        Span(part);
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
                            textDescriptor.Hyperlink(url, label).Underline().FontColor(theme.PrimaryDark);
                        }
                        else
                        {
                            Span(label).Underline().FontColor(theme.PrimaryDark);
                        }
                    }
                    else
                    {
                        Span(part);
                    }
                }
                else
                {
                    Span(part);
                }
            }
        }

        private static readonly Regex LinkTokenRegex = new(
            @"^\\[([^\\]]+)\\]\\(([^)]+)\\)$",
            RegexOptions.Compiled);

        private static readonly Regex ImageTokenRegex = new(
            @"^!\\[([^\\]]*)\\]\\(([^)]+)\\)$",
            RegexOptions.Compiled);

        /// <summary>
        /// Only absolute http(s) links become clickable; anything else stays plain styled text.
        /// </summary>
        private static string? NormalizeLinkUrl(string raw)
        {
            var url = System.Net.WebUtility.HtmlDecode(raw).Trim();

            if (url.StartsWith('<') && url.EndsWith('>'))
            {
                url = url[1..^1].Trim();
            }

            return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                   (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                ? uri.ToString()
                : null;
        }

'''.replace('\n', NL)

s = s[:start] + new_spans + s[end:]

# ---------------------------------------------------------------- (c) drop the legacy layout renderer
legacy_start = '        private static readonly Regex LayoutTagRegex = new('
legacy_end = '        private static List<MarkdownBlock> SplitIntoBlocks(string markdown)'
ls = s.index(legacy_start)
le = s.index(legacy_end)
s = s[:ls] + s[le:]

# ---------------------------------------------------------------- (d) append the component renderer
region = io.open('scratch/renderer_region.cs.txt', encoding='utf-8', newline='').read()
region = region.replace('\r\n', '\n').replace('\n', NL)

tail_inner = '    }' + NL + '}' + NL
assert s.endswith(tail_inner), repr(s[-40:])
s = s[:-len(tail_inner)] + region + tail_inner

io.open(path, 'w', encoding='utf-8', newline='').write(s)
print('markdown helper patched')
