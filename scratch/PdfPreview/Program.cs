using System.Text;
using ChatGptToPdf.API.Models.Enums;
using ChatGptToPdf.API.Services.Helpers;
using ChatGptToPdf.API.Services.Implementations;
using ChatGptToPdf.API.Services.Rendering;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Configuration;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

var mode = args.Length > 0 ? args[0] : "full";
var sharePath = args[1];
var outPath = args.Length > 2 ? args[2] : "";

var html = File.ReadAllText(sharePath);
var messages = ChatParserHelper.ParseMessages(html);
Console.WriteLine($"messages: {messages.Count}");

IConfiguration configuration(int hosts)
{
    var builder = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PdfSettings:AllowedImageHosts:0"] = "openai.com",
            ["PdfSettings:AllowedImageHosts:1"] = "oaistatic.com",
            ["PdfSettings:AllowedImageHosts:2"] = "oaiusercontent.com"
        })
        .Build();
    return builder;
}

var engine = new PlaywrightPdfEngine(
    new PlaywrightPdfEngine.EngineOptions(2),
    NullLogger<PlaywrightPdfEngine>.Instance);
var generator = new HtmlPdfGeneratorService(
    null!,
    configuration(3),
    NullLogger<HtmlPdfGeneratorService>.Instance,
    engine,
    new SimpleHttpClientFactory());

if (mode == "dump")
{
    var idx = int.Parse(args[1]);
    Console.WriteLine(messages[idx].Content);
}
else if (mode == "dumpall")
{
    for (var i = 0; i < messages.Count; i++)
    {
        var dir = args.Length > 2 ? args[2] : "dump";
        Directory.CreateDirectory(dir);
        var name = Path.Combine(dir, $"msg-{i:00}.txt");
        File.WriteAllText(name, messages[i].Content ?? "");
    }
    Console.WriteLine($"wrote {messages.Count} files");
}
else if (mode == "find")
{
    var needle = args.Length > 3 ? args[3] : "";
    for (var i = 0; i < messages.Count; i++)
    {
        if (messages[i].Content?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true)
        {
            Console.WriteLine($"{i} ({messages[i].SenderType}) len={messages[i].Content?.Length}");
        }
    }
}
else if (mode == "quiz")
{
    var map = QuizAnswerDetector.Analyze(messages);
    foreach (var kv in map.OrderBy(pair => pair.Key))
    {
        var q = kv.Value;
        var stem = (q.StemMarkdown ?? "").Replace("\n", " ");
        if (stem.Length > 70) stem = stem[..70];
        Console.WriteLine($"msg {kv.Key} #{q.Number} conf={q.Confidence} label={q.CorrectAnswerLabel ?? "-"} text={q.CorrectAnswerText ?? "-"} opts={q.Options.Count} markup={q.HasComponentMarkup}");
        Console.WriteLine($"   stem: {stem}");
    }
}
else if (mode == "full")
{
    var pdf = await generator.GeneratePdfAsync(messages, "ChatGPT Conversation", "ChatGPT");
    File.WriteAllBytes(outPath, pdf);
    Console.WriteLine($"wrote {outPath}: {pdf.Length} bytes");
}
else if (mode == "replay")
{
    for (var i = 1; i < messages.Count; i++)
    {
        var a = messages[i - 1];
        var b = messages[i];
        if (a.SenderType != SenderType.Assistant || b.SenderType != SenderType.Assistant) continue;
        var shared = Math.Min(a.Content?.Length ?? 0, b.Content?.Length ?? 0);
        var common = 0;
        if (shared > 0)
        {
            var ca = a.Content!;
            var cb = b.Content!;
            var compare = Math.Min(shared, ca.Length);
            var tailA = ca[^compare..];
            var tailB = cb[^compare..];
            for (var j = tailA.Length - 1; j >= 0; j--)
            {
                if (tailA[j] != tailB[j]) break;
                common++;
            }
        }
        Console.WriteLine($"{i - 1}->{i}: lens {a.Content?.Length}/{b.Content?.Length} commonTail={common}");
    }
}
else if (mode == "prefix")
{
    for (var i = 1; i < messages.Count; i++)
    {
        var a = messages[i - 1];
        var b = messages[i];
        if (a.SenderType != SenderType.Assistant || b.SenderType != SenderType.Assistant) continue;
        var ca = a.Content ?? "";
        var cb = b.Content ?? "";
        var take = Math.Min(160, ca.Length);
        if (take == 0) { Console.WriteLine($"{i-1}->{i}: short prev"); continue; }
        var headA = ca[..take].TrimEnd();
        var contained = cb.Contains(headA, StringComparison.Ordinal);
        var at = contained ? cb.IndexOf(headA[..Math.Min(80, headA.Length)], StringComparison.Ordinal) : -1;
        Console.WriteLine($"{i-1}->{i}: lens {ca.Length}/{cb.Length} head160Contained={contained} at={at}");
    }
}
else if (mode == "html")
{
    // Render only the document HTML (no images resolved) for structural inspection.
    var (docHtml, _) = ConversationHtmlRenderer.RenderDocumentWithDiagnostics(
        "ChatGPT Conversation", "ChatGPT", messages, MarkdownTheme.ChatGPT,
        new Dictionary<string, byte[]>(), null);
    File.WriteAllText(string.IsNullOrEmpty(outPath) ? "doc.html" : outPath, docHtml);
    Console.WriteLine($"wrote {outPath}: {docHtml.Length} chars");
}
else if (mode == "head")
{
    DumpHead(messages);
}
else if (mode == "cont")
{
    for (var i = 1; i < messages.Count; i++)
    {
        var a = messages[i - 1];
        var b = messages[i];
        if (a.SenderType != SenderType.Assistant || b.SenderType != SenderType.Assistant) continue;
        var ca = a.Content ?? "";
        var cb = b.Content ?? "";
        var probe = Math.Min(ca.Length, 800);
        var embedded = probe > 0 && cb.Contains(ca[..probe], StringComparison.Ordinal);
        Console.WriteLine($"{i - 1}->{i}: lens {ca.Length}/{cb.Length} embedded={embedded}");
    }
}
else if (mode == "icons")
{
    for (var i = 0; i < messages.Count; i++)
    {
        var m = messages[i];
        var oneLine = Regex.Replace(m.Content ?? "", "\\s+", " ");
        Console.WriteLine($"===== {i} ({m.SenderType}) len={m.Content?.Length}");
        Console.WriteLine("  START: " + (oneLine.Length > 160 ? oneLine[..160] : oneLine));
        Console.WriteLine("  END:   " + (oneLine.Length > 160 ? oneLine[^160..] : oneLine));
    }
}
else // icons census
{
    var names = new Dictionary<string, int>(StringComparer.Ordinal);
    foreach (var msg in messages)
    {
        foreach (var node in Walk(ChatGptContentParser.Parse(msg.Content)))
        {
            if (node.Kind == ContentNodeKind.Element &&
                node.Tag.Equals("icon", StringComparison.OrdinalIgnoreCase))
            {
                var name = node.GetAttr("name") ?? "<none>";
                names[name] = names.GetValueOrDefault(name) + 1;
            }
        }
    }
    foreach (var (name, count) in names.OrderByDescending(kv => kv.Value))
    {
        Console.WriteLine($"{count}\t{name}");
    }
}

static void DumpHead(List<ChatMessage> messages)
{
    for (var i = 0; i < messages.Count; i++)
    {
        var m = messages[i];
        var oneLine = Regex.Replace(m.Content ?? "", "\\s+", " ");
        Console.WriteLine($"===== {i} ({m.SenderType}) len={m.Content?.Length}");
        Console.WriteLine("  START: " + (oneLine.Length > 160 ? oneLine[..160] : oneLine));
        Console.WriteLine("  END:   " + (oneLine.Length > 160 ? oneLine[^160..] : oneLine));
    }
}

static IEnumerable<ContentNode> Walk(IEnumerable<ContentNode> nodes)
{
    foreach (var node in nodes)
    {
        yield return node;
        foreach (var child in Walk(node.Children)) yield return child;
    }
}

internal sealed class SimpleHttpClientFactory : IHttpClientFactory
{
    private readonly HttpClient _client = new() { Timeout = TimeSpan.FromSeconds(30) };

    public SimpleHttpClientFactory()
    {
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
    }

    public HttpClient CreateClient(string name) => _client;
}
