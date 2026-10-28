using System.Text;
using System.Text.RegularExpressions;
using ChatGptToPdf.API.Models.Enums;

namespace ChatGptToPdf.API.Services.Helpers
{
    /// <summary>How strongly the conversation supports a correct answer.</summary>
    public enum QuizEvidenceKind
    {
        /// <summary>"The correct answer is B." / "Option C is correct." / an unambiguous answer key.</summary>
        Explicit,

        /// <summary>An explanation unambiguously establishes the right concept.</summary>
        Explanation
    }

    /// <summary>Confirmation status derived from the evidence hierarchy (levels 1-4).</summary>
    public enum QuizConfidence
    {
        /// <summary>Levels 1-2: the conversation establishes the answer. Display as Correct Answer.</summary>
        Confirmed,

        /// <summary>Level 3: only the question and options exist. Never presented as correct.</summary>
        Unconfirmed,

        /// <summary>Level 4: conflicting or unresolvable evidence. Never presented as confirmed.</summary>
        Ambiguous
    }

    public sealed class QuizOption
    {
        /// <summary>Answer key exactly as given in the conversation ("A", "3", "True").</summary>
        public string Label { get; init; } = string.Empty;

        public string Text { get; init; } = string.Empty;
    }

    /// <summary>
    /// One structured quiz item extracted from the conversation. Detection lives here; the
    /// rendering layer (ConversationHtmlRenderer) only reads this DTO.
    /// </summary>
    public sealed class QuizQuestion
    {
        /// <summary>Message index that carries the question (also the print anchor id).</summary>
        public int AnchorIndex { get; set; }

        /// <summary>Sequential quiz number across the document (1, 2, 3, ...).</summary>
        public int Number { get; set; }

        /// <summary>Question stem as raw markdown, without the lifted option lines.</summary>
        public string StemMarkdown { get; set; } = string.Empty;

        public List<QuizOption> Options { get; } = new();

        /// <summary>True when the message carries component markup: original content is rendered as-is and only the answer panel is appended.</summary>
        public bool HasComponentMarkup { get; set; }

        /// <summary>Confirmed answer key ("B", "3", "True") or null when not confirmed.</summary>
        public string? CorrectAnswerLabel { get; set; }

        /// <summary>Resolved answer text (matched option text, or the prose formulation) or null.</summary>
        public string? CorrectAnswerText { get; set; }

        public QuizEvidenceKind EvidenceKind { get; set; } = QuizEvidenceKind.Explicit;

        public QuizConfidence Confidence { get; set; } = QuizConfidence.Unconfirmed;

        /// <summary>"B vs C" when two statements in the conversation disagree.</summary>
        public string? ConflictNote { get; set; }
    }

    /// <summary>
    /// Detects quiz questions, their options and correct-answer evidence in conversation
    /// messages. A plain regex/heuristic analyzer over extracted text: no AI model, no extra
    /// dependency. It belongs to the detection layer only - it never produces HTML, and it
    /// never invents an answer the source conversation does not establish.
    /// </summary>
    public static class QuizAnswerDetector
    {
        // ------------------------------------------------------------------ question shapes

        /// <summary>One option per line: "A. text", "B) text", "- **C.** text", "3) text", "* 4. text".</summary>
        private static readonly Regex LetterOptionLineRegex = new(
            @"^\s*(?:[-*•]\s*)?(?:\*\*)?(?<mark>[A-Fa-f])[.)\]:]+?(?:\*\*)?\s+(?<text>\S.*?)\s*$",
            RegexOptions.Compiled);

        private static readonly Regex NumberOptionLineRegex = new(
            @"^\s*(?:[-*•]\s*)?(?:\*\*)?(?<mark>[1-9]|10)[.)](?:\*\*)?\s+(?<text>\S.*?)\s*$",
            RegexOptions.Compiled);

        /// <summary>Stem shape that makes a run of option-like lines a quiz question rather than headings or a plain list.</summary>
        private static readonly Regex QuestionishRegex = new(
            @"(\?|true\s+or\s+false|true\s*/\s*false|quiz|choose\s+the|select\s+the|which\s+of\s+the\s+following|answer\s+the\s+question|correct\s+answer)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>Single-line quizzes: "...? A) x B) y C) z D) w" - three or more option starts on one line.</summary>
        private static readonly Regex InlineOptionStartRegex = new(
            @"(?<![A-Za-z0-9])(?<mark>[A-F])[.)]\s*",
            RegexOptions.Compiled);

        private static readonly Regex TrueFalseRegex = new(
            @"\btrue\s+or\s+false\b|\btrue\s*/\s*false\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex CodeFenceRegex = new(@"^\s*```", RegexOptions.Compiled);

        private static readonly Regex BlankLineRegex = new(@"^\s*$", RegexOptions.Compiled);

        // ------------------------------------------------------------------ answer statements

        /// <summary>Explicit letter/number confirmations, strongest wording first.</summary>
        private static readonly Regex[] ExplicitKeyPatterns =
        {
            new(@"\bcorrect\s+answer\s*(?:is|was|:)?\s*[:\-]?\s*(?:option\s*)?(?<key>[A-Fa-f])\b(?![a-zA-Z])", RegexOptions.Compiled | RegexOptions.IgnoreCase),
            new(@"\bcorrect\s+answer(?:\s+(?:for|of|to)\s+(?:the\s*)?[^.\n]{0,20}?)?\s*(?:is|was)\s*[:\-]?\s*(?:option\s*)?(?<key>[A-Fa-f])\b(?![a-zA-Z])", RegexOptions.Compiled | RegexOptions.IgnoreCase),
            new(@"\boption\s*(?<key>[A-Fa-f])\b(?![a-zA-Z])(?:\([^)]{1,80}\))?\s*(?:is|was)\s*(?:the\s*)?correct\b", RegexOptions.Compiled | RegexOptions.IgnoreCase),
            new(@"\b(?:the\s*)?answer\s*(?:is|was)\s*[:\-]?\s*(?:option\s*)?(?<key>[A-Fa-f])\b(?![a-zA-Z])", RegexOptions.Compiled | RegexOptions.IgnoreCase),
            new(@"\b(?<key>[A-Fa-f])\b(?![a-zA-Z])\s*(?:\([^)]{1,80}\))?\s+is\s+the\s+correct\b", RegexOptions.Compiled | RegexOptions.IgnoreCase),
            new(@"\bcorrect\s+(?:choice|selection|response)\s+is\s*[:\-]?\s*(?:option\s*)?(?<key>[A-Fa-f])\b(?![a-zA-Z])", RegexOptions.Compiled | RegexOptions.IgnoreCase),
            new(@"\banswer\s+key\s*[:\-]?\s*(?<key>[A-Fa-f0-9])\b(?![a-zA-Z0-9])", RegexOptions.Compiled | RegexOptions.IgnoreCase)
        };

        /// <summary>"Governance, Risk and Compliance is the correct expansion of GRC." Prose verdict resolved against options.</summary>
        private static readonly Regex SubjectIsCorrectPattern = new(
            @"(?<claim>[A-Z][^\n?!]{2,80}?)\s+is\s+(?:the\s+)?correct\b",
            RegexOptions.Compiled);

        /// <summary>"The correct answer is Governance, Risk and Compliance." Prose formulation of the answer key.</summary>
        private static readonly Regex CorrectAnswerProsePattern = new(
            @"\bcorrect\s+answer\s*(?:is|:)\s*[:\-]?\s*(?:option\s*)?(?:\*\*)?(?<claim>[^.\n?]{2,80})",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex TrueFalseAnswerPattern = new(
            @"\b(?:correct\s+answer|answer|statement|sentence|claim)\s+(?:is|was)\s+(?<key>true|false)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>Messages that open with the verdict itself: "False - cost depends on ...". Only emit when a verdict marker or end of line follows, so prose that merely starts with the word stays untouched.</summary>
        private static readonly Regex TrueFalseLeadPattern = new(
            @"(?m)^[ \t]*(?<key>true|false)\b[ \t]*(?:[—–\-:]|$)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>Text immediately before a match that marks it as a negation ("Option A is not correct") - the option was wrong, not confirmed.</summary>
        private static readonly Regex NegationRegex = new(
            @"\b(not|n't|incorrect|wrong|no,)\s*(?:[^.\n]{0,24})$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // ------------------------------------------------------------------ public API

        /// <summary>
        /// Builds the quiz map for a conversation (key = message index carrying the question).
        /// Returns an empty map for non-quiz conversations: ordinary conversational questions
        /// are never converted into quiz items.
        /// </summary>
        public static IReadOnlyDictionary<int, QuizQuestion> Analyze(IReadOnlyList<ChatMessage> messages)
        {
            var map = new Dictionary<int, QuizQuestion>();
            if (messages.Count == 0) return map;

            var questions = new List<QuizQuestion>();

            for (var i = 0; i < messages.Count; i++)
            {
                var raw = messages[i].Content ?? string.Empty;
                if (raw.Length > 6000) continue; // quiz stems are short; skips oversized dumps cheaply

                var hasMarkup = ChatGptContentParser.ContainsComponentMarkup(raw);
                var text = StripTags(raw);

                var question = TryBuildQuestion(text, i, hasMarkup);
                if (question == null) continue;

                map[i] = question;
                questions.Add(question);
            }

            AssignEvidence(messages, questions);

            var number = 0;
            foreach (var question in questions)
            {
                question.Number = ++number;
            }

            return map;
        }

        // ------------------------------------------------------------------ question extraction

        private static QuizQuestion? TryBuildQuestion(string text, int anchorIndex, bool hasMarkup)
        {
            var lines = text.Split('\n');

            // Options on their own lines, outside code fences
            var candidates = new List<(int LineIndex, QuizOption Option)>();
            var inFence = false;
            for (var i = 0; i < lines.Length; i++)
            {
                if (CodeFenceRegex.IsMatch(lines[i]))
                {
                    inFence = !inFence;
                    continue;
                }

                if (inFence) continue;

                var option = ParseOptionLine(lines[i]);
                if (option != null) candidates.Add((i, option));
            }

            if (candidates.Count >= 2 && BuildsConsecutiveKeySequence(candidates))
            {
                var stem = BuildStem(lines, candidates[0].LineIndex);
                if (QuestionishRegex.IsMatch(stem))
                {
                    var question = Create(anchorIndex, hasMarkup, stem);
                    foreach (var (_, option) in candidates) question.Options.Add(option);
                    return question;
                }
            }

            // true/false without an explicit option list
            if (candidates.Count < 2 && TrueFalseRegex.IsMatch(text))
            {
                var stem = BuildProseStem(lines);
                if (QuestionishRegex.IsMatch(stem))
                {
                    var question = Create(anchorIndex, hasMarkup, stem);
                    question.Options.Add(new QuizOption { Label = "True", Text = "True" });
                    question.Options.Add(new QuizOption { Label = "False", Text = "False" });
                    return question;
                }
            }

            // single-line quiz: "...? A) first B) second C) third D) fourth"
            if (candidates.Count < 2)
            {
                var inline = TryBuildInlineQuestion(lines, anchorIndex, hasMarkup);
                if (inline != null) return inline;
            }

            return null;
        }

        private static QuizQuestion Create(int anchorIndex, bool hasMarkup, string stem) => new()
        {
            AnchorIndex = anchorIndex,
            HasComponentMarkup = hasMarkup,
            StemMarkdown = stem
        };

        private static QuizOption? ParseOptionLine(string line)
        {
            var letter = LetterOptionLineRegex.Match(line);
            if (letter.Success)
            {
                return new QuizOption
                {
                    Label = char.ToUpperInvariant(letter.Groups["mark"].Value[0]).ToString(),
                    Text = letter.Groups["text"].Value.Trim()
                };
            }

            var number = NumberOptionLineRegex.Match(line);
            if (number.Success)
            {
                return new QuizOption
                {
                    Label = number.Groups["mark"].Value,
                    Text = number.Groups["text"].Value.Trim()
                };
            }

            return null;
        }

        /// <summary>Options must form A-B-C(-D) or 1-2-3(4): stray single markers are headings, not option syntax.</summary>
        private static bool BuildsConsecutiveKeySequence(List<(int LineIndex, QuizOption Option)> candidates)
        {
            var labels = candidates.Select(c => c.Option.Label).ToList();

            var lettersOk = labels.Count >= 2 &&
                            labels[0] == "A" &&
                            labels.All(label => label.Length == 1) &&
                            labels[0][0] <= 'F' &&
                            labels.Zip(labels.Skip(1), (a, b) => b[0] - a[0]).All(delta => delta == 1);

            var numbers = labels
                .Where(label => label.Length == 1)
                .Select(label => (int)(label[0] - '0'))
                .ToList();
            var numbersOk = numbers.Count >= 3 &&
                            numbers.Count == labels.Count &&
                            numbers[0] == 1 &&
                            numbers.Zip(numbers.Skip(1), (a, b) => b - a).All(delta => delta == 1);

            return lettersOk || numbersOk;
        }

        /// <summary>Question stem: everything before the first option line.</summary>
        private static string BuildStem(string[] lines, int firstOptionLine)
        {
            var builder = new StringBuilder();
            for (var i = 0; i < firstOptionLine; i++) builder.Append(lines[i]).Append('\n');
            return builder.ToString().TrimEnd();
        }

        private static string BuildProseStem(string[] lines)
        {
            var builder = new StringBuilder();
            foreach (var line in lines)
            {
                if (BlankLineRegex.IsMatch(line)) continue;
                builder.Append(line.Trim()).Append(' ');
            }
            return builder.ToString().Trim();
        }

        private static QuizQuestion? TryBuildInlineQuestion(string[] lines, int anchorIndex, bool hasMarkup)
        {
            string? line = null;
            var bestResult = 0;
            foreach (var candidate in lines)
            {
                if (CodeFenceRegex.IsMatch(candidate)) continue;
                var count = InlineOptionStartRegex.Matches(candidate).Count;
                if (count >= 3 && count > bestResult)
                {
                    line = candidate;
                    bestResult = count;
                }
            }

            if (line == null) return null;

            var matches = InlineOptionStartRegex.Matches(line);
            var ordered = matches.Cast<Match>()
                .Select(m => new { Label = m.Groups["mark"].Value, Position = m.Index })
                .OrderBy(x => x.Position)
                .ToList();

            // Labels must form a consecutive run starting at A for this to be option syntax.
            if (ordered[0].Label != "A") return null;
            for (var i = 0; i < ordered.Count; i++)
            {
                if (ordered[i].Label[0] != 'A' + i) return null;
            }

            var stem = line[..ordered[0].Position].Trim();
            if (stem.Length < 8 || !QuestionishRegex.IsMatch(stem)) return null;

            var question = Create(anchorIndex, hasMarkup, stem);
            for (var i = 0; i < ordered.Count; i++)
            {
                var length = ordered[i].Position == line.Length
                    ? 0
                    : InlineOptionStartRegex.Match(line[ordered[i].Position..]).Length;
                var start = ordered[i].Position + length;
                var end = i + 1 < ordered.Count ? ordered[i + 1].Position : line.Length;
                if (end <= start) continue;
                var optionText = line[start..end].Trim();
                if (optionText.Length == 0) continue;
                question.Options.Add(new QuizOption { Label = ordered[i].Label, Text = optionText });
            }

            return question.Options.Count >= 3 ? question : null;
        }

        // ------------------------------------------------------------------ evidence scanning

        private static void AssignEvidence(IReadOnlyList<ChatMessage> messages, List<QuizQuestion> questions)
        {
            if (questions.Count == 0) return;

            for (var i = 0; i < messages.Count; i++)
            {
                var raw = StripTags(messages[i].Content ?? string.Empty);
                if (raw.Length == 0) continue;

                var statements = CollectStatements(raw);
                if (statements.Count == 0) continue;

                // Ambiguous items never consume further statements; anything else may be
                // re-opened by a correction or confirmed again by a grouped review.
                var candidates = questions
                    .Where(question => question.AnchorIndex < i &&
                                       question.Confidence != QuizConfidence.Ambiguous)
                    .ToList();
                if (candidates.Count == 0) continue;

                if (statements.Count == 1)
                {
                    // The reply (or later correction) belongs to the most recent open question
                    // it can actually resolve against; otherwise the statement is abandoned.
                    var target = Enumerable.Reverse(candidates).FirstOrDefault(
                                     question => CanResolve(question, statements[0].Key));
                    if (target != null) Apply(target, statements[0]);
                }
                else
                {
                    // A grouped review: statements map to open questions in conversation order.
                    foreach (var statement in statements)
                    {
                        var next = candidates.FirstOrDefault(
                                       question => question.Confidence == QuizConfidence.Unconfirmed &&
                                                   CanResolve(question, statement.Key));
                        if (next == null) break;
                        Apply(next, statement);
                    }
                }
            }
        }

        private static void Apply(QuizQuestion question, (string Key, QuizEvidenceKind Kind) statement)
        {
            var rawKey = statement.Key.Trim();
            var isLetterKey = rawKey.Length == 1;
            var isTrueFalse = rawKey is "True" or "False" or "true" or "false" or "TRUE" or "FALSE";

            QuizOption? resolvedOption;

            if (question.Options.Count > 0)
            {
                if (isLetterKey || isTrueFalse)
                {
                    resolvedOption = question.Options.FirstOrDefault(option =>
                        option.Label.Equals(rawKey, StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    // Prose must actually resolve against one of the options. An unmapped
                    // phrase never confirms an answer to an option quiz.
                    resolvedOption = ResolveProseAgainstOptions(question, rawKey);
                }

                if (resolvedOption == null)
                {
                    return; // cannot present an answer that does not resolve against the options
                }

                var newLabel = resolvedOption.Label;
                var newText = resolvedOption.Text;

                if (question.Confidence == QuizConfidence.Confirmed &&
                    !KeysEquivalent(question.CorrectAnswerLabel, newLabel, question.CorrectAnswerText, newText))
                {
                    // Level 4: conflicting evidence. Never silently pick one answer.
                    question.ConflictNote = $"{question.CorrectAnswerLabel ?? question.CorrectAnswerText} vs {newLabel}";
                    question.Confidence = QuizConfidence.Ambiguous;
                    question.CorrectAnswerLabel = null;
                    question.CorrectAnswerText = null;
                    return;
                }

                question.CorrectAnswerLabel = newLabel;
                question.CorrectAnswerText = newText;
                question.Confidence = QuizConfidence.Confirmed;
            }
            else
            {
                // Question without extractable options: only explicit prose answers can confirm it.
                if (isLetterKey || isTrueFalse || rawKey.Length < 3)
                {
                    return; // bare keys mean nothing when no options exist to resolve them
                }

                var proseAnswer = NormalizeProse(rawKey);

                if (question.Confidence == QuizConfidence.Confirmed &&
                    !string.Equals(question.CorrectAnswerText, proseAnswer, StringComparison.OrdinalIgnoreCase))
                {
                    question.ConflictNote = $"{question.CorrectAnswerText} vs {proseAnswer}";
                    question.Confidence = QuizConfidence.Ambiguous;
                    question.CorrectAnswerText = null;
                    return;
                }

                question.CorrectAnswerText = proseAnswer;
                question.Confidence = QuizConfidence.Confirmed;
            }

            if (statement.Kind == QuizEvidenceKind.Explanation &&
                question.EvidenceKind != QuizEvidenceKind.Explanation)
            {
                question.EvidenceKind = QuizEvidenceKind.Explanation;
            }
        }

        /// <summary>A statement may only open a question it can resolve against: a True/False key never answers a letter quiz, and an unmatched phrase never invents an option.</summary>
        private static bool CanResolve(QuizQuestion question, string key)
        {
            if (question.Confidence == QuizConfidence.Ambiguous) return false;

            if (question.Options.Count > 0)
            {
                var rawKey = key.Trim();
                var isLetterKey = rawKey.Length == 1;
                var isTrueFalse = rawKey is "True" or "False" or "true" or "false" or "TRUE" or "FALSE";

                if (isLetterKey || isTrueFalse)
                {
                    return question.Options.Any(option =>
                        option.Label.Equals(rawKey, StringComparison.OrdinalIgnoreCase));
                }

                return ResolveProseAgainstOptions(question, rawKey) != null;
            }

            // Option-less questions accept only explicit prose formulations.
            return !key.Trim().StartsWith("True", StringComparison.OrdinalIgnoreCase) &&
                   !key.Trim().StartsWith("False", StringComparison.OrdinalIgnoreCase);
        }

        private static bool KeysEquivalent(string? labelA, string? labelB, string? textA, string? textB)
        {
            if (!string.IsNullOrEmpty(labelA) && !string.IsNullOrEmpty(labelB))
            {
                return labelA.Equals(labelB, StringComparison.OrdinalIgnoreCase);
            }

            if (!string.IsNullOrEmpty(textA) && !string.IsNullOrEmpty(textB))
            {
                return textA.TrimEnd('.').Equals(textB.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);
            }

            return false;
        }

        private static List<(string Key, QuizEvidenceKind Kind)> CollectStatements(string raw)
        {
            var statements = new List<(string Key, QuizEvidenceKind Kind)>();

            foreach (var pattern in ExplicitKeyPatterns)
            {
                foreach (Match match in pattern.Matches(raw))
                {
                    if (NegationRegex.IsMatch(raw[Math.Max(0, match.Index - 14)..match.Index])) continue;

                    statements.Add((match.Groups["key"].Value, QuizEvidenceKind.Explicit));
                }
            }

            foreach (Match match in TrueFalseAnswerPattern.Matches(raw))
            {
                if (NegationRegex.IsMatch(raw[Math.Max(0, match.Index - 14)..match.Index])) continue;
                statements.Add((match.Groups["key"].Value, QuizEvidenceKind.Explicit));
            }

            foreach (Match match in TrueFalseLeadPattern.Matches(raw))
            {
                if (NegationRegex.IsMatch(raw[Math.Max(0, match.Index - 14)..match.Index])) continue;
                statements.Add((match.Groups["key"].Value, QuizEvidenceKind.Explicit));
            }

            foreach (Match match in CorrectAnswerProsePattern.Matches(raw))
            {
                var claim = match.Groups["claim"].Value.Trim();
                if (NegationRegex.IsMatch(raw[Math.Max(0, match.Index - 14)..match.Index])) continue;

                // "The correct answer is: B) Webpack" - a lone letter key, not prose.
                var letter = Regex.Match(claim, @"^([A-Fa-f])\)?\s*[\s:—–\-]");
                if (letter.Success && claim.Length <= 4)
                {
                    statements.Add((letter.Groups[1].Value, QuizEvidenceKind.Explicit));
                    continue;
                }

                statements.Add((claim.TrimEnd('.', ',', ';', ':'), QuizEvidenceKind.Explicit));
            }

            foreach (Match match in SubjectIsCorrectPattern.Matches(raw))
            {
                var claim = match.Groups["claim"].Value.Trim();
                if (claim.StartsWith("answer", StringComparison.OrdinalIgnoreCase)) continue;
                if (claim.StartsWith("the", StringComparison.OrdinalIgnoreCase) && claim.Split(' ').Length <= 2) continue;
                if (NegationRegex.IsMatch(raw[Math.Max(0, match.Index - 24)..match.Index])) continue;
                statements.Add((claim.TrimEnd('.', ',', ';', ':'), QuizEvidenceKind.Explanation));
            }

            // One fact often matches two patterns ("the correct answer is" + letter + prose
            // tail): collapse duplicates so statement counts stay meaningful.
            var distinct = new List<(string Key, QuizEvidenceKind Kind)>();
            foreach (var statement in statements)
            {
                var normalizedStatement = statement.Key.Trim().TrimEnd('.', ',', ':', ')');
                var duplicate = distinct.Exists(existing =>
                    existing.Kind == statement.Kind &&
                    existing.Key.Trim().TrimEnd('.', ',', ':', ')')
                        .Equals(normalizedStatement, StringComparison.OrdinalIgnoreCase));
                if (!duplicate) distinct.Add(statement);
            }

            return distinct;
        }

        /// <summary>Matches prose against option text (option text appearing at the start of the claim).</summary>
        private static QuizOption? ResolveProseAgainstOptions(QuizQuestion question, string claim)
        {
            var normalizedClaim = CollapseWhitespace(claim).TrimEnd('.')
                .Trim('\"', '\'', '*', '_', '`', '\u201c', '\u201d', '\u2018', '\u2019');
            if (normalizedClaim.Length < 3) return null;

            QuizOption? best = null;
            var bestLength = 0;
            foreach (var option in question.Options)
            {
                var optionText = CollapseWhitespace(option.Text).TrimEnd('.').Trim();
                if (optionText.Length < 3) continue;

                if (normalizedClaim.StartsWith(optionText, StringComparison.OrdinalIgnoreCase) &&
                    optionText.Length > bestLength)
                {
                    best = option;
                    bestLength = optionText.Length;
                }
            }

            return best;
        }

        private static string NormalizeProse(string text)
        {
            var value = CollapseWhitespace(text).Trim().TrimEnd('.');
            return value.Length > 160 ? value[..157] + "..." : value;
        }

        private static string CollapseWhitespace(string text) =>
            Regex.Replace(text ?? string.Empty, @"\s+", " ");

        private static string StripTags(string text) => InlineTagTextStripper.StripToPrintableText(text ?? string.Empty);
    }
}
