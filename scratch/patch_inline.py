import io

NL = '\r\n'
path = 'Backend/ChatGptToPdf.API/Services/Helpers/ChatGptContentParser.cs'
s = io.open(path, encoding='utf-8', newline='').read()


def rep(old, new, count=1):
    global s
    old = old.replace('\n', NL)
    new = new.replace('\n', NL)
    assert s.count(old) == count, f'anchor count {s.count(old)} for {old[:70]!r}'
    s = s.replace(old, new, count)


# 1. Public helpers for inline components appearing at block level.
rep('''        internal static bool TryParseTag(''',
'''        /// <summary>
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
                    .Append("=\\"").Append(attribute.Value.Replace("\\"", "'")).Append('\\"');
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

        internal static bool TryParseTag(''')

# 2. Ternary (and other) template expressions at block level: keep their resolved text
#    instead of dropping it.
rep('''                        // Other { ... } template expressions (state, callbacks, ternaries)
                        // must never leak into the PDF.
                        var close = segment.IndexOf('}', i);
                        if (close > 0)
                        {
                            FlushText(segment, textStart, i);
                            i = close + 1;
                            textStart = i;
                            continue;
                        }''',
'''                        // Other { ... } template expressions: a ternary carries real content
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
                        }''')

# 3. Balanced-expression helper.
rep('''            /// <summary>
            /// Pops to the nearest matching open container''',
'''            /// <summary>
            /// Finds the closing brace of a { ... } expression, respecting quotes and nesting.
            /// </summary>
            private static int FindExpressionEnd(string text, int start)
            {
                var depth = 0;
                var quote = '\\0';

                for (var i = start; i < text.Length; i++)
                {
                    var c = text[i];

                    if (quote != '\\0')
                    {
                        if (c == '\\\\' && i + 1 < text.Length)
                        {
                            i++;
                            continue;
                        }

                        if (c == quote) quote = '\\0';
                        continue;
                    }

                    if (c is '"' or '\\'')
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
            /// Pops to the nearest matching open container''')

io.open(path, 'w', encoding='utf-8', newline='').write(s)
print('inline + ternary patched')
