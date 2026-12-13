using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ChatGptToPdf.API.Services.Extraction
{
    /// <summary>
    /// One message read from the rendered transcript. <see cref="Key"/> is the provider's own
    /// stable identity when it exposes one; it is empty when the page carries no identity and
    /// the collector has to fall back to content alignment.
    /// </summary>
    public sealed record TranscriptTurn(string Key, string Role, string Content, DateTime? Timestamp);

    /// <summary>Geometry of the element that actually scrolls the transcript.</summary>
    public sealed record ScrollHostState(string Kind, double Height, double Viewport, bool Scrollable);

    /// <summary>Scroll geometry after a move.</summary>
    public sealed record ScrollState(
        double Position,
        double Max,
        double Viewport,
        double Height,
        bool Moved,
        bool AtBottom,
        bool AtTop);

    /// <summary>
    /// What the collector observed. The completion flags are the evidence that lets the export
    /// decide whether the whole conversation was read, instead of trusting a timeout.
    /// </summary>
    public sealed record ExtractionDiagnostics(
        string Provider,
        string ScrollHost,
        double ScrollHostHeight,
        double ScrollHostViewport,
        int Rounds,
        int ObservedTurns,
        int UniqueMessages,
        int DuplicatesMerged,
        int MessagesUpdated,
        bool ReachedBeginning,
        bool ReachedEnd,
        bool Stabilized,
        bool Verified,
        bool BudgetExhausted,
        bool Complete,
        string? IncompleteReason,
        long DurationMs)
    {
        /// <summary>Human readable summary for the extraction log.</summary>
        public string Describe()
        {
            var summary = new System.Text.StringBuilder();
            summary.AppendLine($"Provider: {Provider}");
            summary.AppendLine($"Scroll host: {ScrollHost} ({ScrollHostHeight:0} px content, {ScrollHostViewport:0} px viewport)");
            summary.AppendLine($"Scroll rounds: {Rounds}");
            summary.AppendLine($"Messages discovered: {ObservedTurns}");
            summary.AppendLine($"Unique messages: {UniqueMessages}");
            summary.AppendLine($"Duplicates merged: {DuplicatesMerged}");
            summary.AppendLine($"Messages updated: {MessagesUpdated}");
            summary.AppendLine($"Reached beginning: {(ReachedBeginning ? "Yes" : "No")}");
            summary.AppendLine($"Reached end: {(ReachedEnd ? "Yes" : "No")}");
            summary.AppendLine($"Loading settled: {(Stabilized ? "Yes" : "No")}");
            summary.AppendLine($"Verification pass stable: {(Verified ? "Yes" : "No")}");
            summary.AppendLine($"Budget exhausted: {(BudgetExhausted ? "Yes" : "No")}");
            summary.AppendLine($"Extraction duration: {DurationMs} ms");
            summary.Append($"Extraction complete: {(Complete ? "Yes" : "No")}");
            if (!string.IsNullOrWhiteSpace(IncompleteReason))
            {
                summary.Append($"{Environment.NewLine}Incomplete reason: {IncompleteReason}");
            }

            return summary.ToString();
        }
    }

    /// <summary>Result of one collection run.</summary>
    public sealed record TranscriptCollection(
        IReadOnlyList<TranscriptTurn> Turns,
        int Rounds,
        int RenderedTurns,
        ExtractionDiagnostics Diagnostics);

    /// <summary>
    /// The page operations the collector needs. Keeping them behind an interface lets the
    /// collector run against a real Chromium page in production and in tests, without the tests
    /// having to fake the scrolling logic itself.
    /// </summary>
    public interface ITranscriptDriver
    {
        Task<ScrollHostState> PrepareAsync(string containerSelector, CancellationToken cancellationToken);

        Task<IReadOnlyList<TranscriptTurn>> CollectAsync(CancellationToken cancellationToken);

        Task<ScrollState> StepAsync(double factor, int direction, CancellationToken cancellationToken);

        /// <summary>Reads the transcript geometry without moving it.</summary>
        Task<ScrollState> MeasureAsync(CancellationToken cancellationToken);

        /// <summary>Number of turn elements the page currently holds.</summary>
        Task<int> CountTurnsAsync(string containerSelector, CancellationToken cancellationToken);

        /// <summary>Scrolls one turn element into view so a lazy page fills its content.</summary>
        Task<bool> FocusTurnAsync(string containerSelector, int index, CancellationToken cancellationToken);

        /// <summary>
        /// Readable text length of one turn, or -1 when the turn is not in the DOM. The
        /// collector uses this as per-turn evidence instead of trusting a message total.
        /// </summary>
        Task<int> TurnContentLengthAsync(string containerSelector, int index, CancellationToken cancellationToken);

        Task<ScrollState> RewindAsync(CancellationToken cancellationToken);

        Task<bool> IsLoadingAsync(string loadingSelector, CancellationToken cancellationToken);

        Task DelayAsync(int milliseconds, CancellationToken cancellationToken);
    }
}
