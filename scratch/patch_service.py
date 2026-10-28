import io

NL = '\r\n'
path = 'Backend/ChatGptToPdf.API/Services/Implementations/PdfGeneratorService.cs'
s = io.open(path, encoding='utf-8', newline='').read()


def rep(old, new, count=1):
    global s
    old = old.replace('\n', NL)
    new = new.replace('\n', NL)
    assert s.count(old) == count, f'anchor count {s.count(old)} for {old[:70]!r}'
    s = s.replace(old, new, count)


# 1. Fields + constructor
rep('''        private readonly IWebHostEnvironment _environment;
        private readonly IConfiguration _configuration;
        private readonly ILogger<PdfGeneratorService> _logger;
''',
'''        private readonly IWebHostEnvironment _environment;
        private readonly IConfiguration _configuration;
        private readonly ILogger<PdfGeneratorService> _logger;
        private readonly IHttpClientFactory? _httpClientFactory;

        private static readonly Lazy<HttpClient> FallbackHttpClient =
            new(() => new HttpClient { Timeout = TimeSpan.FromSeconds(30) });
''')

rep('''        public PdfGeneratorService(
            IWebHostEnvironment environment,
            IConfiguration configuration,
            ILogger<PdfGeneratorService> logger)
        {
            _environment = environment;
            _configuration = configuration;
            _logger = logger;
''',
'''        public PdfGeneratorService(
            IWebHostEnvironment environment,
            IConfiguration configuration,
            ILogger<PdfGeneratorService> logger,
            IHttpClientFactory? httpClientFactory = null)
        {
            _environment = environment;
            _configuration = configuration;
            _logger = logger;
            _httpClientFactory = httpClientFactory;
''')

# 2. ChatGPT pipeline: prefetch images, pass the context into every message renderer
rep('''            return await Task.Run(() =>
            {
                try
                {
                    _logger.LogInformation($"Generating beautified ChatGPT PDF for {messages.Count} messages");''',
'''            var renderContext = await BuildRenderContextAsync(messages);

            return await Task.Run(() =>
            {
                try
                {
                    _logger.LogInformation($"Generating beautified ChatGPT PDF for {messages.Count} messages");''')

rep('''                                                    .Element(userContainer => RenderUserMessage(userContainer, msg));''',
'''                                                    .Element(userContainer => RenderUserMessage(userContainer, msg, renderContext));''')

rep('''                                                RenderAssistantMessage(msgContainer, msg);''',
'''                                                RenderAssistantMessage(msgContainer, msg, renderContext);''')

rep('''        private void RenderUserMessage(IContainer container, ChatMessage msg)''',
'''        private void RenderUserMessage(IContainer container, ChatMessage msg, PdfRenderContext renderContext)''')

rep('''        private void RenderAssistantMessage(IContainer container, ChatMessage msg)''',
'''        private void RenderAssistantMessage(IContainer container, ChatMessage msg, PdfRenderContext renderContext)''')

# 3. Gemini pipeline
rep('''        private async Task<byte[]> GenerateGeminiPdfAsync(List<ChatMessage> messages, string pdfName)''',
'''        private async Task<byte[]> GenerateGeminiPdfAsync(List<ChatMessage> messages, string pdfName)''')

rep('''                                                    .Element(userContainer => RenderGeminiUserMessage(userContainer, msg));''',
'''                                                    .Element(userContainer => RenderGeminiUserMessage(userContainer, msg, renderContext));''')

rep('''                                                RenderGeminiAssistantMessage(msgContainer, msg);''',
'''                                                RenderGeminiAssistantMessage(msgContainer, msg, renderContext);''')

rep('''        private void RenderGeminiUserMessage(IContainer container, ChatMessage msg)''',
'''        private void RenderGeminiUserMessage(IContainer container, ChatMessage msg, PdfRenderContext renderContext)''')

rep('''        private void RenderGeminiAssistantMessage(IContainer container, ChatMessage msg)''',
'''        private void RenderGeminiAssistantMessage(IContainer container, ChatMessage msg, PdfRenderContext renderContext)''')

# 4. Pass the context to the markdown renderer (both providers)
rep('MarkdownPdfHelper.RenderMarkdown(contentCol, msg.Content);',
    'MarkdownPdfHelper.RenderMarkdown(contentCol, msg.Content, null, renderContext);', count=2)

rep('MarkdownPdfHelper.RenderMarkdown(contentCol, msg.Content, MarkdownTheme.Gemini);',
    'MarkdownPdfHelper.RenderMarkdown(contentCol, msg.Content, MarkdownTheme.Gemini, renderContext);', count=2)

# 5. Gemini: prefetch images as well
gemini_open = '''        private async Task<byte[]> GenerateGeminiPdfAsync(List<ChatMessage> messages, string pdfName)
        {
'''
assert s.count(gemini_open.replace('\n', NL)) == 1
s = s.replace(gemini_open.replace('\n', NL),
              (gemini_open + '            var renderContext = await BuildRenderContextAsync(messages);\n').replace('\n', NL), 1)

# 6. Add the prefetch helper next to the constructor
anchor = '''        public async Task<byte[]> GeneratePdfAsync(List<ChatMessage> messages, string pdfName, string provider = "ChatGPT")'''
helper = '''        /// <summary>
        /// Resolves the images referenced by the conversation before the document is created, so
        /// layout never blocks on the network and missing resources degrade predictably.
        /// Remote fetches are restricted to https on allow-listed hosts.
        /// </summary>
        private async Task<PdfRenderContext> BuildRenderContextAsync(List<ChatMessage> messages)
        {
            var urls = PdfImageFetcher.ExtractImageUrls(messages);
            if (urls.Count == 0)
            {
                return PdfRenderContext.Empty;
            }

            var configuredHosts = _configuration.GetSection("PdfSettings:AllowedImageHosts").Get<string[]>();
            var options = new PdfImageFetchOptions
            {
                AllowedHostSuffixes = configuredHosts is { Length: > 0 }
                    ? configuredHosts
                    : PdfImageFetchOptions.DefaultAllowedHostSuffixes
            };

            void LogWarning(string message) => _logger.LogWarning("{ImageIssue}", message);

            var factoryClient = _httpClientFactory?.CreateClient("PdfImages");
            var httpClient = factoryClient ?? FallbackHttpClient.Value;

            Dictionary<string, byte[]> images;
            try
            {
                images = await PdfImageFetcher.FetchAsync(httpClient, urls, options, LogWarning);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Conversation image prefetch failed; continuing without the affected images");
                images = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            }
            finally
            {
                factoryClient?.Dispose();
            }

            _logger.LogInformation(
                "Resolved {ResolvedCount} of {TotalCount} conversation images for PDF export",
                images.Count,
                urls.Count);

            return new PdfRenderContext(images, LogWarning, null);
        }

'''
rep(anchor, helper + anchor)

io.open(path, 'w', encoding='utf-8', newline='').write(s)
print('service patched')
