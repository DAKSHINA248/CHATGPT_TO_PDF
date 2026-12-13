using System.Text.RegularExpressions;

namespace ChatGptToPdf.API.Services.Rendering
{
    /// <summary>
    /// Defence in depth for Mermaid output. Mermaid runs with <c>securityLevel: 'strict'</c>
    /// and all browser networking aborted, but its SVG is produced from untrusted conversation
    /// text, so the markup is scrubbed again before it enters the document:
    /// scripts, event-handler attributes, foreignObject blocks (which can carry HTML),
    /// external images and javascript: URLs are removed. Pure SVG shapes, text and styles stay.
    /// </summary>
    public static class MermaidSvgSanitizer
    {
        private static readonly Regex ScriptBlocks = new(
            @"<script\b[\s\S]*?</script\s*>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex ForeignObjects = new(
            @"<foreignObject\b[\s\S]*?</foreignObject\s*>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex ImageElements = new(
            @"<image\b[^>]*?/?>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex EventAttributes = new(
            @"\s+on[a-z]+\s*=\s*(?:""[^""]*""|'[^']*'|[^\s>]+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex ScriptUrls = new(
            @"(?:javascript|vbscript|data:text/html)\s*:",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex ExternalHrefs = new(
            @"\s+(?:xlink:)?href\s*=\s*(?:""\s*(?:https?:|//|file:)[^""]*""|'\s*(?:https?:|//|file:)[^']*')",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex RootSvgTag = new(
            @"<svg\b[^>]*>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex WidthAttribute = new(
            @"\s+width\s*=\s*(?:""[^""]*""|'[^']*'|[^\s>]+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex HeightAttribute = new(
            @"\s+height\s*=\s*(?:""[^""]*""|'[^']*'|[^\s>]+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex StyleAttribute = new(
            @"\s+style\s*=\s*(?:""[^""]*""|'[^']*')",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex AriaRole = new(
            @"\s+aria-roledescription\s*=\s*(?:""[^""]*""|'[^']*')",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>Returns the SVG with unsafe constructs removed.</summary>
        public static string Sanitize(string? svg)
        {
            if (string.IsNullOrWhiteSpace(svg)) return string.Empty;

            var result = svg;
            result = ScriptBlocks.Replace(result, string.Empty);
            result = ForeignObjects.Replace(result, string.Empty);
            result = ImageElements.Replace(result, string.Empty);
            result = EventAttributes.Replace(result, string.Empty);
            result = ExternalHrefs.Replace(result, string.Empty);
            result = ScriptUrls.Replace(result, string.Empty);

            return result.Trim();
        }

        /// <summary>
        /// Prepares a sanitized SVG so it fills its print container: the root tag loses its
        /// pixel width/height/style so the viewBox drives a fluid, aspect-correct scale, and the
        /// sanitizer's accessibility role text is dropped (it is a description, not content).
        /// </summary>
        public static string PrepareForPrint(string? svg)
        {
            var sanitized = Sanitize(svg);
            if (sanitized.Length == 0) return string.Empty;

            var root = RootSvgTag.Match(sanitized);
            if (!root.Success) return sanitized;

            var tag = root.Value;
            tag = WidthAttribute.Replace(tag, string.Empty);
            tag = HeightAttribute.Replace(tag, string.Empty);
            tag = StyleAttribute.Replace(tag, string.Empty);
            tag = AriaRole.Replace(tag, string.Empty);
            tag = tag[..^1].TrimEnd() + " style=\"display:block;width:100%;height:auto;max-width:100%;\">";

            return sanitized[..root.Index] + tag + sanitized[(root.Index + root.Length)..];
        }
    }
}
