using ChatGptToPdf.API.Services.Extraction;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Playwright;
using Xunit;

namespace ChatGptToPdf.Tests
{
    /// <summary>
    /// One Chromium instance for the whole test class; each test gets its own isolated page.
    /// </summary>
    public sealed class BrowserFixture : IAsyncLifetime
    {
        public IPlaywright Playwright { get; private set; } = null!;

        public IBrowser Browser { get; private set; } = null!;

        public async Task InitializeAsync()
        {
            Playwright = await Microsoft.Playwright.Playwright.CreateAsync();
            Browser = await Playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = true,
                Args = new[] { "--disable-dev-shm-usage" }
            });
        }

        public async Task DisposeAsync()
        {
            await Browser.CloseAsync();
            Playwright.Dispose();
        }
    }

    /// <summary>
    /// Integration tests for the virtualised transcript collector. Real Chromium renders a page
    /// that keeps only a window of rows mounted, and the collector must still return every
    /// message of the conversation, in order, with explicit failures when the page never ends.
    /// </summary>
    public sealed class VirtualizedTranscriptTests : IClassFixture<BrowserFixture>
    {
        private static readonly string ChatGptSelector = string.Join(",", new[]
        {
            "li[data-message-role]",
            "[data-message-author-role]",
            "article[data-testid^=\"conversation-turn\"]",
            "ol[data-conversation-transcript] > li"
        });

        private const string GeminiSelector = "share-turn-viewer,user-query-content";

        private const string GrokSelector =
            "[data-testid=\"user-message\"],[data-testid=\"assistant-message\"]";

        private readonly BrowserFixture _browser;
        private readonly TranscriptCollector _collector = new(
            NullLogger.Instance,
            maxScrollRounds: 900,
            scrollBudgetMs: 180_000,
            settleDelayMs: 90,
            quickDelayMs: 25,
            growthDwellMs: 400,
            growthPollMs: 80,
            growthWaitMs: 6_000);

        public VirtualizedTranscriptTests(BrowserFixture browser)
        {
            _browser = browser;
        }

        [Theory]
        [InlineData(25)]
        [InlineData(150)]
        [InlineData(300)]
        [InlineData(500)]
        public async Task Virtualized_chatgpt_transcript_is_read_completely(int total)
        {
            var collection = await CollectAsync(
                VirtualizedTranscriptPage.Build("chatgpt", total),
                ChatGptSelector,
                ProviderTranscriptScripts.ChatGptBody,
                0.65);

            Assert.True(collection.Diagnostics.Complete, collection.Diagnostics.Describe());
            Assert.Equal(total, collection.Turns.Count);

            for (var index = 0; index < total; index++)
            {
                var expectedRole = index % 2 == 0 ? "user" : "assistant";
                Assert.Equal(expectedRole, collection.Turns[index].Role);
                Assert.Contains($"Message {index + 1} {expectedRole}", collection.Turns[index].Content);
            }

            // The provider's own turn number is the message identity, not the viewport index.
            Assert.Equal(total, collection.Turns.Select(turn => turn.Key).Distinct().Count());
        }

        [Fact]
        public async Task Repeated_messages_without_provider_ids_are_not_deduplicated()
        {
            var repeated = new[] { 9, 19, 29 };
            var collection = await CollectAsync(
                VirtualizedTranscriptPage.Build("chatgpt", 40, ids: false, repeatedAt: repeated),
                ChatGptSelector,
                ProviderTranscriptScripts.ChatGptBody,
                0.65);

            Assert.True(collection.Diagnostics.Complete, collection.Diagnostics.Describe());
            Assert.Equal(40, collection.Turns.Count);

            foreach (var index in repeated)
            {
                Assert.Equal("Repeated message text", collection.Turns[index].Content.Trim());
            }

            Assert.Equal(40, collection.Turns.Select(turn => turn.Key).Distinct().Count());
        }

        [Fact]
        public async Task Streaming_message_keeps_its_longest_capture()
        {
            var collection = await CollectAsync(
                VirtualizedTranscriptPage.Build("chatgpt", 14, stream: true),
                ChatGptSelector,
                ProviderTranscriptScripts.ChatGptBody,
                0.65);

            Assert.True(collection.Diagnostics.Complete, collection.Diagnostics.Describe());
            Assert.Equal(14, collection.Turns.Count);

            var last = collection.Turns[^1];
            Assert.Equal("assistant", last.Role);
            Assert.Contains("streamed", last.Content);
            Assert.True(last.Content.Length > "Message 14 assistant streamed".Length, last.Content);
        }

        [Fact]
        public async Task Delayed_mounting_is_waited_for()
        {
            var collection = await CollectAsync(
                VirtualizedTranscriptPage.Build("chatgpt", 30, delayMs: 200),
                ChatGptSelector,
                ProviderTranscriptScripts.ChatGptBody,
                0.65);

            Assert.True(collection.Diagnostics.Complete, collection.Diagnostics.Describe());
            Assert.Equal(30, collection.Turns.Count);
        }

        [Fact]
        public async Task The_real_scroll_container_is_selected_over_a_decoy()
        {
            var collection = await CollectAsync(
                VirtualizedTranscriptPage.Build("chatgpt", 30, decoy: true),
                ChatGptSelector,
                ProviderTranscriptScripts.ChatGptBody,
                0.65);

            Assert.True(collection.Diagnostics.Complete, collection.Diagnostics.Describe());
            Assert.Equal(30, collection.Turns.Count);
            Assert.Equal("ancestor", collection.Diagnostics.ScrollHost);
        }

        [Fact]
        public async Task A_transcript_that_never_ends_reports_an_incomplete_extraction()
        {
            var collector = new TranscriptCollector(
                NullLogger.Instance,
                maxScrollRounds: 60,
                scrollBudgetMs: 3_000,
                settleDelayMs: 20,
                quickDelayMs: 10,
                growthDwellMs: 200,
                growthPollMs: 50,
                growthWaitMs: 2_500);

            var collection = await CollectAsync(
                VirtualizedTranscriptPage.Build("chatgpt", 30, endless: true),
                ChatGptSelector,
                ProviderTranscriptScripts.ChatGptBody,
                0.65,
                collector);

            Assert.False(collection.Diagnostics.Complete);
            Assert.False(string.IsNullOrWhiteSpace(collection.Diagnostics.IncompleteReason));
            Assert.True(collection.Turns.Count > 0);
        }

        [Fact]
        public async Task Turns_without_readable_content_make_the_extraction_incomplete()
        {
            // A page can hold every turn as a correctly sized shell and fill only a few of them.
            // The message total then still looks plausible, so completeness must come from the
            // per-turn result, not from counting messages.
            var builder = new System.Text.StringBuilder();
            builder.Append("<html><body><ol data-conversation-transcript>");
            for (var index = 0; index < 12; index++)
            {
                var role = index % 2 == 0 ? "user" : "assistant";
                var text = index >= 4 ? string.Empty : $"<div>Message {index + 1} {role}</div>";
                builder.Append($"<li id=\"turn-{index}\" data-message-role=\"{role}\" style=\"display:block;height:400px\">{text}</li>");
            }

            builder.Append("</ol></body></html>");

            var collector = new TranscriptCollector(
                NullLogger.Instance,
                maxScrollRounds: 40,
                scrollBudgetMs: 20_000,
                settleDelayMs: 50,
                quickDelayMs: 20,
                growthDwellMs: 150,
                growthPollMs: 50,
                growthWaitMs: 3_000);

            var collection = await CollectAsync(
                builder.ToString(),
                ChatGptSelector,
                ProviderTranscriptScripts.ChatGptBody,
                0.65,
                collector);

            Assert.False(collection.Diagnostics.Complete);
            Assert.False(string.IsNullOrWhiteSpace(collection.Diagnostics.IncompleteReason));
        }

        [Fact]
        public async Task Gemini_query_lines_marked_aria_hidden_are_still_read()
        {
            // Gemini hides the visible query paragraph from assistive technology on some turns.
            // The text is still part of the conversation and must not be dropped.
            var html = """
            <html><body>
              <share-turn-viewer id="turn-1">
                <user-query-content>
                  <div class="query-text">
                    <h5 class="cdk-visually-hidden">You said hello there</h5>
                    <p class="query-text-line" aria-hidden="true"><span>hello there</span></p>
                  </div>
                </user-query-content>
                <message-content><p>the answer</p></message-content>
              </share-turn-viewer>
            </body></html>
            """;

            var collection = await CollectAsync(
                html,
                "share-turn-viewer",
                ProviderTranscriptScripts.GeminiBody,
                0.65);

            Assert.Equal(2, collection.Turns.Count);
            Assert.Equal("user", collection.Turns[0].Role);
            Assert.Equal("hello there", collection.Turns[0].Content.Trim());
            Assert.Equal("assistant", collection.Turns[1].Role);
        }

        [Fact]
        public async Task Gemini_turns_are_read_completely()
        {
            var collection = await CollectAsync(
                VirtualizedTranscriptPage.Build("gemini", 30),
                GeminiSelector,
                ProviderTranscriptScripts.GeminiBody,
                0.65);

            Assert.True(collection.Diagnostics.Complete, collection.Diagnostics.Describe());
            Assert.Equal(60, collection.Turns.Count);
            Assert.Equal("user", collection.Turns[0].Role);
            Assert.Equal("assistant", collection.Turns[1].Role);
            Assert.Contains("Message 30 assistant", collection.Turns[^1].Content);
        }

        [Fact]
        public async Task Grok_rows_are_read_completely()
        {
            var collection = await CollectAsync(
                VirtualizedTranscriptPage.Build("grok", 40),
                GrokSelector,
                ProviderTranscriptScripts.GrokBody,
                0.5);

            Assert.True(collection.Diagnostics.Complete, collection.Diagnostics.Describe());
            Assert.Equal(40, collection.Turns.Count);
            Assert.Equal("user", collection.Turns[0].Role);
            Assert.Contains("Message 40 assistant", collection.Turns[^1].Content);
        }

        [Fact]
        public void Merger_keeps_identical_messages_and_merges_overlapping_viewports()
        {
            var merger = new TranscriptMerger();

            merger.MergePass(new[]
            {
                new TranscriptTurn(string.Empty, "user", "same text", null),
                new TranscriptTurn(string.Empty, "assistant", "answer", null),
                new TranscriptTurn(string.Empty, "user", "same text", null)
            });

            Assert.Equal(3, merger.Count);

            // A second viewport overlaps the last two messages and adds one more.
            merger.MergePass(new[]
            {
                new TranscriptTurn(string.Empty, "assistant", "answer", null),
                new TranscriptTurn(string.Empty, "user", "same text", null),
                new TranscriptTurn(string.Empty, "assistant", "another answer", null)
            });

            Assert.Equal(4, merger.Count);
            Assert.Equal("another answer", merger.Turns[^1].Content);
            Assert.Equal("assistant", merger.Turns[^1].Role);
        }

        private async Task<TranscriptCollection> CollectAsync(
            string html,
            string selector,
            string collectBody,
            double factor,
            TranscriptCollector? collector = null,
            string loadingSelector = "")
        {
            await using var context = await _browser.Browser.NewContextAsync(new BrowserNewContextOptions
            {
                ViewportSize = new ViewportSize { Width = 1200, Height = 900 }
            });

            var page = await context.NewPageAsync();
            await page.SetContentAsync(html);

            var driver = new PlaywrightTranscriptDriver(page, collectBody, NullLogger.Instance, "Test");
            return await (collector ?? _collector).CollectAsync(
                driver,
                selector,
                factor,
                "Test",
                loadingSelector,
                CancellationToken.None);
        }
    }
}
