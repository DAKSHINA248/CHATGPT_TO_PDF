using System;
using System.Collections.Generic;
using System.Text;

namespace ChatGptToPdf.API.Services.Extraction
{
    /// <summary>
    /// Merges the messages seen in overlapping viewports into one ordered conversation.
    ///
    /// Two kinds of identity are used:
    /// 1. The provider's own stable key (message id, turn id, transcript row id) when the page
    ///    exposes one.
    /// 2. Content alignment when it does not: the incoming pass is walked against the collected
    ///    list from an anchor, and each matching occurrence is consumed at most once. Identical
    ///    text is therefore kept as separate messages when it really occurs twice, and a message
    ///    that is re-rendered in an overlapping viewport is merged instead of duplicated.
    ///
    /// The collected order is the discovery order, which is the transcript order: a message is
    /// inserted at the point where the current pass reaches it, never sorted afterwards.
    /// </summary>
    internal sealed class TranscriptMerger
    {
        private const int SearchWindow = 80;
        private const int MaxIdLength = 100;

        private sealed class Entry
        {
            public string? StableKey;
            public string Role = string.Empty;
            public string Content = string.Empty;
            public string Normalized = string.Empty;
            public DateTime? Timestamp;
            public string Id = string.Empty;
        }

        private readonly List<Entry> _entries = new();
        private readonly Dictionary<string, int> _byStableKey = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _occurrences = new(StringComparer.Ordinal);

        public int Count => _entries.Count;

        /// <summary>Turns read across all passes (before de-duplication).</summary>
        public int Observed { get; private set; }

        /// <summary>Turns that were already collected and merged into an existing message.</summary>
        public int DuplicatesMerged { get; private set; }

        /// <summary>Messages whose content grew after the first capture (streaming/re-render).</summary>
        public int Updated { get; private set; }

        public IReadOnlyList<TranscriptTurn> Turns
        {
            get
            {
                var turns = new List<TranscriptTurn>(_entries.Count);
                foreach (var entry in _entries)
                {
                    turns.Add(new TranscriptTurn(entry.Id, entry.Role, entry.Content, entry.Timestamp));
                }

                return turns;
            }
        }

        /// <summary>
        /// Merges one rendered pass. Returns how many new messages it added.
        /// </summary>
        public int MergePass(IReadOnlyList<TranscriptTurn>? pass)
        {
            if (pass == null || pass.Count == 0)
            {
                return 0;
            }

            var added = 0;
            var changed = false;
            var cursor = AnchorFor(pass[0]);

            foreach (var turn in pass)
            {
                Observed++;

                var stableKey = NormalizeKey(turn.Key);
                var role = (turn.Role ?? string.Empty).Trim().ToLowerInvariant();
                var normalized = Normalize(turn.Content);

                if (normalized.Length == 0 || role.Length == 0)
                {
                    continue;
                }

                var found = -1;
                var limit = Math.Min(_entries.Count, cursor + SearchWindow);
                for (var index = cursor; index < limit; index++)
                {
                    if (Matches(_entries[index], stableKey, role, normalized))
                    {
                        found = index;
                        break;
                    }
                }

                if (found < 0 && stableKey != null && _byStableKey.TryGetValue(stableKey, out var known))
                {
                    found = known;
                }

                if (found >= 0)
                {
                    cursor = found + 1;
                    if (MergeContent(_entries[found], turn, normalized))
                    {
                        changed = true;
                    }

                    DuplicatesMerged++;
                    continue;
                }

                var entry = new Entry
                {
                    StableKey = stableKey,
                    Role = role,
                    Content = turn.Content,
                    Normalized = normalized,
                    Timestamp = turn.Timestamp
                };
                entry.Id = NextId(stableKey, role, normalized);

                _entries.Insert(cursor, entry);
                cursor++;
                added++;
                changed = true;
            }

            if (changed)
            {
                RebuildIndex();
            }

            return added;
        }

        /// <summary>
        /// Finds where a pass starts in the collected list. A downward scroll pass starts near
        /// the end, an upward (rewind) pass starts at the beginning.
        /// </summary>
        private int AnchorFor(TranscriptTurn first)
        {
            if (_entries.Count == 0)
            {
                return 0;
            }

            var stableKey = NormalizeKey(first.Key);
            var role = (first.Role ?? string.Empty).Trim().ToLowerInvariant();
            var normalized = Normalize(first.Content);
            var start = Math.Max(0, _entries.Count - (SearchWindow * 2));

            for (var index = start; index < _entries.Count; index++)
            {
                if (Matches(_entries[index], stableKey, role, normalized))
                {
                    return index;
                }
            }

            return 0;
        }

        private static bool Matches(Entry entry, string? stableKey, string role, string normalized)
        {
            if (stableKey != null && entry.StableKey != null)
            {
                return string.Equals(entry.StableKey, stableKey, StringComparison.Ordinal);
            }

            if (stableKey == null && entry.StableKey == null)
            {
                return string.Equals(entry.Role, role, StringComparison.Ordinal) &&
                       string.Equals(entry.Normalized, normalized, StringComparison.Ordinal);
            }

            return false;
        }

        /// <summary>
        /// A streaming or re-rendered message can be captured while it is still short. The
        /// longest capture is the complete one.
        /// </summary>
        private bool MergeContent(Entry entry, TranscriptTurn turn, string normalized)
        {
            if (turn.Content.Length <= entry.Content.Length)
            {
                return false;
            }

            entry.Content = turn.Content;
            entry.Normalized = normalized;
            entry.Timestamp ??= turn.Timestamp;
            Updated++;
            return true;
        }

        private void RebuildIndex()
        {
            _byStableKey.Clear();
            for (var index = 0; index < _entries.Count; index++)
            {
                var key = _entries[index].StableKey;
                if (key != null && !_byStableKey.ContainsKey(key))
                {
                    _byStableKey[key] = index;
                }
            }
        }

        /// <summary>
        /// A stable unique message id: the provider key when there is one, otherwise a content
        /// fingerprint with an occurrence counter, so two identical messages stay distinct.
        /// </summary>
        private string NextId(string? stableKey, string role, string normalized)
        {
            string basis;
            if (stableKey != null)
            {
                var suffix = Sanitize(stableKey);
                basis = suffix.Length <= 60 ? "turn-" + suffix : "turn-" + Hash(stableKey);
            }
            else
            {
                basis = "fp-" + Hash(role + "\n" + normalized);
            }

            var count = _occurrences.TryGetValue(basis, out var seen) ? seen : 0;
            _occurrences[basis] = count + 1;

            var id = count == 0 ? basis : basis + "#" + (count + 1);
            return id.Length <= MaxIdLength ? id : id[..MaxIdLength];
        }

        private static string? NormalizeKey(string? key) =>
            string.IsNullOrWhiteSpace(key) ? null : key.Trim();

        private static string Sanitize(string value)
        {
            var builder = new StringBuilder(value.Length);
            foreach (var ch in value)
            {
                builder.Append(char.IsLetterOrDigit(ch) ? ch : '-');
            }

            var sanitized = builder.ToString().Trim('-');
            if (sanitized.Length == 0)
            {
                return Hash(value);
            }

            return sanitized.Length <= 48 ? sanitized : sanitized[..48];
        }

        private static string Hash(string value) => Fnv1a(value).ToString("x8");

        private static uint Fnv1a(string value)
        {
            var hash = 2166136261u;
            foreach (var ch in value)
            {
                hash ^= ch;
                hash *= 16777619u;
            }

            return hash;
        }

        /// <summary>Whitespace-insensitive form used for content alignment only.</summary>
        private static string Normalize(string? content)
        {
            if (string.IsNullOrEmpty(content))
            {
                return string.Empty;
            }

            var builder = new StringBuilder(content.Length);
            var pendingSpace = false;
            foreach (var ch in content)
            {
                if (char.IsWhiteSpace(ch))
                {
                    pendingSpace = builder.Length > 0;
                    continue;
                }

                if (pendingSpace)
                {
                    builder.Append(' ');
                    pendingSpace = false;
                }

                builder.Append(ch);
            }

            return builder.ToString();
        }
    }
}
