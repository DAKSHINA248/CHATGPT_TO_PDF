using System.Text;
using System.Text.RegularExpressions;

namespace ChatGptToPdf.API.Services.Helpers
{
    /// <summary>
    /// Reads back the printed page of every conversation outline link from the PDF that
    /// Chromium produced. Chromium does not implement <c>target-counter()</c>, and measuring
    /// element offsets in the browser cannot see where page breaks fall, so the printed
    /// document itself is the only exact source for "which page is this question on".
    /// Chromium writes an in-document link as a named destination and records that
    /// destination with the page object it lands on; this type maps the anchor name back to
    /// the 1-based page number. Parsing is best effort: unknown output yields no entries and
    /// the caller simply leaves the outline unnumbered.
    /// </summary>
    public static class PdfAnchorPageIndexer
    {
        // Matches both forms Chromium can write for a named destination value:
        //   /question-8 [132 0 R /XYZ 80.25 743.13 0]
        //   (question-8) [132 0 R /XYZ 80.25 743.13 0]
        private static readonly Regex DestinationRegex = new(
            @"question-(?<number>\d+)\s*\)?\s*\[\s*(?<page>\d+)\s+0\s+R",
            RegexOptions.Compiled);

        private static readonly Regex ObjectStartRegex = new(
            @"(?m)^(?<number>\d+) 0 obj\b",
            RegexOptions.Compiled);

        private static readonly Regex KidsRegex = new(
            @"/Kids\s*\[(?<kids>[^\]]*)\]",
            RegexOptions.Compiled | RegexOptions.Singleline);

        private static readonly Regex ReferenceRegex = new(
            @"(?<number>\d+)\s+0\s+R",
            RegexOptions.Compiled);

        private static readonly Regex PageTypeRegex = new(
            @"/Type\s*/\s*Page\b",
            RegexOptions.Compiled);

        private static readonly Regex PagesTypeRegex = new(
            @"/Type\s*/\s*Pages\b",
            RegexOptions.Compiled);

        /// <summary>
        /// Returns a map from the message index of a user question (its <c>#question-N</c>
        /// anchor) to the printed page that anchor starts on. An empty map means the document
        /// carries no usable outline destinations.
        /// </summary>
        public static IReadOnlyDictionary<int, int> FindAnchorPages(byte[] pdfBytes)
        {
            var anchorPages = new Dictionary<int, int>();
            if (pdfBytes == null || pdfBytes.Length == 0)
            {
                return anchorPages;
            }

            var text = Encoding.Latin1.GetString(pdfBytes);
            var pageNumbers = BuildPageOrder(text);
            if (pageNumbers.Count == 0)
            {
                return anchorPages;
            }

            foreach (Match match in DestinationRegex.Matches(text))
            {
                if (!int.TryParse(match.Groups["number"].Value, out var anchor)) continue;
                if (!int.TryParse(match.Groups["page"].Value, out var pageObject)) continue;
                // First destination wins: anchors are referenced once per outline row.
                if (pageNumbers.TryGetValue(pageObject, out var pageNumber))
                {
                    anchorPages.TryAdd(anchor, pageNumber);
                }
            }

            return anchorPages;
        }

        /// <summary>
        /// Maps a page object number to its 1-based position in the document. The page tree is
        /// walked from its root so the order is the printed order, not the file order; when no
        /// tree is found the page objects are ordered by object number as a fallback.
        /// </summary>
        private static Dictionary<int, int> BuildPageOrder(string text)
        {
            var pagesByNumber = new Dictionary<int, int>();
            var bodies = ReadObjectBodies(text);
            var pageTree = new Dictionary<int, List<int>>();
            var nested = new HashSet<int>();

            foreach (var (number, body) in bodies)
            {
                if (!PagesTypeRegex.IsMatch(body)) continue;

                var kids = KidsRegex.Match(body);
                if (!kids.Success) continue;

                var children = new List<int>();
                foreach (Match reference in ReferenceRegex.Matches(kids.Groups["kids"].Value))
                {
                    if (int.TryParse(reference.Groups["number"].Value, out var child))
                    {
                        children.Add(child);
                    }
                }

                if (children.Count > 0)
                {
                    pageTree[number] = children;
                }
            }

            foreach (var children in pageTree.Values)
            {
                foreach (var child in children)
                {
                    if (pageTree.ContainsKey(child))
                    {
                        nested.Add(child);
                    }
                }
            }

            var root = pageTree.Keys.FirstOrDefault(number => !nested.Contains(number));
            var ordered = new List<int>();

            void Visit(int node)
            {
                if (!pageTree.TryGetValue(node, out var children)) return;

                foreach (var child in children)
                {
                    if (pageTree.ContainsKey(child))
                    {
                        Visit(child);
                    }
                    else
                    {
                        ordered.Add(child);
                    }
                }
            }

            Visit(root);

            if (ordered.Count == 0)
            {
                ordered = bodies
                    .Where(entry => PageTypeRegex.IsMatch(entry.Value))
                    .Where(entry => !PagesTypeRegex.IsMatch(entry.Value))
                    .Select(entry => entry.Key)
                    .OrderBy(number => number)
                    .ToList();
            }

            for (var index = 0; index < ordered.Count; index++)
            {
                pagesByNumber[ordered[index]] = index + 1;
            }

            return pagesByNumber;
        }

        /// <summary>
        /// Collects the leading dictionary of each indirect object. Only dictionary keys are
        /// needed, so the body is cut at the first <c>endobj</c> and capped in length.
        /// </summary>
        private static Dictionary<int, string> ReadObjectBodies(string text)
        {
            var bodies = new Dictionary<int, string>();

            foreach (Match match in ObjectStartRegex.Matches(text))
            {
                if (!int.TryParse(match.Groups["number"].Value, out var number)) continue;

                var end = text.IndexOf("endobj", match.Index, StringComparison.Ordinal);
                if (end < 0) continue;

                var length = Math.Min(end - match.Index, 4000);
                bodies[number] = text.Substring(match.Index, length);
            }

            return bodies;
        }
    }
}
