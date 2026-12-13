using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace ChatGptToPdf.API.Services.Helpers
{
    /// <summary>
    /// Outcome of rendering one Mermaid source. Success carries the sanitized SVG and its
    /// natural size in print points; failure keeps the reason so the PDF can print the
    /// original source with a visible explanation instead of dropping the diagram.
    /// </summary>
    public sealed record MermaidRenderResult(
        bool Success,
        string Svg,
        float WidthPt,
        float HeightPt,
        string? Error)
    {
        public static MermaidRenderResult Failure(string reason) =>
            new(false, string.Empty, 0f, 0f, string.IsNullOrWhiteSpace(reason) ? "unknown error" : reason);
    }

    /// <summary>
    /// Per-export Mermaid accounting, reported in the logs and in the final export report.
    /// <see cref="Omitted"/> stays 0 by design: every detected diagram is either embedded
    /// visually or printed as its labelled source.
    /// </summary>
    public sealed record MermaidDiagnostics(
        int Detected,
        int EmbeddedVisually,
        int SourceFallback,
        int Failed,
        int Omitted)
    {
        public bool FullyVisual => Detected > 0 && EmbeddedVisually == Detected;

        public override string ToString() =>
            $"Mermaid diagrams: detected {Detected}, embedded {EmbeddedVisually}, " +
            $"source fallback {SourceFallback}, failed {Failed}, omitted {Omitted}";
    }

    /// <summary>Mermaid sources found in a conversation, in document order.</summary>
    public sealed record MermaidScan(int Total, IReadOnlyList<string> DistinctSources);

    /// <summary>
    /// Print size chosen for one rendered diagram. <see cref="Landscape"/> means the diagram
    /// takes a full A4 landscape page so a wide chart keeps readable labels.
    /// </summary>
    public sealed record MermaidLayout(
        float WidthPt,
        float HeightPt,
        float Scale,
        bool DedicatedPage,
        bool Degraded,
        bool Landscape = false);

    /// <summary>
    /// Detection and layout rules for Mermaid content. A diagram is recognised only when the
    /// content itself declares it: a fence language of <c>mermaid</c>/<c>mmd</c>, or an HTML
    /// container that carries the mermaid class. Ordinary code is never guessed into a diagram.
    ///
    /// Detection runs on the exact same normalization the renderer uses, so the count reported
    /// by <see cref="Scan"/> always matches the blocks the PDF prints.
    /// </summary>
    public static class MermaidSupport
    {
        /// <summary>Print width available inside a message bubble (A4 minus margins and padding).</summary>
        public const float MaxDiagramWidthPt = 440f;

        /// <summary>Usable height of one printed page for a single diagram.</summary>
        public const float MaxDiagramHeightPt = 620f;

        /// <summary>Printable width of an A4 landscape page (297mm minus margins).</summary>
        public const float MaxLandscapeWidthPt = 690f;

        /// <summary>Printable height of an A4 landscape page.</summary>
        public const float MaxLandscapeHeightPt = 480f;

        /// <summary>Below this scale the labels stop being comfortably readable.</summary>
        public const float ReadableScaleFloor = 0.6f;

        private static readonly Regex FenceRegex = new(
            "```[\\s\\S]*?(?:```|\\z)",
            RegexOptions.Compiled);

        private static readonly Regex HtmlContainerRegex = new(
            @"<(?<tag>pre|div|code)\b(?<attrs>[^>]*?)class\s*=\s*(?<quote>[""'])(?<classes>[^""']*)\k<quote>(?<rest>[^>]*)>(?<body>[\s\S]*?)</\k<tag>\s*>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex AnyTagRegex = new(@"<[^>]+>", RegexOptions.Compiled);

        // A leading directive that switches the diagram theme would print dark shapes and
        // light labels on white paper. Only the theme key is dropped; the rest of the
        // conversation's styling (explicit node colours, classes) is preserved.
        private static readonly Regex InitDirectiveRegex = new(
            @"%%\{\s*init\s*:.*?\}\s*%%",
            RegexOptions.Compiled | RegexOptions.Singleline);

        private static readonly Regex ThemeKeyRegex = new(
            @"['""]?theme['""]?\s*:\s*['""][^'""]*['""]",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// True when a fence language identifier denotes Mermaid. Matched exactly against the
        /// known identifiers: "mermaid" (also "mmd", "mermaid.js") never matches a language
        /// like "mercurial" or a filename.
        /// </summary>
        public static bool IsMermaidLanguage(string? language)
        {
            if (string.IsNullOrWhiteSpace(language)) return false;

            var normalized = language.Trim().Trim('{', '}', ' ', '.').ToLowerInvariant();
            if (normalized.StartsWith("language-", StringComparison.Ordinal))
            {
                normalized = normalized["language-".Length..];
            }

            return normalized is "mermaid" or "mmd" or "mermaidjs" or "mermaid-js";
        }

        /// <summary>
        /// Converts Mermaid HTML containers (a rendered page's <c>&lt;pre class="mermaid"&gt;</c>,
        /// <c>&lt;div class="mermaid"&gt;</c> or <c>&lt;code class="language-mermaid"&gt;</c>) into a
        /// fenced Mermaid block so the normal content pipeline handles them. Fenced code is never
        /// touched, so an article that shows the container markup as an example keeps it as code.
        /// A container that already holds rendered SVG is left alone: that is presentation, not
        /// source, and rendering it again would duplicate the diagram.
        /// </summary>
        public static string NormalizeHtmlContainers(string? content)
        {
            if (string.IsNullOrEmpty(content) ||
                content.IndexOf("mermaid", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return content ?? string.Empty;
            }

            return TransformOutsideFences(content, segment => HtmlContainerRegex.Replace(segment, match =>
            {
                var classes = match.Groups["classes"].Value;
                var body = match.Groups["body"].Value;

                if (!IsMermaidClassList(classes)) return match.Value;

                // Already rendered: SVG is the diagram, its source is gone. Do not duplicate.
                if (body.IndexOf("<svg", StringComparison.OrdinalIgnoreCase) >= 0) return match.Value;

                var source = WebUtility.HtmlDecode(AnyTagRegex.Replace(body, string.Empty)).Trim();
                if (source.Length == 0) return match.Value;

                return $"\n\n```mermaid\n{source}\n```\n\n";
            }));
        }

        private static bool IsMermaidClassList(string classes)
        {
            foreach (var token in classes.Split(new[] { ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var name = token.ToLowerInvariant();
                if (name is "mermaid" or "language-mermaid" or "lang-mermaid" or "mermaid-js") return true;
            }

            return false;
        }

        private static string TransformOutsideFences(string content, Func<string, string> transform)
        {
            var builder = new StringBuilder(content.Length + 32);
            var cursor = 0;

            foreach (Match fence in FenceRegex.Matches(content))
            {
                builder.Append(transform(content[cursor..fence.Index]));
                builder.Append(fence.Value);
                cursor = fence.Index + fence.Value.Length;
            }

            builder.Append(transform(content[cursor..]));
            return builder.ToString();
        }

        /// <summary>
        /// Finds every Mermaid diagram in a conversation, in document order. The distinct list
        /// feeds the renderer once per unique source; the total counts each occurrence so
        /// completeness accounting matches the printed document.
        /// </summary>
        public static MermaidScan Scan(IReadOnlyList<ChatMessage> messages)
        {
            var distinct = new List<string>(4);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var total = 0;

            foreach (var message in messages)
            {
                if (string.IsNullOrWhiteSpace(message.Content)) continue;

                var normalized = NormalizeHtmlContainers(message.Content);
                foreach (var source in CollectFromNodes(ChatGptContentParser.Parse(normalized)))
                {
                    total++;
                    if (seen.Add(source)) distinct.Add(source);
                }
            }

            return new MermaidScan(total, distinct);
        }

        private static IEnumerable<string> CollectFromNodes(IEnumerable<ContentNode> nodes)
        {
            foreach (var node in nodes)
            {
                if (node.Kind == ContentNodeKind.CodeBlock && IsMermaidLanguage(node.Language))
                {
                    var source = (node.Text ?? string.Empty).Trim();
                    if (source.Length > 0) yield return source;
                    continue;
                }

                foreach (var child in CollectFromNodes(node.Children))
                {
                    yield return child;
                }
            }
        }

        /// <summary>
        /// Removes a theme override from leading Mermaid init directives so a diagram authored
        /// for a dark UI still prints with readable dark ink on the PDF's light paper.
        /// Returns the cleaned source and whether anything was changed.
        /// </summary>
        public static (string Source, bool ThemeOverridden) StripThemeDirectives(string source)
        {
            if (string.IsNullOrEmpty(source) || !source.Contains("%%{", StringComparison.Ordinal))
            {
                return (source, false);
            }

            var changed = false;
            var result = InitDirectiveRegex.Replace(source, match =>
            {
                if (!ThemeKeyRegex.IsMatch(match.Value)) return match.Value;
                changed = true;
                var cleaned = ThemeKeyRegex.Replace(match.Value, string.Empty);
                return cleaned.Replace(",,", ",").Replace("{,", "{").Replace(",}", "}");
            });

            return (result, changed);
        }

        /// <summary>
        /// Chooses the printed size of a diagram. The scale never exceeds 1 (no blurry
        /// upscaling) and always keeps the whole diagram inside the printable width and one
        /// page height, so nothing is cropped. Wide or tall diagrams move to their own page;
        /// a diagram that needs a very small scale is reported as degraded rather than dropped.
        /// </summary>
        public static MermaidLayout ComputeLayout(float naturalWidthPt, float naturalHeightPt)
        {
            if (!(naturalWidthPt > 0) || !(naturalHeightPt > 0))
            {
                return new MermaidLayout(MaxDiagramWidthPt, MaxDiagramWidthPt * 0.75f, 1f, false, true);
            }

            var portraitScale = Math.Min(
                1f,
                Math.Min(MaxDiagramWidthPt / naturalWidthPt, MaxDiagramHeightPt / naturalHeightPt));
            if (float.IsNaN(portraitScale) || float.IsInfinity(portraitScale) || portraitScale <= 0)
            {
                portraitScale = 1f;
            }

            // A wide chart that would have to shrink below 85% gets a landscape page instead:
            // the extra width keeps labels readable without cropping or splitting the diagram.
            if (portraitScale < 0.85f && naturalWidthPt > naturalHeightPt)
            {
                var landscapeScale = Math.Min(
                    1f,
                    Math.Min(MaxLandscapeWidthPt / naturalWidthPt, MaxLandscapeHeightPt / naturalHeightPt));
                if (float.IsNaN(landscapeScale) || float.IsInfinity(landscapeScale) || landscapeScale <= 0)
                {
                    landscapeScale = 1f;
                }

                return new MermaidLayout(
                    naturalWidthPt * landscapeScale,
                    naturalHeightPt * landscapeScale,
                    landscapeScale,
                    DedicatedPage: true,
                    Degraded: landscapeScale < ReadableScaleFloor,
                    Landscape: true);
            }

            var width = naturalWidthPt * portraitScale;
            var height = naturalHeightPt * portraitScale;
            var dedicated = portraitScale < 0.85f || height > 520f;
            var degraded = portraitScale < ReadableScaleFloor;

            return new MermaidLayout(width, height, portraitScale, dedicated, degraded);
        }
    }
}
