using ChatGptToPdf.API.Models.Enums;
using ChatGptToPdf.API.Services.Helpers;
using Xunit;

namespace ChatGptToPdf.Tests
{
    /// <summary>
    /// Regression tests for streaming-replay collapse: ChatGPT share payloads can contain
    /// several snapshots of the same assistant turn — full replays, interior slices that
    /// start at a section boundary, and suffix fragments. Each must collapse to one message
    /// per turn without dropping distinct turns or any user message.
    /// </summary>
    public class StreamingReplayCollapseTests
    {
        private static ChatMessage Assistant(string content) => new()
        {
            SenderType = SenderType.Assistant,
            Content = content,
        };

        private static ChatMessage User(string content) => new()
        {
            SenderType = SenderType.User,
            Content = content,
        };

        private static string LongSection(int number, string filler) =>
            $"## {number}. Section {number}\n\n{filler}";

        private static string LongTurn() =>
            string.Join("\n\n", Enumerable.Range(1, 24).Select(i => LongSection(i, new string('x', 500) + i)));

        [Fact]
        public void Identical_consecutive_snapshots_collapse_to_one()
        {
            var turn = LongTurn();
            var messages = new List<ChatMessage>
            {
                User("question"),
                Assistant(turn),
                Assistant(turn),
            };

            var collapsed = ChatParserHelper.CollapseStreamingReplays(messages);

            Assert.Equal(2, collapsed.Count);
            Assert.Equal(turn, collapsed[1].Content);
        }

        [Fact]
        public void Grown_prefix_snapshot_keeps_the_fuller_version()
        {
            var full = LongTurn();
            var partial = full[..^600]; // older snapshot that has not finished streaming

            var collapsed = ChatParserHelper.CollapseStreamingReplays(new List<ChatMessage>
            {
                Assistant(partial),
                Assistant(full),
            });

            Assert.Single(collapsed);
            Assert.Equal(full, collapsed[0].Content);
        }

        [Fact]
        public void Interior_slice_does_not_suppress_the_fuller_kept_snapshot()
        {
            var full = LongTurn();

            // An interior slice that starts at a section boundary: shares long verbatim
            // blocks with the full snapshot but begins mid-turn.
            var slice = full[7000..];

            var collapsed = ChatParserHelper.CollapseStreamingReplays(new List<ChatMessage>
            {
                Assistant(full),
                Assistant(slice),
            });

            Assert.Single(collapsed);
            Assert.Equal(full, collapsed[0].Content);
        }

        [Fact]
        public void Non_adjacent_snapshots_of_one_turn_collapse_across_intervening_slices()
        {
            var full = LongTurn();
            var partial = full[..^600];
            var slice = full[7000..];

            // The stream emits: early snapshot, interior slice, then the full turn.
            var collapsed = ChatParserHelper.CollapseStreamingReplays(new List<ChatMessage>
            {
                Assistant(partial),
                Assistant(slice),
                Assistant(full),
            });

            Assert.Single(collapsed);
            Assert.Equal(full, collapsed[0].Content);
        }

        [Fact]
        public void Distinct_assistant_turns_are_never_collapsed()
        {
            // Wholly different content: section text uses different filler characters, so
            // no sampled verbatim block from one turn ever appears in the other.
            var first = string.Join("\n\n", Enumerable.Range(1, 24).Select(i => LongSection(i, new string('x', 500) + i)));
            var second = string.Join("\n\n", Enumerable.Range(1, 24).Select(i => LongSection(i, new string('y', 500) + i)));

            var collapsed = ChatParserHelper.CollapseStreamingReplays(new List<ChatMessage>
            {
                Assistant(first),
                Assistant(second),
            });

            Assert.Equal(2, collapsed.Count);
        }

        [Fact]
        public void User_messages_never_break_or_get_lost()
        {
            var full = LongTurn();
            var messages = new List<ChatMessage>
            {
                User("first question"),
                Assistant(full),
                Assistant(full),            // replay
                User("second question"),
                Assistant(LongTurn() + "\n\nExtra closing paragraph from the next turn."),
            };

            var collapsed = ChatParserHelper.CollapseStreamingReplays(messages);

            Assert.Equal(4, collapsed.Count);
            Assert.Equal(2, collapsed.Count(m => m.SenderType == SenderType.User));
            Assert.Equal("first question", collapsed[0].Content);
            Assert.Equal("second question", collapsed[2].Content);
        }

        [Fact]
        public void Short_messages_are_never_treated_as_replays()
        {
            var collapsed = ChatParserHelper.CollapseStreamingReplays(new List<ChatMessage>
            {
                Assistant("Sure!"),
                Assistant("Done."),
            });

            Assert.Equal(2, collapsed.Count);
        }

        [Fact]
        public void Replayed_full_turn_list_collapses_and_preserves_order()
        {
            // Mirrors the observed payload shape: several snapshots of turn A interleaved
            // with slices, then the user, then snapshots of turn B.
            var turnA = LongTurn();
            var turnB = string.Join("\n\n", Enumerable.Range(1, 24).Select(i => LongSection(i, new string('z', 500) + i)));

            var messages = new List<ChatMessage>
            {
                User("q1"),
                Assistant(turnA[..^600]),
                Assistant(turnA[7000..]),
                Assistant(turnA),
                User("q2"),
                Assistant(turnB),
                Assistant(turnB),
            };

            var collapsed = ChatParserHelper.CollapseStreamingReplays(messages);

            Assert.Equal(4, collapsed.Count);
            Assert.Equal(User("q1").Content, collapsed[0].Content);
            Assert.Equal(turnA, collapsed[1].Content);
            Assert.Equal(User("q2").Content, collapsed[2].Content);
            Assert.Equal(turnB, collapsed[3].Content);
        }
    }
}
