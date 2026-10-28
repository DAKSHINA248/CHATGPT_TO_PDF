import io

p = 'Backend/ChatGptToPdf.API/Services/Helpers/ChatGptContentParser.cs'
s = io.open(p, encoding='utf-8', newline='').read()

marker = '        private sealed class MarkupTreeParser'
start = s.index(marker)
# Trim back over the doc comment preceding the class.
comment = '        /// <summary>\n        /// Recursive-descent parser'
if s.rfind(comment, 0, start) != -1:
    start = s.rfind(comment, 0, start)

tail = '''        /// <summary>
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
                                    AnswerValue = equality.Groups[1].Value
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

                        // Other { ... } template expressions (state, callbacks, ternaries)
                        // must never leak into the PDF.
                        var close = segment.IndexOf('}', i);
                        if (close > 0)
                        {
                            FlushText(segment, textStart, i);
                            i = close + 1;
                            textStart = i;
                            continue;
                        }
                    }

                    if (segment[i] == '<')
                    {
                        var tagMatch = TagNameRegex.Match(segment, i);
                        if (tagMatch.Success)
                        {
                            var name = tagMatch.Groups[1].Value;
                            var isClosing = segment[i + 1] == '/';

                            if (isClosing)
                            {
                                var end = segment.IndexOf('>', i);
                                if (end > 0)
                                {
                                    FlushText(segment, textStart, i);

                                    if (KnownTags.Contains(name))
                                    {
                                        CloseTag(name);
                                    }

                                    i = end + 1;
                                    textStart = i;
                                    continue;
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
'''

s = s[:start] + tail.replace('\n', '\r\n')
io.open(p, 'w', encoding='utf-8', newline='').write(s)
print('tree parser rewritten')
