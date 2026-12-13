using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ChatGptToPdf.API.Services.Helpers;

namespace ChatGptToPdf.API.Services.Extraction
{
    /// <summary>
    /// Result of one provider extraction pass. <see cref="Messages"/> already holds the
    /// provider's Markdown, but the caller still runs the shared cleaner/validator before
    /// accepting it.
    ///
    /// <see cref="Complete"/> is the extraction's own statement that the whole transcript was
    /// read: the beginning and the end were reached, the page stopped loading and a second
    /// traversal found nothing new. A result that is not complete must not be exported.
    /// </summary>
    public sealed record ProviderExtractionResult(
        ConversationProvider Provider,
        string? Title,
        List<ChatMessage> Messages,
        string SourceUrl,
        string FinalUrl,
        int TurnCount,
        int ScrollRounds,
        string ContainerSelector,
        bool Complete = true,
        string? IncompleteReason = null,
        ExtractionDiagnostics? Diagnostics = null);

    /// <summary>
    /// One chat provider's share-page reader. Implementations own their navigation, waiting
    /// and DOM extraction; they all return the common <see cref="ChatMessage"/> model so the
    /// PDF pipeline stays provider agnostic.
    /// </summary>
    public interface IConversationExtractor
    {
        ConversationProvider Provider { get; }

        /// <summary>
        /// Fast, offline check that a link belongs to this provider (host and share path).
        /// </summary>
        bool CanHandle(System.Uri url);

        /// <summary>
        /// Renders the shared conversation in Chromium and returns its messages, or null when
        /// the page did not expose a readable conversation.
        /// </summary>
        Task<ProviderExtractionResult?> TryExtractAsync(string url, CancellationToken cancellationToken);
    }
}
