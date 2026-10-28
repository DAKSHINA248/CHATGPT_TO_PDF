using System.Net;
using System.Text.RegularExpressions;

namespace ChatGptToPdf.API.Services.Helpers
{
    public sealed class PdfImageFetchOptions
    {
        /// <summary>
        /// Host suffixes that may be fetched. Anything else is skipped, so conversation
        /// content can never make the server fetch arbitrary URLs.
        /// </summary>
        public IReadOnlyList<string> AllowedHostSuffixes { get; init; } = DefaultAllowedHostSuffixes;

        public int MaxBytesPerImage { get; init; } = 20 * 1024 * 1024;

        public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(20);

        public int MaxParallelDownloads { get; init; } = 4;

        public static readonly string[] DefaultAllowedHostSuffixes =
        {
            "openai.com",
            "oaistatic.com",
            "oaiusercontent.com"
        };
    }

    /// <summary>
    /// Collects and downloads the images referenced by a conversation before the PDF is
    /// rendered. Image resolution uses the URLs injected by <see cref="ChatParserHelper"/>
    /// from the conversation's own component state, never a component's descriptive query.
    /// </summary>
    public static class PdfImageFetcher
    {
        private static readonly Regex AsyncImageSrcRegex = new(
            @"<AsyncImage\b[^>]*?\bsrc\s*=\s*""([^""]+)""",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex MarkdownImageRegex = new(
            @"!\[[^\]]*\]\(\s*(https?://[^\s)]+)\s*\)",
            RegexOptions.Compiled);

        /// <summary>
        /// Returns the distinct, ordered list of image URLs referenced by the messages.
        /// </summary>
        public static List<string> ExtractImageUrls(IEnumerable<ChatMessage> messages)
        {
            var urls = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var message in messages)
            {
                if (string.IsNullOrWhiteSpace(message.Content)) continue;

                foreach (Match match in AsyncImageSrcRegex.Matches(message.Content))
                {
                    Add(match.Groups[1].Value);
                }

                foreach (Match match in MarkdownImageRegex.Matches(message.Content))
                {
                    Add(match.Groups[1].Value);
                }
            }

            return urls;

            void Add(string value)
            {
                var url = WebUtility.HtmlDecode(value).Trim();
                if (url.Length == 0) return;
                if (seen.Add(url)) urls.Add(url);
            }
        }

        /// <summary>
        /// Downloads the given image URLs, skipping anything that is not an allowed,
        /// safe, decodable image.
        /// </summary>
        public static async Task<Dictionary<string, byte[]>> FetchAsync(
            HttpClient httpClient,
            IEnumerable<string> urls,
            PdfImageFetchOptions? options = null,
            Action<string>? logWarning = null,
            CancellationToken cancellationToken = default)
        {
            options ??= new PdfImageFetchOptions();
            var results = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var targets = urls.Distinct(StringComparer.Ordinal).ToList();
            if (targets.Count == 0) return results;

            using var throttle = new SemaphoreSlim(Math.Max(1, options.MaxParallelDownloads));

            var downloads = targets.Select(async url =>
            {
                await throttle.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var bytes = await TryDownloadAsync(httpClient, url, options, logWarning, cancellationToken)
                        .ConfigureAwait(false);

                    if (bytes != null)
                    {
                        lock (results)
                        {
                            results[url] = bytes;
                        }
                    }
                }
                finally
                {
                    throttle.Release();
                }
            });

            await Task.WhenAll(downloads).ConfigureAwait(false);
            return results;
        }

        private static async Task<byte[]?> TryDownloadAsync(
            HttpClient httpClient,
            string url,
            PdfImageFetchOptions options,
            Action<string>? logWarning,
            CancellationToken cancellationToken)
        {
            if (!IsSafeRemoteUrl(url, out var uri, out var reason))
            {
                logWarning?.Invoke($"Skipped image ({reason}): {DescribeForLog(url)}");
                return null;
            }

            if (!IsHostAllowed(uri!, options.AllowedHostSuffixes))
            {
                logWarning?.Invoke($"Skipped image (host not in allowlist): {DescribeForLog(url)}");
                return null;
            }

            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(options.Timeout);

            try
            {
                using var response = await httpClient
                    .GetAsync(uri!, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token)
                    .ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    logWarning?.Invoke($"Skipped image (HTTP {(int)response.StatusCode}): {DescribeForLog(url)}");
                    return null;
                }

                var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
                if (!mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                {
                    logWarning?.Invoke($"Skipped image (content type '{mediaType}'): {DescribeForLog(url)}");
                    return null;
                }

                if (response.Content.Headers.ContentLength > options.MaxBytesPerImage)
                {
                    logWarning?.Invoke($"Skipped image (too large): {DescribeForLog(url)}");
                    return null;
                }

                await using var stream = await response.Content.ReadAsStreamAsync(timeoutSource.Token).ConfigureAwait(false);
                var bytes = await ReadWithLimitAsync(stream, options.MaxBytesPerImage, timeoutSource.Token).ConfigureAwait(false);

                if (bytes == null)
                {
                    logWarning?.Invoke($"Skipped image (exceeded {options.MaxBytesPerImage} bytes): {DescribeForLog(url)}");
                    return null;
                }

                if (!LooksLikeImage(bytes))
                {
                    logWarning?.Invoke($"Skipped image (not a decodable image payload): {DescribeForLog(url)}");
                    return null;
                }

                return bytes;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                logWarning?.Invoke($"Image download timed out after {options.Timeout.TotalSeconds:0}s: {DescribeForLog(url)}");
                return null;
            }
            catch (HttpRequestException ex)
            {
                logWarning?.Invoke($"Image download failed ({ex.GetType().Name}): {DescribeForLog(url)}");
                return null;
            }
        }

        private static async Task<byte[]?> ReadWithLimitAsync(Stream stream, int maxBytes, CancellationToken cancellationToken)
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[64 * 1024];

            while (true)
            {
                var read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
                if (read == 0) break;

                if (buffer.Length + read > maxBytes) return null;
                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }

        /// <summary>
        /// Only https URLs without credentials or IP literals are eligible.
        /// </summary>
        public static bool IsSafeRemoteUrl(string url, out Uri? uri, out string reason)
        {
            uri = null;
            reason = string.Empty;

            if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed))
            {
                reason = "invalid url";
                return false;
            }

            if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                reason = "only https is allowed";
                return false;
            }

            if (!string.IsNullOrEmpty(parsed.UserInfo))
            {
                reason = "credentials in url";
                return false;
            }

            var host = parsed.Host;
            if (IPAddress.TryParse(host, out var address))
            {
                reason = "ip literal host";
                return false;
            }

            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
            {
                reason = "non-public host";
                return false;
            }

            _ = address;
            uri = parsed;
            return true;
        }

        public static bool IsHostAllowed(Uri uri, IReadOnlyList<string> allowedHostSuffixes)
        {
            var host = uri.Host;
            foreach (var suffix in allowedHostSuffixes)
            {
                if (string.IsNullOrWhiteSpace(suffix)) continue;

                var normalized = suffix.TrimStart('.').ToLowerInvariant();
                if (host.Equals(normalized, StringComparison.OrdinalIgnoreCase)) return true;
                if (host.EndsWith("." + normalized, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        /// <summary>
        /// Cheap magic-byte check so an HTML error page is never handed to the PDF engine.
        /// </summary>
        public static bool LooksLikeImage(byte[] bytes)
        {
            if (bytes.Length < 12) return false;

            // PNG
            if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return true;

            // JPEG
            if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return true;

            // GIF
            if (bytes[0] == 'G' && bytes[1] == 'I' && bytes[2] == 'F') return true;

            // BMP
            if (bytes[0] == 'B' && bytes[1] == 'M') return true;

            // WEBP (RIFF....WEBP)
            if (bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F' &&
                bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P') return true;

            return false;
        }

        /// <summary>
        /// Logs the image location without leaking query string credentials.
        /// </summary>
        internal static string DescribeForLog(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                return url.Length <= 80 ? url : url[..80] + "...";
            }

            var path = uri.AbsolutePath.Length > 60 ? uri.AbsolutePath[..60] + "..." : uri.AbsolutePath;
            return $"{uri.Scheme}://{uri.Host}{path}";
        }
    }
}
