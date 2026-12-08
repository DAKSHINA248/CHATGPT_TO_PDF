using System;
using System.Collections.Generic;
using System.Linq;

namespace ChatGptToPdf.API.Services.Extraction
{
    /// <summary>
    /// The chat products this application can export. A provider owns the URL rules and the
    /// page structure; everything after extraction (cleaning, validation, rendering, PDF) is
    /// shared.
    /// </summary>
    public enum ConversationProvider
    {
        ChatGpt,
        Gemini,
        Grok
    }

    /// <summary>
    /// Single source of truth for provider detection. Both the API validation and the
    /// extractor selection read these rules, so a link can never pass validation for one
    /// provider and be handled by another.
    /// </summary>
    public static class ConversationProviders
    {
        private static readonly Dictionary<ConversationProvider, string[]> ShareHosts = new()
        {
            [ConversationProvider.ChatGpt] = new[] { "chatgpt.com", "chat.openai.com", "openai.com" },
            [ConversationProvider.Gemini] = new[] { "gemini.google.com", "share.gemini.google" },
            [ConversationProvider.Grok] = new[] { "grok.com" }
        };

        public static string DisplayName(ConversationProvider provider) => provider switch
        {
            ConversationProvider.Gemini => "Gemini",
            ConversationProvider.Grok => "Grok",
            _ => "ChatGPT"
        };

        public static string DisplayNameWithVendor(ConversationProvider provider) => provider switch
        {
            ConversationProvider.Gemini => "Google Gemini",
            ConversationProvider.Grok => "Grok",
            _ => "ChatGPT"
        };

        public static IReadOnlyList<ConversationProvider> All { get; } = new[]
        {
            ConversationProvider.ChatGpt,
            ConversationProvider.Gemini,
            ConversationProvider.Grok
        };

        /// <summary>
        /// Detects the provider of a shared conversation link. Only public share-style URLs are
        /// accepted: a bare provider home page has no conversation to export.
        /// </summary>
        public static bool TryDetect(string? link, out ConversationProvider provider, out string error)
        {
            provider = default;
            error = string.Empty;

            if (string.IsNullOrWhiteSpace(link))
            {
                error = "Paste a shared ChatGPT, Gemini or Grok conversation link.";
                return false;
            }

            if (!Uri.TryCreate(link.Trim(), UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                error = "That is not a valid http(s) link. Paste the full shared conversation URL.";
                return false;
            }

            foreach (var candidate in All)
            {
                if (!IsTrustedHost(candidate, uri.Host))
                {
                    continue;
                }

                if (!HasConversationPath(candidate, uri))
                {
                    error = $"That {DisplayName(candidate)} link does not point to a shared conversation. " +
                            "Use a share link from the conversation's Share menu.";
                    return false;
                }

                provider = candidate;
                return true;
            }

            error = "Unsupported link. Paste a shared ChatGPT, Gemini or Grok conversation URL " +
                    "(chatgpt.com/share/..., gemini.google.com/share/..., grok.com/share/...).";
            return false;
        }

        /// <summary>
        /// A redirect may legitimately move between the provider's own hosts (for example
        /// share.gemini.google to gemini.google.com) but must never leave them.
        /// </summary>
        public static bool IsTrustedHost(ConversationProvider provider, string? host)
        {
            if (string.IsNullOrWhiteSpace(host) || !ShareHosts.TryGetValue(provider, out var domains))
            {
                return false;
            }

            return domains.Any(domain =>
                host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase));
        }

        private static bool HasConversationPath(ConversationProvider provider, Uri uri)
        {
            var path = uri.AbsolutePath;
            if (path.Trim('/').Length == 0)
            {
                return false;
            }

            return provider switch
            {
                // Gemini share links carry the id as the whole path segment
                // (gemini.google.com/share/<id> and share.gemini.google/<short>).
                ConversationProvider.Gemini => true,
                // Grok share ids are opaque strings and the legacy share URL keeps them under
                // /share/; /c/ covers the in-app conversation route.
                ConversationProvider.Grok => Contains(path, "/share/") || Contains(path, "/c/"),
                _ => Contains(path, "/share/") || Contains(path, "/c/") || Contains(path, "/chat/")
            };
        }

        private static bool Contains(string value, string token) =>
            value.Contains(token, StringComparison.OrdinalIgnoreCase);
    }
}
