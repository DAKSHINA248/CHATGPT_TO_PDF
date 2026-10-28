namespace ChatGptToPdf.API.Services.Helpers
{
    /// <summary>
    /// Central inline SVG icon registry for the printed document. Every icon in the PDF comes
    /// from here, so the whole document uses one consistent, monochrome, stroke-based set
    /// (Feather/Lucide-style geometry) never mixed with emoji or symbol fonts. SVGs are inlined
    /// so Chromium renders them offline during PDF generation; nothing is fetched.
    /// </summary>
    public static class PrintIcons
    {
        /// <summary>Marks used inside one 24x24 viewBox; fill none, stroke currentColor.</summary>
        private static readonly Dictionary<string, string> Registry = new(StringComparer.Ordinal)
        {
            ["sparkles"] = "<path d=\"M12 3l1.7 5.3L19 10l-5.3 1.7L12 17l-1.7-5.3L5 10l5.3-1.7L12 3z\"/>",
            ["user"] = "<path d=\"M20 21v-2a4 4 0 0 0-4-4H8a4 4 0 0 0-4 4v2\"/><circle cx=\"12\" cy=\"7\" r=\"4\"/>",
            ["monitor"] = "<rect x=\"2\" y=\"3\" width=\"20\" height=\"14\" rx=\"2\" ry=\"2\"/><line x1=\"8\" y1=\"21\" x2=\"16\" y2=\"21\"/><line x1=\"12\" y1=\"17\" x2=\"12\" y2=\"21\"/>",
            ["monitor-check"] = "<rect x=\"2\" y=\"3\" width=\"20\" height=\"14\" rx=\"2\" ry=\"2\"/><polyline points=\"8.5 11.5 11 14 15.5 8.5\"/>",
            ["cloud"] = "<path d=\"M18 10h-1.26A8 8 0 1 0 9 20h9a5 5 0 0 0 0-10z\"/>",
            ["lock"] = "<rect x=\"3\" y=\"11\" width=\"18\" height=\"11\" rx=\"2\" ry=\"2\"/><path d=\"M7 11V7a5 5 0 0 1 10 0v4\"/>",
            ["check"] = "<polyline points=\"20 6 9 17 4 12\"/>",
            ["x"] = "<line x1=\"18\" y1=\"6\" x2=\"6\" y2=\"18\"/><line x1=\"6\" y1=\"6\" x2=\"18\" y2=\"18\"/>",
            ["arrow-up"] = "<line x1=\"12\" y1=\"19\" x2=\"12\" y2=\"5\"/><polyline points=\"5 12 12 5 19 12\"/>",
            ["arrow-down"] = "<line x1=\"12\" y1=\"5\" x2=\"12\" y2=\"19\"/><polyline points=\"19 12 12 19 5 12\"/>",
            ["arrow-right"] = "<line x1=\"5\" y1=\"12\" x2=\"19\" y2=\"12\"/><polyline points=\"12 5 19 12 12 19\"/>",
            ["arrow-left"] = "<line x1=\"19\" y1=\"12\" x2=\"5\" y2=\"12\"/><polyline points=\"12 19 5 12 12 5\"/>",
            ["arrow-down-up"] = "<polyline points=\"8 17 5 20 2 17\"/><line x1=\"5\" y1=\"20\" x2=\"5\" y2=\"4\"/><polyline points=\"16 7 19 4 22 7\"/><line x1=\"19\" y1=\"4\" x2=\"19\" y2=\"20\"/>",
            ["link"] = "<path d=\"M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71\"/><path d=\"M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71\"/>",
            ["clock"] = "<circle cx=\"12\" cy=\"12\" r=\"10\"/><polyline points=\"12 6 12 12 16 14\"/>",
            ["list"] = "<line x1=\"8\" y1=\"6\" x2=\"21\" y2=\"6\"/><line x1=\"8\" y1=\"12\" x2=\"21\" y2=\"12\"/><line x1=\"8\" y1=\"18\" x2=\"21\" y2=\"18\"/><path d=\"M3 6h.01\"/><path d=\"M3 12h.01\"/><path d=\"M3 18h.01\"/>",
            ["search"] = "<circle cx=\"11\" cy=\"11\" r=\"8\"/><line x1=\"21\" y1=\"21\" x2=\"16.65\" y2=\"16.65\"/>",
            ["play"] = "<polygon points=\"5 3 19 12 5 21 5 3\"/>",
            ["zap"] = "<polygon points=\"13 2 3 14 12 14 11 22 21 10 12 10 13 2\"/>",
            ["message-square"] = "<path d=\"M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z\"/>",
            ["database"] = "<ellipse cx=\"12\" cy=\"5\" rx=\"9\" ry=\"3\"/><path d=\"M21 12c0 1.66-4 3-9 3s-9-1.34-9-3\"/><path d=\"M3 5v14c0 1.66 4 3 9 3s9-1.34 9-3V5\"/>",
            ["server"] = "<rect x=\"2\" y=\"2\" width=\"20\" height=\"8\" rx=\"2\" ry=\"2\"/><rect x=\"2\" y=\"14\" width=\"20\" height=\"8\" rx=\"2\" ry=\"2\"/><path d=\"M6 6h.01\"/><path d=\"M6 18h.01\"/>",
            ["folder"] = "<path d=\"M22 19a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5l2 3h9a2 2 0 0 1 2 2z\"/>",
            ["clipboard"] = "<path d=\"M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2\"/><rect x=\"8\" y=\"2\" width=\"8\" height=\"4\" rx=\"1\" ry=\"1\"/>",
            ["cpu"] = "<rect x=\"4\" y=\"4\" width=\"16\" height=\"16\" rx=\"2\" ry=\"2\"/><rect x=\"9\" y=\"9\" width=\"6\" height=\"6\"/><line x1=\"9\" y1=\"1\" x2=\"9\" y2=\"4\"/><line x1=\"15\" y1=\"1\" x2=\"15\" y2=\"4\"/><line x1=\"9\" y1=\"20\" x2=\"9\" y2=\"23\"/><line x1=\"15\" y1=\"20\" x2=\"15\" y2=\"23\"/><line x1=\"20\" y1=\"9\" x2=\"23\" y2=\"9\"/><line x1=\"20\" y1=\"14\" x2=\"23\" y2=\"14\"/><line x1=\"1\" y1=\"9\" x2=\"4\" y2=\"9\"/><line x1=\"1\" y1=\"14\" x2=\"4\" y2=\"14\"/>",
            ["sliders"] = "<line x1=\"4\" y1=\"21\" x2=\"4\" y2=\"14\"/><line x1=\"4\" y1=\"10\" x2=\"4\" y2=\"3\"/><line x1=\"12\" y1=\"21\" x2=\"12\" y2=\"12\"/><line x1=\"12\" y1=\"8\" x2=\"12\" y2=\"3\"/><line x1=\"20\" y1=\"21\" x2=\"20\" y2=\"16\"/><line x1=\"20\" y1=\"12\" x2=\"20\" y2=\"3\"/><line x1=\"1\" y1=\"14\" x2=\"7\" y2=\"14\"/><line x1=\"9\" y1=\"8\" x2=\"15\" y2=\"8\"/><line x1=\"17\" y1=\"16\" x2=\"23\" y2=\"16\"/>",
            ["keyboard"] = "<rect x=\"2\" y=\"6\" width=\"20\" height=\"12\" rx=\"2\" ry=\"2\"/><path d=\"M6 10h.01\"/><path d=\"M10 10h.01\"/><path d=\"M14 10h.01\"/><path d=\"M18 10h.01\"/><path d=\"M8 14h8\"/>",
            ["code"] = "<polyline points=\"16 18 22 12 16 6\"/><polyline points=\"8 6 2 12 8 18\"/>",
            ["braces"] = "<path d=\"M8 3H7a2 2 0 0 0-2 2v5a2 2 0 0 1-2 2 2 2 0 0 1 2 2v5c0 1.1.9 2 2 2h1\"/><path d=\"M16 21h1a2 2 0 0 0 2-2v-5c0-1.1.9-2 2-2a2 2 0 0 1-2-2V5a2 2 0 0 0-2-2h-1\"/>",
            ["terminal"] = "<polyline points=\"4 17 10 11 4 5\"/><line x1=\"12\" y1=\"19\" x2=\"20\" y2=\"19\"/>",
            ["file"] = "<path d=\"M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z\"/><polyline points=\"14 2 14 8 20 8\"/>",
            ["package"] = "<line x1=\"16.5\" y1=\"9.4\" x2=\"7.5\" y2=\"4.21\"/><path d=\"M21 16V8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73l7 4a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16z\"/><polyline points=\"3.27 6.96 12 12.01 20.73 6.96\"/><line x1=\"12\" y1=\"22.08\" x2=\"12\" y2=\"12\"/>",
            ["book-open"] = "<path d=\"M2 3h6a4 4 0 0 1 4 4v14a3 3 0 0 0-3-3H2z\"/><path d=\"M22 3h-6a4 4 0 0 0-4 4v14a3 3 0 0 1 3-3h7z\"/>",
            ["git-branch"] = "<line x1=\"6\" y1=\"3\" x2=\"6\" y2=\"15\"/><circle cx=\"18\" cy=\"6\" r=\"3\"/><circle cx=\"6\" cy=\"18\" r=\"3\"/><path d=\"M18 9a9 9 0 0 1-9 9\"/>",
            ["network"] = "<rect x=\"16\" y=\"16\" width=\"6\" height=\"6\" rx=\"1\"/><rect x=\"2\" y=\"16\" width=\"6\" height=\"6\" rx=\"1\"/><rect x=\"9\" y=\"2\" width=\"6\" height=\"6\" rx=\"1\"/><path d=\"M5 16v-3a1 1 0 0 1 1-1h12a1 1 0 0 1 1 1v3\"/><path d=\"M12 12V8\"/>",
            ["activity"] = "<polyline points=\"22 12 18 12 15 21 9 3 6 12 2 12\"/>",
            ["shield"] = "<path d=\"M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z\"/>",
            ["shield-check"] = "<path d=\"M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z\"/><polyline points=\"9 11.5 11 13.5 15 9.5\"/>",
            ["shield-alert"] = "<path d=\"M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z\"/><line x1=\"12\" y1=\"8\" x2=\"12\" y2=\"12\"/><line x1=\"12\" y1=\"16\" x2=\"12\" y2=\"16\"/>",
            ["alert"] = "<path d=\"M10.29 3.86 1.82 18a2 2 0 0 0 1.71 3h16.94a2 2 0 0 0 1.71-3L13.71 3.86a2 2 0 0 0-3.42 0z\"/><line x1=\"12\" y1=\"9\" x2=\"12\" y2=\"13\"/><line x1=\"12\" y1=\"17\" x2=\"12.01\" y2=\"17\"/>",
            ["download"] = "<path d=\"M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4\"/><polyline points=\"7 10 12 15 17 10\"/><line x1=\"12\" y1=\"15\" x2=\"12\" y2=\"3\"/>",
            ["lightbulb"] = "<path d=\"M9 18h6\"/><path d=\"M10 22h4\"/><path d=\"M15.09 14c.18-.98.65-1.74 1.41-2.5A4.39 4.39 0 0 0 18 8.5 6 6 0 0 0 6 8.5c0 1.42.5 2.74 1.5 3.5.76.76 1.23 1.52 1.41 2.5\"/>",
            ["cursor"] = "<path d=\"m3 3 7.07 16.97 2.51-7.39 7.39-2.51L3 3z\"/>",
            ["layout"] = "<rect x=\"3\" y=\"3\" width=\"18\" height=\"18\" rx=\"2\" ry=\"2\"/><line x1=\"3\" y1=\"9\" x2=\"21\" y2=\"9\"/><line x1=\"9\" y1=\"21\" x2=\"9\" y2=\"9\"/>",
            ["layers"] = "<polygon points=\"12 2 2 7 12 12 22 7 12 2\"/><polyline points=\"2 17 12 22 22 17\"/><polyline points=\"2 12 12 17 22 12\"/>",
            ["building"] = "<rect x=\"4\" y=\"2\" width=\"16\" height=\"20\" rx=\"2\"/><path d=\"M9 22v-4h6v4\"/><path d=\"M8 6h.01\"/><path d=\"M16 6h.01\"/><path d=\"M8 10h.01\"/><path d=\"M16 10h.01\"/><path d=\"M8 14h.01\"/><path d=\"M16 14h.01\"/>",
            ["identity"] = "<path d=\"M3 7V5a2 2 0 0 1 2-2h2\"/><path d=\"M17 3h2a2 2 0 0 1 2 2v2\"/><path d=\"M21 17v2a2 2 0 0 1-2 2h-2\"/><path d=\"M7 21H5a2 2 0 0 1-2-2v-2\"/><circle cx=\"12\" cy=\"12\" r=\"3\"/>",
            ["info"] = "<circle cx=\"12\" cy=\"12\" r=\"10\"/><line x1=\"12\" y1=\"16\" x2=\"12\" y2=\"12\"/><line x1=\"12\" y1=\"8\" x2=\"12.01\" y2=\"8\"/>",
            ["chart"] = "<line x1=\"12\" y1=\"20\" x2=\"12\" y2=\"10\"/><line x1=\"18\" y1=\"20\" x2=\"18\" y2=\"4\"/><line x1=\"6\" y1=\"20\" x2=\"6\" y2=\"16\"/>",
            ["globe"] = "<circle cx=\"12\" cy=\"12\" r=\"10\"/><line x1=\"2\" y1=\"12\" x2=\"22\" y2=\"12\"/><path d=\"M12 2a15.3 15.3 0 0 1 4 10 15.3 15.3 0 0 1-4 10 15.3 15.3 0 0 1-4-10 15.3 15.3 0 0 1 4-10z\"/>",
            ["box"] = "<line x1=\"16.5\" y1=\"9.4\" x2=\"7.5\" y2=\"4.21\"/><path d=\"M21 16V8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73l7 4a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16z\"/><polyline points=\"3.27 6.96 12 12.01 20.73 6.96\"/><line x1=\"12\" y1=\"22.08\" x2=\"12\" y2=\"12\"/>",
            ["image"] = "<rect x=\"3\" y=\"3\" width=\"18\" height=\"18\" rx=\"2\" ry=\"2\"/><circle cx=\"8.5\" cy=\"8.5\" r=\"1.5\"/><polyline points=\"21 15 16 10 5 21\"/>",
            ["checkbox-checked"] = "<rect x=\"3\" y=\"3\" width=\"18\" height=\"18\" rx=\"3\" ry=\"3\"/><polyline points=\"7.5 12.5 10.5 15.5 16.5 8.5\"/>",
            ["checkbox-empty"] = "<rect x=\"3\" y=\"3\" width=\"18\" height=\"18\" rx=\"3\" ry=\"3\"/>",
            ["checkbox-crossed"] = "<rect x=\"3\" y=\"3\" width=\"18\" height=\"18\" rx=\"3\" ry=\"3\"/><line x1=\"9\" y1=\"9\" x2=\"15\" y2=\"15\"/><line x1=\"15\" y1=\"9\" x2=\"9\" y2=\"15\"/>",
        };

        /// <summary>
        /// Maps the component <c>&lt;icon name="..."&gt;</c> vocabulary onto the registry.
        /// Every historical glyph name keeps working; nothing falls back to text.
        /// </summary>
        public static string Resolve(string? name)
        {
            var key = (name ?? string.Empty).Trim().ToLowerInvariant();

            return key switch
            {
                "user" or "circle-user" or "user-round" => "user",
                "arrow-down" or "chevron-down" or "move-down" or "download" => "arrow-down",
                "arrow-up" or "move-up" => "arrow-up",
                "arrow-right" or "move-right" => "arrow-right",
                "arrow-left" or "move-left" => "arrow-left",
                "arrow-down-up" or "arrow-up-down" => "arrow-down-up",
                "check" or "check-circle" or "circle-check" or "badge-check" => "check",
                "x" or "circle-x" or "alert-circle" => "x",
                "keyboard" => "keyboard",
                "settings" or "file-cog" or "sliders-horizontal" => "sliders",
                "cpu" or "cpu-icon" => "cpu",
                "brain-circuit" or "brain" or "sparkles-ai" or "sparkles" or "star" => "sparkles",
                "code" or "code-2" or "file-code" or "square-code" => "code",
                "braces" => "braces",
                "terminal" or "square-terminal" => "terminal",
                "monitor" or "laptop" => "monitor",
                "globe" or "chrome" => "globe",
                "monitor-check" => "monitor-check",
                "chart-no-axes-combined" or "chart" or "bar-chart" => "chart",
                "database" => "database",
                "layers" or "layers-3" or "layer-group" or "stack" => "layers",
                "messages-square" or "message-square" or "message-circle" => "message-square",
                "rocket" or "zap" => "zap",
                "lightbulb" => "lightbulb",
                "shield" or "shield-check" => "shield-check",
                "shield-alert" => "shield-alert",
                "circle-play" or "play" => "play",
                "list" or "list-ordered" => "list",
                "link" or "external-link" => "link",
                "clock" or "timer" => "clock",
                "file" or "file-text" => "file",
                "package" or "box" => "package",
                "book-open" or "graduation-cap" => "book-open",
                "git-branch" or "git-merge" => "git-branch",
                "network" or "router" or "radio-tower" => "network",
                "cloud" => "cloud",
                "lock-keyhole" or "lock" => "lock",
                "server" => "server",
                "folder" or "files" => "folder",
                "clipboard" or "clipboard-list" => "clipboard",
                "mouse-pointer-2" or "cursor" => "cursor",
                "panels-top-left" or "layout" => "layout",
                "building-2" or "building" => "building",
                "fingerprint" => "identity",
                "activity" => "activity",
                "search" => "search",
                "info" => "info",
                _ => "box"
            };
        }

        /// <summary>
        /// Inline SVG for a component icon name. <paramref name="sizePt"/> is the printed
        /// size; stroke geometry scales with the viewBox so the line weight stays consistent.
        /// </summary>
        public static string Svg(string? name, float sizePt, string? color = null)
        {
            var key = Resolve(name);
            if (!Registry.TryGetValue(key, out var marks)) marks = Registry["box"];

            var size = sizePt.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var stroke = string.IsNullOrWhiteSpace(color) ? "currentColor" : color;

            return
                "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\" aria-hidden=\"true\"" +
                $" width=\"{size}pt\" height=\"{size}pt\"" +
                $" style=\"width:{size}pt;height:{size}pt;vertical-align:-0.14em\"" +
                $" fill=\"none\" stroke=\"{stroke}\" stroke-width=\"2\"" +
                " stroke-linecap=\"round\" stroke-linejoin=\"round\">" +
                marks +
                "</svg>";
        }
    }
}
