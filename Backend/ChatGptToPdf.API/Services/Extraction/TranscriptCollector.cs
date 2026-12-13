using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ChatGptToPdf.API.Services.Extraction
{
    /// <summary>
    /// Reads a whole conversation from a page that may only keep a few turns mounted.
    ///
    /// The collector first waits until the page stops mounting new turns (share pages hydrate
    /// and lazy-load, and often pin themselves to the newest message while they do), then
    /// rewinds to the first message, walks the transcript in overlapping steps while merging
    /// every pass, waits again for the end to finish loading, and finally verifies the result
    /// with a second full traversal.
    ///
    /// A budget or round limit never turns a partial read into a success: it produces an
    /// incomplete result with a reason.
    /// </summary>
    public sealed class TranscriptCollector
    {
        public const int DefaultMaxScrollRounds = 800;
        public const long DefaultScrollBudgetMs = 300_000;

        private readonly ILogger _logger;
        private readonly int _maxRounds;
        private readonly long _budgetMs;
        private readonly int _settleDelayMs;
        private readonly int _quickDelayMs;
        private readonly int _growthDwellMs;
        private readonly int _growthPollMs;
        private readonly int _growthWaitMs;
        private readonly int _maxVerificationPasses;
        private readonly int _turnFocusDelayMs;

        public TranscriptCollector(
            ILogger logger,
            int maxScrollRounds = DefaultMaxScrollRounds,
            long scrollBudgetMs = DefaultScrollBudgetMs,
            int settleDelayMs = 160,
            int quickDelayMs = 60,
            int growthDwellMs = 2_500,
            int growthPollMs = 250,
            int growthWaitMs = 25_000,
            int maxVerificationPasses = 2,
            int turnFocusDelayMs = 220)
        {
            _logger = logger;
            _maxRounds = Math.Max(10, maxScrollRounds);
            _budgetMs = Math.Max(1_000, scrollBudgetMs);
            _settleDelayMs = Math.Max(0, settleDelayMs);
            _quickDelayMs = Math.Max(0, quickDelayMs);
            _growthDwellMs = Math.Max(0, growthDwellMs);
            _growthPollMs = Math.Max(20, growthPollMs);
            _growthWaitMs = Math.Max(_growthDwellMs, growthWaitMs);
            _maxVerificationPasses = Math.Max(1, maxVerificationPasses);
            _turnFocusDelayMs = Math.Max(0, turnFocusDelayMs);
        }

        public async Task<TranscriptCollection> CollectAsync(
            ITranscriptDriver driver,
            string containerSelector,
            double stepFactor,
            string provider,
            string loadingSelector,
            CancellationToken cancellationToken,
            string? turnSelector = null)
        {
            // The container selector may be a union used for detection. Counting and focusing
            // must use one primary turn selector, or a provider whose container contains its own
            // turn nodes (Gemini: user-query-content inside share-turn-viewer) is counted twice.
            var turnSelectorText = string.IsNullOrWhiteSpace(turnSelector) ? containerSelector : turnSelector;
            var stopwatch = Stopwatch.StartNew();
            var deadline = Environment.TickCount64 + _budgetMs;
            var merger = new TranscriptMerger();

            var rounds = 0;
            var renderedTurns = 0;
            var reachedBeginning = false;
            var reachedEnd = false;
            var stabilized = false;
            var verified = false;
            var budgetExhausted = false;
            string? reason = null;

            var host = await driver.PrepareAsync(containerSelector, cancellationToken);
            _logger.LogInformation(
                "[{Provider}] Transcript scroll host: {Host} ({Height:0} px content, {Viewport:0} px viewport, scrollable={Scrollable})",
                provider,
                host.Kind,
                host.Height,
                host.Viewport,
                host.Scrollable);

            await driver.DelayAsync(_settleDelayMs, cancellationToken);

            // 1. Let the page finish mounting. Share pages load their turns over several
            //    seconds and keep the view pinned to the newest message until they stop.
            var initial = await SettleAsync(driver, merger, renderedTurns, deadline, cancellationToken);
            renderedTurns = initial.Turns;

            if (merger.Count == 0)
            {
                reason = "no message was rendered in the transcript";
            }

            if (Environment.TickCount64 > deadline)
            {
                budgetExhausted = true;
                reason ??= $"the {_budgetMs / 1000}s extraction budget ran out while the transcript was loading";
            }

            // The page grew while it was loading, so the scroll host is resolved again: the
            // first attempt can see an empty or short page with nothing to scroll yet.
            if (!host.Scrollable || initial.Height > host.Height * 1.5)
            {
                var refreshed = await driver.PrepareAsync(containerSelector, cancellationToken);
                if (refreshed.Scrollable || refreshed.Height > host.Height)
                {
                    host = refreshed;
                }
            }

            var virtualised = host.Scrollable && initial.Height > Math.Max(initial.Viewport, host.Viewport) * 1.5;

            // 2. Rewind to the first message. This is the evidence that the beginning of the
            //    conversation was reached.
            if (reason == null)
            {
                var top = await RewindToBeginningAsync(driver, deadline, cancellationToken);
                rounds++;

                reachedBeginning = top.Position <= 4;
                if (!reachedBeginning)
                {
                    reason = "the transcript could not be scrolled to its first message";
                }

                var firstPass = await driver.CollectAsync(cancellationToken);
                renderedTurns = Math.Max(renderedTurns, firstPass.Count);
                merger.MergePass(firstPass);

                if (firstPass.Count == 0)
                {
                    reachedBeginning = false;
                    reason = "no message was rendered at the beginning of the transcript";
                }
            }

            // 3. Walk down in overlapping steps, merging every pass.
            var stuckRounds = 0;
            while (reason == null && rounds < _maxRounds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                rounds++;

                var turns = await driver.CollectAsync(cancellationToken);
                renderedTurns = Math.Max(renderedTurns, turns.Count);
                var added = merger.MergePass(turns);
                var loading = await driver.IsLoadingAsync(loadingSelector, cancellationToken);

                var step = await driver.StepAsync(stepFactor, 1, cancellationToken);
                if (!step.Moved && !step.AtBottom)
                {
                    // A page can undo a scroll (scroll anchoring, a pinned newest message). One
                    // stuck step is not proof of the end; repeated stuck steps are.
                    stuckRounds++;
                    if (stuckRounds >= 3)
                    {
                        reason = "the transcript stopped scrolling before the last message";
                        break;
                    }
                }
                else
                {
                    stuckRounds = 0;
                }

                if (step.AtBottom)
                {
                    reachedEnd = true;

                    // The end can still be loading its last turns.
                    var bottom = await SettleAsync(driver, merger, renderedTurns, deadline, cancellationToken);
                    renderedTurns = bottom.Turns;

                    if (!bottom.Settled)
                    {
                        budgetExhausted = true;
                        break;
                    }

                    if (await driver.IsLoadingAsync(loadingSelector, cancellationToken))
                    {
                        continue;
                    }

                    stabilized = true;
                    break;
                }

                reachedEnd = false;

                if (Environment.TickCount64 > deadline)
                {
                    budgetExhausted = true;
                    break;
                }

                await driver.DelayAsync(added > 0 ? _quickDelayMs : _settleDelayMs, cancellationToken);
            }

            if (!stabilized && reason == null)
            {
                reason = budgetExhausted
                    ? $"the {_budgetMs / 1000}s extraction budget ran out before the transcript stopped loading"
                    : "the transcript never stopped loading within the scroll round limit";
            }

            // 4. Walk every turn the page holds. A share page can render all turns as
            //    placeholders and only fill the text of the turn on screen, so scrolling never
            //    exposes the rest; visiting each turn does.
            var walkedAll = false;
            if (!budgetExhausted && merger.Count > 0)
            {
                var walkTotal = 0;
                var walkVisited = 0;
                var walkUnreadable = 0;

                for (var walkPass = 0; walkPass < 2; walkPass++)
                {
                    var walk = await WalkTurnsAsync(
                        driver,
                        turnSelectorText,
                        merger,
                        renderedTurns,
                        deadline,
                        cancellationToken);

                    renderedTurns = walk.Turns;
                    walkedAll = walk.Complete;
                    walkTotal = walk.Total;
                    walkVisited = walk.Visited;
                    walkUnreadable = walk.Unreadable;

                    if (Environment.TickCount64 > deadline)
                    {
                        budgetExhausted = true;
                        break;
                    }

                    if (walk.Turns == 0 || walk.Skipped)
                    {
                        break;
                    }

                    if (walk.Added == 0)
                    {
                        // The walk visits turns in order and reads the page after each visit.
                        // A pass that adds nothing cannot get more from the same page, so a
                        // second pass is pointless either way.
                        if (walk.Complete)
                        {
                            verified = true;
                        }

                        break;
                    }
                }

                if (walkedAll)
                {
                    reachedBeginning = true;
                    reachedEnd = true;
                    stabilized = true;
                }
                else if (reason == null && !budgetExhausted && walkTotal > 0 && walkVisited >= walkTotal)
                {
                    reason = walkUnreadable > 0
                        ? $"the page exposed only {merger.Count} of {walkTotal} turns; {walkUnreadable} turns had no readable content"
                        : $"the page exposed only {merger.Count} of {walkTotal} turns; the rest had no readable content";
                }
            }

            // 5. Verification: traverse the whole transcript again. A pass that adds nothing is
            //    the evidence that the collection is complete and not a slice of the page.
            if (!verified && stabilized && reason == null)
            {
                if (!virtualised)
                {
                    // Nothing scrolls, so every message is mounted at once.
                    verified = true;
                }
                else
                {
                    for (var pass = 0; pass < _maxVerificationPasses && !verified; pass++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var before = merger.Count;
                        var verification = await RewindToBeginningAsync(driver, deadline, cancellationToken);
                        rounds++;
                        merger.MergePass(await driver.CollectAsync(cancellationToken));

                        var passEnded = verification.AtBottom;
                        var innerRounds = 0;
                        while (!passEnded && innerRounds < _maxRounds && rounds < _maxRounds)
                        {
                            innerRounds++;
                            rounds++;
                            var step = await driver.StepAsync(stepFactor, 1, cancellationToken);
                            await driver.DelayAsync(_quickDelayMs, cancellationToken);
                            merger.MergePass(await driver.CollectAsync(cancellationToken));

                            if (step.AtBottom)
                            {
                                passEnded = true;
                                await SettleAsync(driver, merger, renderedTurns, deadline, cancellationToken);
                                merger.MergePass(await driver.CollectAsync(cancellationToken));
                            }

                            if (Environment.TickCount64 > deadline)
                            {
                                budgetExhausted = true;
                                break;
                            }
                        }

                        if (!passEnded)
                        {
                            reason = budgetExhausted
                                ? $"the {_budgetMs / 1000}s extraction budget ran out during the verification pass"
                                : "the verification pass could not reach the last message";
                            break;
                        }

                        if (merger.Count == before)
                        {
                            verified = true;
                        }
                    }

                    if (!verified && reason == null)
                    {
                        reason = "a second traversal still found messages the first traversal missed";
                    }
                }
            }

            var complete = reachedBeginning && reachedEnd && stabilized && verified &&
                           !budgetExhausted && merger.Count > 0;

            if (!complete && reason == null)
            {
                reason = reachedEnd ? "the extraction could not be verified" : "the last message was not reached";
            }

            stopwatch.Stop();

            var diagnostics = new ExtractionDiagnostics(
                provider,
                host.Kind,
                initial.Height > 0 ? initial.Height : host.Height,
                initial.Viewport > 0 ? initial.Viewport : host.Viewport,
                rounds,
                merger.Observed,
                merger.Count,
                merger.DuplicatesMerged,
                merger.Updated,
                reachedBeginning,
                reachedEnd,
                stabilized,
                verified,
                budgetExhausted,
                complete,
                complete ? null : reason,
                stopwatch.ElapsedMilliseconds);

            _logger.LogInformation(
                "[{Provider}] Extraction summary:{NewLine}{Summary}",
                provider,
                Environment.NewLine,
                diagnostics.Describe());

            if (!complete)
            {
                _logger.LogWarning(
                    "[{Provider}] The conversation could not be read completely: {Reason}. {Messages} messages were collected but must not be exported as the full conversation",
                    provider,
                    reason,
                    merger.Count);
            }

            return new TranscriptCollection(merger.Turns, rounds, renderedTurns, diagnostics);
        }

        /// <summary>
        /// Waits until the mounted transcript stops growing: no new message and no change of the
        /// transcript height for the dwell period. An empty transcript never counts as settled.
        /// </summary>
        private async Task<SettleResult> SettleAsync(
            ITranscriptDriver driver,
            TranscriptMerger merger,
            int renderedTurns,
            long deadline,
            CancellationToken cancellationToken)
        {
            var height = -1.0;
            var viewport = 0.0;
            var added = 0;
            var stableSince = Environment.TickCount64;
            var started = Environment.TickCount64;

            while (Environment.TickCount64 < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var state = await driver.MeasureAsync(cancellationToken);
                var turns = await driver.CollectAsync(cancellationToken);
                renderedTurns = Math.Max(renderedTurns, turns.Count);
                var newMessages = merger.MergePass(turns);
                added += newMessages;

                var grew = newMessages > 0 || merger.Count == 0 || Math.Abs(state.Height - height) > 4;
                if (grew)
                {
                    height = state.Height;
                    viewport = state.Viewport;
                    stableSince = Environment.TickCount64;
                }
                else if (Environment.TickCount64 - stableSince >= _growthDwellMs)
                {
                    return new SettleResult(true, renderedTurns, added, height, viewport);
                }

                if (Environment.TickCount64 - started >= _growthWaitMs)
                {
                    return new SettleResult(false, renderedTurns, added, height, viewport);
                }

                await driver.DelayAsync(_growthPollMs, cancellationToken);
            }

            return new SettleResult(false, renderedTurns, added, height, viewport);
        }

        /// <summary>
        /// Scrolls every turn element into view, in order, and reads the page after each visit.
        /// A page that fills message text only for the visible turn exposes the whole
        /// conversation this way. The walk only counts as proof of completeness when the page
        /// holds at least as many turns as were already collected, which excludes a virtualised
        /// page whose DOM only holds the current window.
        /// </summary>
        private async Task<WalkResult> WalkTurnsAsync(
            ITranscriptDriver driver,
            string turnSelector,
            TranscriptMerger merger,
            int renderedTurns,
            long deadline,
            CancellationToken cancellationToken)
        {
            var total = await driver.CountTurnsAsync(turnSelector, cancellationToken);
            if (total <= 0)
            {
                return new WalkResult(false, renderedTurns, 0, 0, 0, false, 0);
            }

            if (total * 2 < merger.Count)
            {
                // The DOM holds far fewer turns than were already collected, so it is a
                // virtualised window that swaps its turns while scrolling. Walking it proves
                // nothing about the whole conversation; the scroll verification does that.
                return new WalkResult(false, renderedTurns, 0, 0, total, true, 0);
            }

            var added = 0;
            var visited = 0;
            var readable = 0;

            for (var index = 0; index < total; index++)
            {
                if (Environment.TickCount64 > deadline)
                {
                    break;
                }

                cancellationToken.ThrowIfCancellationRequested();

                if (!await driver.FocusTurnAsync(turnSelector, index, cancellationToken))
                {
                    break;
                }

                await driver.DelayAsync(_turnFocusDelayMs, cancellationToken);
                var turns = await driver.CollectAsync(cancellationToken);
                renderedTurns = Math.Max(renderedTurns, turns.Count);
                added += merger.MergePass(turns);
                visited++;

                // Per-turn evidence. A turn that never shows text is an unreadable turn even
                // when the page as a whole has many messages, so a message total alone can
                // never make an incomplete transcript look complete.
                var length = await driver.TurnContentLengthAsync(turnSelector, index, cancellationToken);
                if (length <= 0)
                {
                    // Lazy content can arrive a moment after the turn becomes visible.
                    await driver.DelayAsync(250, cancellationToken);
                    length = await driver.TurnContentLengthAsync(turnSelector, index, cancellationToken);
                }

                if (length > 0)
                {
                    readable++;
                }

                // A lazy page can add turn elements while it hydrates.
                if (index % 8 == 7)
                {
                    total = Math.Max(total, await driver.CountTurnsAsync(turnSelector, cancellationToken));
                }
            }

            // Every turn must have been visited and every visited turn must have shown readable
            // content. A page that keeps 28 turns but fills only 5 of them is not complete. The
            // turn count is not comparable with the message count (one turn can hold two
            // messages), so completeness is decided per turn, not by a message total. A clearly
            // virtualised window is skipped above instead of being judged here.
            var complete = visited >= total && total > 0 &&
                           readable == visited && merger.Count > 0;
            return new WalkResult(complete, renderedTurns, added, visited, total, false, visited - readable);
        }

        /// <summary>
        /// Returns the transcript to its first message. Share pages pin themselves to the
        /// newest message while they load, so this retries and then walks up in steps instead
        /// of trusting one scroll write.
        /// </summary>
        private async Task<ScrollState> RewindToBeginningAsync(
            ITranscriptDriver driver,
            long deadline,
            CancellationToken cancellationToken)
        {
            var state = await driver.RewindAsync(cancellationToken);

            for (var attempt = 0; attempt < 3 && state.Position > 4 && Environment.TickCount64 < deadline; attempt++)
            {
                await driver.DelayAsync(300, cancellationToken);
                state = await driver.RewindAsync(cancellationToken);
            }

            var guard = 0;
            while (state.Position > 4 && guard++ < _maxRounds && Environment.TickCount64 < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var previous = state.Position;
                state = await driver.StepAsync(0.6, -1, cancellationToken);
                if (!state.Moved || state.Position >= previous)
                {
                    break;
                }

                await driver.DelayAsync(_quickDelayMs, cancellationToken);
            }

            return state;
        }

        private sealed record SettleResult(bool Settled, int Turns, int Added, double Height, double Viewport);

        private sealed record WalkResult(
            bool Complete,
            int Turns,
            int Added,
            int Visited,
            int Total,
            bool Skipped,
            int Unreadable);
    }
}
