using System.Text.Json;
using ChatGptToPdf.API.Services.Helpers;
using Microsoft.Playwright;

namespace ChatGptToPdf.API.Services.Rendering
{
    /// <summary>
    /// Renders Mermaid diagrams to SVG inside the existing Chromium infrastructure.
    ///
    /// The Mermaid library is bundled with the application (pinned version) and injected
    /// inline, so rendering never needs the network. Each export gets its own browser context,
    /// every network request is aborted, a strict content-security-policy is applied, and
    /// Mermaid runs with <c>securityLevel: 'strict'</c>, HTML labels off and error rendering
    /// suppressed. The browser page is created only when a conversation really contains a
    /// Mermaid diagram.
    /// </summary>
    public sealed class MermaidDiagramRenderer
    {
        public const string LibraryVersion = "12.4.1";
        public const string LibraryRelativePath = "vendor/mermaid/mermaid.min.js";

        private const int MaxSourceChars = 60_000;
        private const int MaxDiagramsPerExport = 60;
        private const int PerDiagramTimeoutMs = 15_000;

        private readonly PlaywrightPdfEngine _engine;
        private readonly IWebHostEnvironment? _environment;
        private readonly ILogger<MermaidDiagramRenderer> _logger;

        private static readonly SemaphoreSlim LibraryLock = new(1, 1);
        private static string? _libraryScript;

        public MermaidDiagramRenderer(
            PlaywrightPdfEngine engine,
            IWebHostEnvironment? environment,
            ILogger<MermaidDiagramRenderer> logger)
        {
            _engine = engine;
            _environment = environment;
            _logger = logger;
        }

        /// <summary>
        /// Renders every distinct source once and returns the results keyed by source text.
        /// Individual failures are isolated: one bad diagram never stops the others, and the
        /// caller prints the original source with a clear note for each failed one.
        /// </summary>
        public async Task<IReadOnlyDictionary<string, MermaidRenderResult>> RenderAsync(
            IReadOnlyList<string> sources,
            CancellationToken cancellationToken = default)
        {
            var results = new Dictionary<string, MermaidRenderResult>(StringComparer.Ordinal);
            var pending = new List<string>();

            foreach (var source in sources)
            {
                if (results.ContainsKey(source) || pending.Contains(source)) continue;

                if (string.IsNullOrWhiteSpace(source))
                {
                    results[source] = MermaidRenderResult.Failure("the diagram source is empty");
                }
                else if (source.Length > MaxSourceChars)
                {
                    results[source] = MermaidRenderResult.Failure("the diagram source exceeds the supported size limit");
                }
                else if (pending.Count >= MaxDiagramsPerExport)
                {
                    results[source] = MermaidRenderResult.Failure("the conversation has more diagrams than one export renders");
                }
                else
                {
                    pending.Add(source);
                }
            }

            if (pending.Count == 0)
            {
                return results;
            }

            string? library = await GetLibraryScriptAsync();
            if (library == null)
            {
                _logger.LogError(
                    "Mermaid rendering skipped: the bundled library was not found at wwwroot/{Path}. " +
                    "Diagrams are preserved as labelled source.",
                    LibraryRelativePath);

                foreach (var source in pending)
                {
                    results[source] = MermaidRenderResult.Failure("the bundled Mermaid library is unavailable");
                }

                return results;
            }

            try
            {
                await _engine.RenderWithPageAsync(async (page, _) =>
                {
                    page.SetDefaultTimeout(PerDiagramTimeoutMs);

                    await page.SetContentAsync(ShellHtml(), new PageSetContentOptions
                    {
                        WaitUntil = WaitUntilState.Load,
                        Timeout = 30_000
                    });

                    await page.AddScriptTagAsync(new PageAddScriptTagOptions { Content = library });

                    var ready = await page.EvaluateAsync<bool>(
                        "() => typeof window.mermaid !== 'undefined' && typeof window.mermaid.render === 'function'");

                    if (!ready)
                    {
                        throw new InvalidOperationException("The bundled Mermaid library did not initialise.");
                    }

                    await page.EvaluateAsync(InitialiseScript());

                    for (var index = 0; index < pending.Count; index++)
                    {
                        var source = pending[index];
                        results[source] = await RenderOneAsync(page, source, index);
                    }

                    // Remove any temporary element Mermaid or a failed render left behind.
                    await page.EvaluateAsync(
                        "() => { document.querySelectorAll('[id^=\"mmd_\"], .mermaid-error').forEach(n => n.remove()); }");

                    return true;
                }, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Mermaid rendering session failed; every diagram falls back to its source");

                foreach (var source in pending)
                {
                    if (!results.ContainsKey(source) || results[source].Success)
                    {
                        results[source] = MermaidRenderResult.Failure("the diagram rendering session failed");
                    }
                }
            }

            return results;
        }

        private async Task<MermaidRenderResult> RenderOneAsync(IPage page, string source, int index)
        {
            var (cleaned, themeOverridden) = MermaidSupport.StripThemeDirectives(source);
            if (themeOverridden)
            {
                _logger.LogInformation(
                    "Mermaid diagram {Index}: removed a dark theme override so the diagram prints readably",
                    index + 1);
            }

            string? json;
            try
            {
                // The page's default timeout bounds this call; a single diagram that hangs
                // is reported as a timeout instead of stalling the export.
                json = await page.EvaluateAsync<string>(
                    RenderScript(),
                    new { source = cleaned, id = $"mmd_{index}" });
            }
            catch (TimeoutException)
            {
                _logger.LogWarning("Mermaid diagram {Index} timed out after {Timeout} ms", index + 1, PerDiagramTimeoutMs);
                return MermaidRenderResult.Failure("rendering timed out");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Mermaid diagram {Index} could not be evaluated", index + 1);
                return MermaidRenderResult.Failure("the diagram could not be rendered");
            }

            if (string.IsNullOrWhiteSpace(json))
            {
                return MermaidRenderResult.Failure("Mermaid returned no output");
            }

            RawResult? raw;
            try
            {
                raw = JsonSerializer.Deserialize<RawResult>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });
            }
            catch (JsonException)
            {
                return MermaidRenderResult.Failure("Mermaid returned unreadable output");
            }

            if (raw == null || !raw.Ok)
            {
                var reason = string.IsNullOrWhiteSpace(raw?.Error) ? "Mermaid could not draw this diagram" : raw!.Error!;
                _logger.LogWarning("Mermaid diagram {Index} failed: {Reason}", index + 1, reason);
                return MermaidRenderResult.Failure(reason);
            }

            var svg = MermaidSvgSanitizer.PrepareForPrint(raw.Svg);
            if (svg.Length == 0)
            {
                _logger.LogWarning("Mermaid diagram {Index} produced no usable SVG", index + 1);
                return MermaidRenderResult.Failure("Mermaid produced no usable SVG");
            }

            // Mermaid measures in CSS pixels; print uses points (1px = 0.75pt).
            var widthPt = raw.Width * 0.75f;
            var heightPt = raw.Height * 0.75f;

            if (!(widthPt > 0) || !(heightPt > 0))
            {
                return MermaidRenderResult.Failure("Mermaid produced a diagram with no measurable size");
            }

            return new MermaidRenderResult(true, svg, widthPt, heightPt, null);
        }

        private async Task<string?> GetLibraryScriptAsync()
        {
            if (_libraryScript != null) return _libraryScript;

            await LibraryLock.WaitAsync();
            try
            {
                if (_libraryScript != null) return _libraryScript;

                foreach (var candidate in LibraryCandidates())
                {
                    try
                    {
                        if (!File.Exists(candidate)) continue;

                        var script = await File.ReadAllTextAsync(candidate);
                        if (script.Length == 0) continue;

                        _libraryScript = script;
                        _logger.LogInformation(
                            "Mermaid {Version} library loaded for diagram rendering ({Bytes} bytes)",
                            LibraryVersion,
                            script.Length);
                        return _libraryScript;
                    }
                    catch (IOException ex)
                    {
                        _logger.LogWarning(ex, "Could not read the Mermaid library at {Path}", candidate);
                    }
                }

                return null;
            }
            finally
            {
                LibraryLock.Release();
            }
        }

        private IEnumerable<string> LibraryCandidates()
        {
            if (_environment != null)
            {
                var webRoot = _environment.WebRootPath;
                if (!string.IsNullOrWhiteSpace(webRoot))
                {
                    yield return Path.Combine(webRoot, LibraryRelativePath.Replace('/', Path.DirectorySeparatorChar));
                }

                if (!string.IsNullOrWhiteSpace(_environment.ContentRootPath))
                {
                    yield return Path.Combine(
                        _environment.ContentRootPath,
                        "wwwroot",
                        LibraryRelativePath.Replace('/', Path.DirectorySeparatorChar));
                }
            }

            // Test/published layouts copy the library next to the application binary.
            yield return Path.Combine(
                AppContext.BaseDirectory,
                "wwwroot",
                LibraryRelativePath.Replace('/', Path.DirectorySeparatorChar));

            yield return Path.Combine(
                AppContext.BaseDirectory,
                LibraryRelativePath.Replace('/', Path.DirectorySeparatorChar));
        }

        /// <summary>
        /// An empty, script-capable shell. All resources are blocked by the policy; the only
        /// script that may run is the library and the fixed render call injected by this class.
        /// </summary>
        private static string ShellHtml() =>
            "<!DOCTYPE html><html><head><meta charset=\"utf-8\">" +
            "<meta http-equiv=\"Content-Security-Policy\" content=\"" +
            "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; " +
            "font-src data:; img-src data:;\">" +
            "<style>body{margin:0;background:#fff;font-family:'Segoe UI',Arial,sans-serif;}</style>" +
            "</head><body></body></html>";

        private static string InitialiseScript() => """
            () => {
              const mm = window.mermaid;
              if (mm && typeof mm.initialize === 'function') {
                mm.initialize({
                  startOnLoad: false,
                  securityLevel: 'strict',
                  htmlLabels: false,
                  suppressErrorRendering: true,
                  maxTextSize: 50000,
                  maxEdges: 1000,
                  theme: 'base',
                  fontFamily: "'Segoe UI', Arial, sans-serif",
                  themeVariables: {
                    background: '#FFFFFF',
                    primaryColor: '#EEF2E0',
                    primaryTextColor: '#1A1A1A',
                    primaryBorderColor: '#9EAE6E',
                    secondaryColor: '#F1EEFF',
                    secondaryTextColor: '#1A1A1A',
                    secondaryBorderColor: '#B9A2FF',
                    tertiaryColor: '#FFF0F5',
                    tertiaryTextColor: '#1A1A1A',
                    lineColor: '#4A4A4A',
                    textColor: '#1A1A1A',
                    fontSize: '14px'
                  },
                  flowchart: { htmlLabels: false, useMaxWidth: true },
                  sequence: { useMaxWidth: true, wrap: true },
                  gantt: { useMaxWidth: true },
                  mindmap: { useMaxWidth: true },
                  class: { useMaxWidth: true }
                });
              }
            }
            """;

        private static string RenderScript() => """
            async (arg) => {
              const fail = (error) => JSON.stringify({ ok: false, error: String(error || 'Mermaid could not draw this diagram').slice(0, 300) });
              try {
                const mm = window.mermaid;
                if (!mm || typeof mm.render !== 'function') return fail('Mermaid is not available');

                const source = String(arg.source);

                // Validate first so a syntax error is reported as a rendering failure, not
                // as a half-drawn diagram.
                if (typeof mm.parse === 'function') {
                  await mm.parse(source);
                }

                const rendered = await mm.render(arg.id, source);
                const svg = rendered && rendered.svg ? String(rendered.svg) : '';
                if (svg.indexOf('<svg') < 0) return fail('Mermaid produced no SVG output');

                let width = 0;
                let height = 0;
                const host = document.createElement('div');
                host.style.cssText = 'position:fixed;left:-20000px;top:0;width:20000px;';
                host.innerHTML = svg;
                document.body.appendChild(host);

                const el = host.querySelector('svg');
                if (el) {
                  const vb = el.viewBox && el.viewBox.baseVal;
                  if (vb && vb.width > 0 && vb.height > 0) {
                    width = vb.width;
                    height = vb.height;
                  } else {
                    const rect = el.getBoundingClientRect();
                    width = rect.width;
                    height = rect.height;
                  }
                }

                host.remove();

                const temp = document.getElementById(arg.id);
                if (temp) temp.remove();

                if (!(width > 0) || !(height > 0)) return fail('Mermaid produced a diagram with no measurable size');

                return JSON.stringify({ ok: true, svg: svg, width: width, height: height });
              } catch (error) {
                const message = error && error.message ? error.message : error;
                return fail(message);
              }
            }
            """;

        private sealed class RawResult
        {
            public bool Ok { get; set; }
            public string? Svg { get; set; }
            public float Width { get; set; }
            public float Height { get; set; }
            public string? Error { get; set; }
        }
    }
}
