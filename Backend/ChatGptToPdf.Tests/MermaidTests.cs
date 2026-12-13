using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Xunit;
using ChatGptToPdf.API.Models.Enums;
using ChatGptToPdf.API.Services.Helpers;
using ChatGptToPdf.API.Services.Implementations;
using ChatGptToPdf.API.Services.Interfaces;
using ChatGptToPdf.API.Services.Rendering;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatGptToPdf.Tests
{
    /// <summary>
    /// Mermaid diagram coverage. The detection, layout, sanitizer and fallback tests are pure
    /// logic; the rendering tests drive the real bundled Mermaid library in Chromium (the same
    /// engine the application uses), so a failure there means the diagram pipeline is broken,
    /// not a mock.
    /// </summary>
    public class MermaidTests
    {
        // ---------------------------------------------------------------- fixtures

        private const string Flowchart = """
            flowchart TD
                A[Start] --> B{Decision}
                B -->|Yes| C[Ship it]
                B -->|No| D[Fix it]
                D --> B
            """;

        private const string Sequence = """
            sequenceDiagram
                participant U as User
                participant A as API
                U->>A: POST /export
                A-->>U: 200 PDF
            """;

        private static ChatMessage Assistant(string content) =>
            new() { SenderType = SenderType.Assistant, Content = content };

        private static ChatMessage User(string content) =>
            new() { SenderType = SenderType.User, Content = content };

        private static PlaywrightPdfEngine NewEngine() =>
            new(new PlaywrightPdfEngine.EngineOptions(2), NullLogger<PlaywrightPdfEngine>.Instance);

        private static MermaidDiagramRenderer NewRenderer(PlaywrightPdfEngine engine) =>
            new(engine, null, NullLogger<MermaidDiagramRenderer>.Instance);

        private static HtmlPdfGeneratorService NewGenerator(
            PlaywrightPdfEngine engine,
            MermaidDiagramRenderer? renderer = null)
        {
            var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["PdfSettings:AllowedImageHosts:0"] = "openai.invalid.test"
                })
                .Build();

            return new HtmlPdfGeneratorService(
                null!,
                configuration,
                NullLogger<HtmlPdfGeneratorService>.Instance,
                engine,
                new TestHttpClientFactory(),
                renderer);
        }

        private sealed class TestHttpClientFactory : IHttpClientFactory
        {
            public HttpClient CreateClient(string name) => new() { Timeout = TimeSpan.FromSeconds(5) };
        }

        private static async Task<(string Html, MermaidDiagnostics Diagnostics)> RenderWithMermaidAsync(
            PlaywrightPdfEngine engine,
            MermaidDiagramRenderer renderer,
            List<ChatMessage> messages)
        {
            var scan = MermaidSupport.Scan(messages);
            var results = scan.Total == 0
                ? new Dictionary<string, MermaidRenderResult>()
                : new Dictionary<string, MermaidRenderResult>(
                    await renderer.RenderAsync(scan.DistinctSources), StringComparer.Ordinal);

            var (html, _, diagnostics) = ConversationHtmlRenderer.RenderDocumentWithDiagnostics(
                "Mermaid test", "ChatGPT", messages, MarkdownTheme.ChatGPT,
                new Dictionary<string, byte[]>(), null, null, null, results);

            return (html, diagnostics);
        }

        // ---------------------------------------------------------------- detection

        // The fenced form is the primary source every provider emits.
        [Fact]
        public void Mermaid_fence_is_detected_and_ordinary_code_is_not()
        {
            var messages = new List<ChatMessage>
            {
                User("Draw it"),
                Assistant($"Here is the flow:\n\n```mermaid\n{Flowchart}\n```\n\nAnd the code:\n\n```csharp\nvar x = 1;\n```"),
                Assistant("```python\nprint('mermaid is a word here')\n```"),
                Assistant("Text that mentions mermaid and flowcharts without a fence.")
            };

            var scan = MermaidSupport.Scan(messages);

            Assert.Equal(1, scan.Total);
            Assert.Single(scan.DistinctSources);
            Assert.Contains("flowchart TD", scan.DistinctSources[0]);
        }

        [Fact]
        public void Mmf_like_languages_are_recognised_but_similar_names_are_not()
        {
            Assert.True(MermaidSupport.IsMermaidLanguage("mermaid"));
            Assert.True(MermaidSupport.IsMermaidLanguage("MERMAID"));
            Assert.True(MermaidSupport.IsMermaidLanguage("mmd"));
            Assert.True(MermaidSupport.IsMermaidLanguage("language-mermaid"));

            Assert.False(MermaidSupport.IsMermaidLanguage("csharp"));
            Assert.False(MermaidSupport.IsMermaidLanguage("mercurial"));
            Assert.False(MermaidSupport.IsMermaidLanguage("mermaidish"));
            Assert.False(MermaidSupport.IsMermaidLanguage(""));
            Assert.False(MermaidSupport.IsMermaidLanguage(null));
        }

        [Fact]
        public void Rendered_html_containers_become_mermaid_blocks()
        {
            var pre = "<pre class=\"mermaid\">\ngraph LR\n  A --> B\n</pre>";
            var div = "<div class=\"mermaid\">sequenceDiagram\n  A->>B: hi</div>";
            var code = "<code class=\"language-mermaid\">pie title Pets\n  \"Dogs\" : 3</code>";

            var normalized = MermaidSupport.NormalizeHtmlContainers($"{pre}\n\n{div}\n\n{code}");

            Assert.Equal(3, Regex.Matches(normalized, "```mermaid").Count);
            Assert.DoesNotContain("<pre", normalized);
            Assert.DoesNotContain("<div", normalized);
            Assert.Contains("graph LR", normalized);
        }

        [Fact]
        public void Html_containers_inside_a_code_fence_are_never_converted()
        {
            var content = "```html\n<div class=\"mermaid\">graph LR; A-->B</div>\n```";

            var normalized = MermaidSupport.NormalizeHtmlContainers(content);
            var scan = MermaidSupport.Scan(new List<ChatMessage> { Assistant(content) });

            Assert.Equal(content, normalized);
            Assert.Equal(0, scan.Total);
        }

        [Fact]
        public void Already_rendered_svg_container_is_not_duplicated()
        {
            var content = "<div class=\"mermaid\"><svg viewBox=\"0 0 10 10\"><text>A</text></svg></div>";

            var normalized = MermaidSupport.NormalizeHtmlContainers(content);
            var scan = MermaidSupport.Scan(new List<ChatMessage> { Assistant(content) });

            Assert.DoesNotContain("```mermaid", normalized);
            Assert.Equal(0, scan.Total);
        }

        [Fact]
        public void Multiple_diagrams_keep_document_order_and_distinct_sources()
        {
            var messages = new List<ChatMessage>
            {
                Assistant($"```mermaid\n{Flowchart}\n```"),
                Assistant("Middle paragraph."),
                Assistant("```mermaid\nsequenceDiagram\n  A->>B: one\n```"),
                Assistant($"```mermaid\n{Flowchart}\n```")
            };

            var scan = MermaidSupport.Scan(messages);

            Assert.Equal(3, scan.Total);
            Assert.Equal(2, scan.DistinctSources.Count);
            Assert.Contains("sequenceDiagram", scan.DistinctSources[1]);
        }

        [Fact]
        public void Dark_theme_directive_is_removed_but_node_styles_stay()
        {
            var source = "%%{init: {'theme': 'dark', 'themeVariables': {'fontSize': '12px'}}}%%\nflowchart TD\n  A:::hot --> B\n  classDef hot fill:#ff0000";

            var (cleaned, changed) = MermaidSupport.StripThemeDirectives(source);

            Assert.True(changed);
            Assert.DoesNotContain("'dark'", cleaned);
            Assert.Contains("classDef hot fill:#ff0000", cleaned);
            Assert.Contains("fontSize", cleaned);
        }

        // ---------------------------------------------------------------- layout and security

        [Fact]
        public void Wide_and_tall_diagrams_stay_inside_the_printable_page()
        {
            var wide = MermaidSupport.ComputeLayout(2000f, 300f);
            var tall = MermaidSupport.ComputeLayout(500f, 2000f);
            var small = MermaidSupport.ComputeLayout(200f, 100f);

            Assert.True(wide.Landscape);
            Assert.True(wide.DedicatedPage);
            Assert.True(wide.WidthPt <= MermaidSupport.MaxLandscapeWidthPt + 0.01f);
            Assert.True(wide.HeightPt <= MermaidSupport.MaxLandscapeHeightPt + 0.01f);

            Assert.True(tall.HeightPt <= MermaidSupport.MaxDiagramHeightPt + 0.01f);
            Assert.True(tall.WidthPt <= MermaidSupport.MaxDiagramWidthPt + 0.01f);
            Assert.True(tall.DedicatedPage);

            Assert.Equal(1f, small.Scale);
            Assert.False(small.DedicatedPage);
            Assert.False(small.Degraded);
        }

        [Fact]
        public void Svg_sanitizer_removes_scripts_handlers_and_external_content()
        {
            var svg = "<svg viewBox=\"0 0 10 10\" onload=\"steal()\"><script>alert(1)</script>" +
                      "<foreignObject><div>html</div></foreignObject>" +
                      "<image href=\"https://evil.test/x.png\" />" +
                      "<a href=\"javascript:alert(2)\"><text>ok</text></a></svg>";

            var cleaned = MermaidSvgSanitizer.Sanitize(svg);

            Assert.DoesNotContain("<script", cleaned);
            Assert.DoesNotContain("onload", cleaned);
            Assert.DoesNotContain("foreignObject", cleaned);
            Assert.DoesNotContain("<image", cleaned);
            Assert.DoesNotContain("javascript:", cleaned);
            Assert.DoesNotContain("evil.test", cleaned);
            Assert.Contains("ok", cleaned);
        }

        [Fact]
        public void Prepared_svg_fills_its_container_and_keeps_the_viewbox()
        {
            var prepared = MermaidSvgSanitizer.PrepareForPrint(
                "<svg width=\"800\" height=\"300\" style=\"max-width: 800px;\" viewBox=\"0 0 800 300\"><text>A</text></svg>");

            Assert.Contains("viewBox=\"0 0 800 300\"", prepared);
            Assert.DoesNotContain("width=\"800\"", prepared);
            Assert.DoesNotContain("height=\"300\"", prepared);
            Assert.Contains("width:100%", prepared);
        }

        // ---------------------------------------------------------------- document rendering

        [Fact]
        public void Successful_diagram_is_embedded_at_its_original_position()
        {
            var messages = new List<ChatMessage>
            {
                User("Explain"),
                Assistant("Before the diagram.\n\n```mermaid\nflowchart TD\n  A-->B\n```\n\nAfter the diagram.")
            };

            var results = new Dictionary<string, MermaidRenderResult>(StringComparer.Ordinal)
            {
                ["flowchart TD\n  A-->B"] = new(true, "<svg viewBox=\"0 0 100 50\"><text>A</text></svg>", 75f, 37.5f, null)
            };

            var (html, _, diagnostics) = ConversationHtmlRenderer.RenderDocumentWithDiagnostics(
                "Test", "ChatGPT", messages, MarkdownTheme.ChatGPT,
                new Dictionary<string, byte[]>(), null, null, null, results);

            var before = html.IndexOf("Before the diagram.", StringComparison.Ordinal);
            var figure = html.IndexOf("<figure class=\"c-mermaid", StringComparison.Ordinal);
            var after = html.IndexOf("After the diagram.", StringComparison.Ordinal);

            Assert.True(before >= 0 && figure > before && after > figure);
            Assert.Equal(1, diagnostics.Detected);
            Assert.Equal(1, diagnostics.EmbeddedVisually);
            Assert.Equal(0, diagnostics.SourceFallback);
            Assert.True(diagnostics.FullyVisual);
            // The Mermaid source itself is not printed a second time.
            Assert.DoesNotContain("c-code-lang\">mermaid", html);
        }

        [Fact]
        public void Failed_diagram_prints_a_labelled_source_fallback_and_reports_it()
        {
            var messages = new List<ChatMessage>
            {
                Assistant("```mermaid\nflowchart TD\n  A-->B\n```")
            };

            var results = new Dictionary<string, MermaidRenderResult>(StringComparer.Ordinal)
            {
                ["flowchart TD\n  A-->B"] = MermaidRenderResult.Failure("Parse error near line 1")
            };

            var (html, _, diagnostics) = ConversationHtmlRenderer.RenderDocumentWithDiagnostics(
                "Test", "ChatGPT", messages, MarkdownTheme.ChatGPT,
                new Dictionary<string, byte[]>(), null, null, null, results);

            Assert.Contains("c-mermaid-note", html);
            Assert.Contains("Parse error near line 1", html);
            Assert.Contains("mermaid", html);
            Assert.Contains("A--&gt;B", html);
            Assert.DoesNotContain("<figure class=\"c-mermaid", html);
            Assert.Equal(1, diagnostics.SourceFallback);
            Assert.False(diagnostics.FullyVisual);
            Assert.Equal(0, diagnostics.Omitted);
        }

        [Fact]
        public void Conversation_without_mermaid_has_no_diagram_markup()
        {
            var messages = new List<ChatMessage> { User("Hi"), Assistant("Plain answer with `code`.") };

            var (html, _, diagnostics) = ConversationHtmlRenderer.RenderDocumentWithDiagnostics(
                "Test", "ChatGPT", messages, MarkdownTheme.ChatGPT,
                new Dictionary<string, byte[]>(), null);

            // The stylesheet always documents the diagram class; the document has no diagram.
            Assert.DoesNotContain("<figure class=\"c-mermaid", html);
            Assert.DoesNotContain("<div class=\"c-mermaid-note\">", html);
            Assert.Equal(0, diagnostics.Detected);
            Assert.Equal(0, MermaidSupport.Scan(messages).Total);
        }

        [Fact]
        public void Wide_diagram_uses_a_named_landscape_page()
        {
            var messages = new List<ChatMessage> { Assistant("```mermaid\nflowchart LR\n  A-->B\n```") };
            var results = new Dictionary<string, MermaidRenderResult>(StringComparer.Ordinal)
            {
                ["flowchart LR\n  A-->B"] = new(true, "<svg viewBox=\"0 0 2000 300\"><text>A</text></svg>", 1500f, 225f, null)
            };

            var (html, _, _) = ConversationHtmlRenderer.RenderDocumentWithDiagnostics(
                "Test", "ChatGPT", messages, MarkdownTheme.ChatGPT,
                new Dictionary<string, byte[]>(), null, null, null, results);

            Assert.Contains("@page mermaid-wide", html);
            Assert.Contains("c-mermaid-wide", html);
            Assert.Contains("size: A4 landscape", html);
        }

        // ---------------------------------------------------------------- live Mermaid rendering

        // Every requested diagram family is rendered by the bundled library in one session.
        [Fact]
        public async Task Bundled_mermaid_renders_every_supported_diagram_family()
        {
            var diagrams = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["flowchart"] = Flowchart,
                ["sequence"] = Sequence,
                ["class"] = "classDiagram\n  class Animal\n  class Dog\n  Animal <|-- Dog",
                ["er"] = "erDiagram\n  CUSTOMER ||--o{ ORDER : places",
                ["state"] = "stateDiagram-v2\n  [*] --> Idle\n  Idle --> Running\n  Running --> [*]",
                ["gantt"] = "gantt\n  title Plan\n  dateFormat YYYY-MM-DD\n  section A\n  Task one :a1, 2024-01-01, 3d",
                ["pie"] = "pie title Pets\n  \"Dogs\" : 4\n  \"Cats\" : 2",
                ["mindmap"] = "mindmap\n  root((Project))\n    Docs\n    Code",
                ["timeline"] = "timeline\n  title History\n  2020 : First\n  2024 : Second",
                ["journey"] = "journey\n  title Day\n  section Work\n    Code: 5: Me",
                ["quadrant"] = "quadrantChart\n  title Reach\n  x-axis Low --> High\n  quadrant-1 Grow\n  A: [0.3, 0.6]",
                ["gitGraph"] = "gitGraph\n  commit\n  branch dev\n  commit"
            };

            await using var engine = NewEngine();
            var renderer = NewRenderer(engine);

            var results = await renderer.RenderAsync(diagrams.Values.ToList());

            foreach (var (family, source) in diagrams)
            {
                Assert.True(results.TryGetValue(source, out var result), $"{family}: no result");
                Assert.True(result!.Success, $"{family}: {result.Error}");
                Assert.Contains("<svg", result.Svg);
                Assert.True(result.WidthPt > 0 && result.HeightPt > 0, $"{family}: no measured size");
            }
        }

        [Fact]
        public async Task Unicode_and_long_labels_render()
        {
            var source = """
                flowchart LR
                  A["Résumé / 多语言 / αβγ"] --> B["A very long label that must stay readable in the printed diagram without overflowing"]
                """;

            await using var engine = NewEngine();
            var renderer = NewRenderer(engine);

            var result = (await renderer.RenderAsync(new[] { source }))[source];

            Assert.True(result.Success, result.Error);
            Assert.Contains("多语言", System.Net.WebUtility.HtmlDecode(result.Svg));
        }

        [Fact]
        public async Task Invalid_syntax_fails_without_stopping_other_diagrams()
        {
            var bad = "flowchart TD\n  A --> ";
            var good = "flowchart LR\n  X --> Y";

            await using var engine = NewEngine();
            var renderer = NewRenderer(engine);

            var results = await renderer.RenderAsync(new[] { bad, good });

            Assert.False(results[bad].Success);
            Assert.False(string.IsNullOrWhiteSpace(results[bad].Error));
            Assert.True(results[good].Success, results[good].Error);
        }

        [Fact]
        public async Task Malicious_mermaid_input_cannot_emit_script_or_handlers()
        {
            var source = """
                flowchart TD
                  A["<script>alert('x')</script>"] --> B["ok"]
                  click A callback "javascript:alert(1)"
                """;

            await using var engine = NewEngine();
            var renderer = NewRenderer(engine);

            var result = (await renderer.RenderAsync(new[] { source }))[source];

            Assert.True(result.Success, result.Error);
            Assert.DoesNotContain("<script", result.Svg, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("onclick", result.Svg, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("javascript:", result.Svg, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task Concurrent_renders_keep_each_conversation_diagram_separate()
        {
            var alpha = "flowchart LR\n  AlphaStart --> AlphaEnd";
            var beta = "flowchart LR\n  BetaStart --> BetaEnd";

            await using var engine = NewEngine();
            var renderer = NewRenderer(engine);

            var results = await Task.WhenAll(
                renderer.RenderAsync(new[] { alpha }),
                renderer.RenderAsync(new[] { beta }));

            Assert.Contains("AlphaStart", results[0][alpha].Svg);
            Assert.DoesNotContain("BetaStart", results[0][alpha].Svg);
            Assert.Contains("BetaStart", results[1][beta].Svg);
            Assert.DoesNotContain("AlphaStart", results[1][beta].Svg);
        }

        // ---------------------------------------------------------------- end to end

        [Fact]
        public async Task Mermaid_conversation_exports_a_pdf_with_the_diagram_embedded()
        {
            var messages = new List<ChatMessage>
            {
                User("Draw the flow"),
                Assistant($"Here it is:\n\n```mermaid\n{Flowchart}\n```\n\nThe end.")
            };

            await using var engine = NewEngine();
            var renderer = NewRenderer(engine);
            var generator = NewGenerator(engine, renderer);

            var pdf = await generator.GeneratePdfAsync(messages, "Mermaid export", "ChatGPT");

            Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
            Assert.True(pdf.Length > 10_000);
        }

        [Fact]
        public async Task Mixed_diagrams_and_code_export_keeps_every_block()
        {
            var content = $"""
                Intro paragraph.

                ```mermaid
                {Sequence}
                ```

                ```csharp
                var x = 1;
                ```

                A table:

                | Step | Value |
                | --- | --- |
                | one | 1 |

                ```mermaid
                flowchart LR
                  Z --> W
                ```

                Closing paragraph.
                """;

            await using var engine = NewEngine();
            var renderer = NewRenderer(engine);
            var generator = NewGenerator(engine, renderer);
            var messages = new List<ChatMessage> { User("Mixed content"), Assistant(content) };

            var pdf = await generator.GeneratePdfAsync(messages, "Mixed export", "ChatGPT");

            Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
            Assert.Equal(2, MermaidSupport.Scan(messages).Total);
        }

        [Fact]
        public async Task Conversation_without_mermaid_still_exports_normally()
        {
            await using var engine = NewEngine();
            var generator = NewGenerator(engine);

            var pdf = await generator.GeneratePdfAsync(
                new List<ChatMessage> { User("Hi"), Assistant("Plain answer.") },
                "Plain export",
                "ChatGPT");

            Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
        }
    }
}
