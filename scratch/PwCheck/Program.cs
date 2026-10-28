using Microsoft.Playwright;

const string Workload =
    "<tr><td class=\"c-first\"><code>DesktopViewer</code></td><td>Rather long responsibilities prose goes here in several words and maybe quite extended text to push the table wider on repeated lines</td><td>Some more must-not-own prose for the third column as well</td></tr>" +
    "<tr><td class=\"c-first\"><code>Transport.WebRtc</code></td><td>WebRTC media data transport adapter prose</td><td>Product authorization rules</td></tr>" +
    "<tr><td class=\"c-first\"><code>HostAgent</code></td><td>Interactive desktop capture prose</td><td>Cloud identity administration</td></tr>";

const string BaseCss = """
    @page { size: A4; margin: 15mm; }
    body { font-family:'Segoe UI', sans-serif; font-size:12px; color:#09090B; }
    table { width:100%; border-collapse:collapse; margin:12px 0; }
    th { padding:10px; font-size:11.7px; font-weight:700; text-align:left; background:#ECFDF5; color:#065F46; }
    td { border-bottom:.7px solid #F4F4F5; padding:8px 12px; font-size:12px; line-height:1.45; vertical-align:top;
         overflow-wrap:break-word; word-break:normal; hyphens:auto; }
    td:first-child { min-width:104px; }
    td.c-first { font-weight:700; }
    code { font-family:Consolas, monospace; font-size:12.6px; background:#F4F4F5; padding:0 3px; border-radius:4px; overflow-wrap:anywhere; }
    """;

const string VariantNoHyph = BaseCss + " td { hyphens:none; }";
const string VariantNormal = BaseCss + " td { overflow-wrap:normal !important; } code { overflow-wrap:normal !important; }";
const string VariantNoMin = BaseCss + " td:first-child { min-width:0; }";
const string VariantFit = BaseCss + " td:first-child { width:max(104px, min-content); }";
const string VariantFixed = BaseCss + " table { table-layout:fixed; } tr td:first-child { width:150px; }";

var variants = new (string Title, string Css)[]
{
    ("A baseline (current CSS)", BaseCss),
    ("B hyphens:none", VariantNoHyph),
    ("C overflow-wrap normal everywhere", VariantNormal),
    ("D no min-width", VariantNoMin),
    ("E width:max(min-content)", VariantFit),
    ("F fixed layout + explicit first col", VariantFixed),
};

int n = 0;
var sb = new System.Text.StringBuilder();
foreach (var (title, css) in variants)
{
    n++;
    sb.Append($"""
        <section>
        <h3>{n}. {title}</h3>
        <table><thead><tr><th>Component</th><th>Responsibilities</th><th>Must not own</th></tr></thead><tbody>{Workload}</tbody></table>
        </section><div style="break-after:page"></div>
        """);
    // I can't dynamically patch per-variant styles in one document easily,
}

// Each variant needs its own stylesheet: render one page per variant sequentially.
using var playwright = await Playwright.CreateAsync();
await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
var context = await browser.NewContextAsync(new() { JavaScriptEnabled = false });
var page = await context.NewPageAsync();

var pdfs = new List<byte[]>();
foreach (var (title, css) in variants)
{
    var html = $"<html><head><style>{css}</style></head><body><h3>{title}</h3><table><thead><tr><th>Component</th><th>Responsibilities</th><th>Must not own</th></tr></thead><tbody>{Workload}</tbody></table></body></html>";
    await page.SetContentAsync(html, new() { WaitUntil = WaitUntilState.Load });
    var pdf = await page.PdfAsync(new() { Format = "A4", PrintBackground = true, Margin = new() { Top = "15mm", Bottom = "15mm", Left = "15mm", Right = "15mm" } });
    pdfs.Add(pdf);
    Console.WriteLine($"{title}: {pdf.Length} bytes");

    // Also measure the actual first-column width via DOM.
    var width = await page.EvaluateAsync<string>("() => { const td = document.querySelector('td'); return getComputedStyle(td).width + ' / minContent=' + td.style.width; }");
    Console.WriteLine("  measured td width: " + width);
}

for (var i = 0; i < pdfs.Count; i++)
{
    var path = $"C:\\Users\\svard\\OneDrive\\Documents\\New folder\\CHATGPT_TO_PDF_CONVERTOR\\scratch\\probe-{i}.pdf";
    System.IO.File.WriteAllBytes(path, pdfs[i]);
}
Console.WriteLine("done");
