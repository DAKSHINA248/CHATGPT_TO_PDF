using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Playwright;

namespace ChatGptToPdf.API.Services.Extraction
{
    /// <summary>
    /// Runs the transcript collector against a real Chromium page. Every page operation is one
    /// bounded evaluate call, so a long conversation never depends on a single long-running
    /// script inside the browser.
    /// </summary>
    internal sealed class PlaywrightTranscriptDriver : ITranscriptDriver
    {
        private readonly IPage _page;
        private readonly ILogger _logger;
        private readonly string _provider;
        private readonly string _collectScript;

        public PlaywrightTranscriptDriver(IPage page, string collectBody, ILogger logger, string provider)
        {
            _page = page;
            _logger = logger;
            _provider = provider;
            _collectScript = TranscriptScripts.Collector(collectBody);
        }

        public async Task<ScrollHostState> PrepareAsync(string containerSelector, CancellationToken cancellationToken)
        {
            try
            {
                var json = await _page.EvaluateAsync<string>(TranscriptScripts.Prepare, containerSelector);
                using var document = JsonDocument.Parse(json ?? "{}");
                var root = document.RootElement;
                return new ScrollHostState(
                    ReadString(root, "host") ?? "none",
                    ReadDouble(root, "height"),
                    ReadDouble(root, "viewport"),
                    ReadBool(root, "scrollable"));
            }
            catch (PlaywrightException ex)
            {
                _logger.LogDebug(ex, "[{Provider}] The transcript scroll host could not be resolved", _provider);
                return new ScrollHostState("none", 0, 0, false);
            }
        }

        public async Task<IReadOnlyList<TranscriptTurn>> CollectAsync(CancellationToken cancellationToken)
        {
            var turns = new List<TranscriptTurn>();

            string? json;
            try
            {
                json = await _page.EvaluateAsync<string>(_collectScript);
            }
            catch (PlaywrightException ex)
            {
                _logger.LogDebug(ex, "[{Provider}] A transcript read failed while scrolling", _provider);
                return turns;
            }

            if (string.IsNullOrWhiteSpace(json))
            {
                return turns;
            }

            try
            {
                using var document = JsonDocument.Parse(json);
                foreach (var element in document.RootElement.EnumerateArray())
                {
                    var key = element.TryGetProperty("key", out var keyElement) ? keyElement.GetString() : null;
                    var role = element.TryGetProperty("role", out var roleElement) ? roleElement.GetString() : null;
                    var content = element.TryGetProperty("content", out var contentElement) ? contentElement.GetString() : null;

                    if (string.IsNullOrWhiteSpace(role) || string.IsNullOrWhiteSpace(content))
                    {
                        continue;
                    }

                    DateTime? timestamp = null;
                    if (element.TryGetProperty("timestamp", out var timeElement) &&
                        timeElement.ValueKind == JsonValueKind.String &&
                        DateTime.TryParse(
                            timeElement.GetString(),
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                            out var parsed))
                    {
                        timestamp = parsed;
                    }

                    turns.Add(new TranscriptTurn(
                        key ?? string.Empty,
                        role!.Trim().ToLowerInvariant(),
                        content!,
                        timestamp));
                }
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex, "[{Provider}] The transcript read returned unreadable data", _provider);
            }

            return turns;
        }

        public async Task<ScrollState> StepAsync(double factor, int direction, CancellationToken cancellationToken)
        {
            try
            {
                var json = await _page.EvaluateAsync<string>(
                    TranscriptScripts.Step,
                    new { factor, direction });
                return ParseState(json);
            }
            catch (PlaywrightException ex)
            {
                _logger.LogDebug(ex, "[{Provider}] A scroll step failed", _provider);
                return new ScrollState(0, 0, 0, 0, false, false, true);
            }
        }

        public async Task<ScrollState> MeasureAsync(CancellationToken cancellationToken)
        {
            try
            {
                var json = await _page.EvaluateAsync<string>(TranscriptScripts.Measure);
                return ParseState(json);
            }
            catch (PlaywrightException ex)
            {
                _logger.LogDebug(ex, "[{Provider}] The transcript geometry could not be read", _provider);
                return new ScrollState(0, 0, 0, 0, false, false, true);
            }
        }

        public async Task<int> CountTurnsAsync(string containerSelector, CancellationToken cancellationToken)
        {
            try
            {
                return await _page.EvaluateAsync<int>(TranscriptScripts.CountTurns, containerSelector);
            }
            catch (PlaywrightException ex)
            {
                _logger.LogDebug(ex, "[{Provider}] The transcript turn count could not be read", _provider);
                return 0;
            }
        }

        public async Task<bool> FocusTurnAsync(string containerSelector, int index, CancellationToken cancellationToken)
        {
            try
            {
                return await _page.EvaluateAsync<bool>(
                    TranscriptScripts.FocusTurn,
                    new { selector = containerSelector, index });
            }
            catch (PlaywrightException ex)
            {
                _logger.LogDebug(ex, "[{Provider}] A turn could not be scrolled into view", _provider);
                return false;
            }
        }

        public async Task<int> TurnContentLengthAsync(string containerSelector, int index, CancellationToken cancellationToken)
        {
            try
            {
                return await _page.EvaluateAsync<int>(
                    TranscriptScripts.TurnContent,
                    new { selector = containerSelector, index });
            }
            catch (PlaywrightException ex)
            {
                _logger.LogDebug(ex, "[{Provider}] The content of one turn could not be read", _provider);
                return -1;
            }
        }

        public async Task<ScrollState> RewindAsync(CancellationToken cancellationToken)
        {
            try
            {
                var json = await _page.EvaluateAsync<string>(TranscriptScripts.Rewind);
                return ParseState(json);
            }
            catch (PlaywrightException ex)
            {
                _logger.LogDebug(ex, "[{Provider}] The transcript could not be rewound", _provider);
                return new ScrollState(0, 0, 0, 0, false, false, true);
            }
        }

        public async Task<bool> IsLoadingAsync(string loadingSelector, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(loadingSelector))
            {
                return false;
            }

            try
            {
                var count = await _page.EvaluateAsync<int>(TranscriptScripts.Loading, loadingSelector);
                return count > 0;
            }
            catch (PlaywrightException ex)
            {
                _logger.LogDebug(ex, "[{Provider}] The loading state could not be read", _provider);
                return false;
            }
        }

        public Task DelayAsync(int milliseconds, CancellationToken cancellationToken)
        {
            return milliseconds <= 0
                ? Task.CompletedTask
                : _page.WaitForTimeoutAsync(milliseconds);
        }

        private static ScrollState ParseState(string? json)
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            var root = document.RootElement;
            return new ScrollState(
                ReadDouble(root, "position"),
                ReadDouble(root, "max"),
                ReadDouble(root, "viewport"),
                ReadDouble(root, "height"),
                ReadBool(root, "moved"),
                ReadBool(root, "atBottom"),
                ReadBool(root, "atTop"));
        }

        private static string? ReadString(JsonElement root, string name) =>
            root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        private static double ReadDouble(JsonElement root, string name) =>
            root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
                ? value.GetDouble()
                : 0;

        private static bool ReadBool(JsonElement root, string name) =>
            root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    }
}
