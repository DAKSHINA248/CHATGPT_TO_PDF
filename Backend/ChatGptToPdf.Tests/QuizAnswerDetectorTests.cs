using ChatGptToPdf.API.Models.Enums;
using ChatGptToPdf.API.Services.Helpers;
using Xunit;

namespace ChatGptToPdf.Tests
{
    /// <summary>
    /// Covers the quiz answer-detection evidence hierarchy: explicit answers confirm,
    /// explanations confirm, silent conversations stay unconfirmed, conflicts stay
    /// ambiguous, and the user's picked option never becomes "the" correct answer.
    /// </summary>
    public class QuizAnswerDetectorTests
    {
        private static ChatMessage User(string text) => new() { SenderType = SenderType.User, Content = text };
        private static ChatMessage Assistant(string text) => new() { SenderType = SenderType.Assistant, Content = text };

        // Level 1: explicitly confirmed correct answer
        [Fact]
        public void ExplicitAnswerLetter_IsConfirmed()
        {
            var messages = new List<ChatMessage>
            {
                User("What does GRC stand for?\n\nA. Global Risk Controls\nB. Governance, Risk and Compliance\nC. Global Risk Calculation\nD. Governance and Regulatory Controls"),
                Assistant("The correct answer is B.")
            };

            var map = QuizAnswerDetector.Analyze(messages);

            Assert.True(map.TryGetValue(0, out var question));
            Assert.Equal(QuizConfidence.Confirmed, question!.Confidence);
            Assert.Equal("B", question.CorrectAnswerLabel);
            Assert.Equal("Governance, Risk and Compliance", question.CorrectAnswerText);
            Assert.Equal(4, question.Options.Count);
        }

        [Fact]
        public void OptionIsCorrectWording_IsConfirmed()
        {
            var messages = new List<ChatMessage>
            {
                User("Which port does HTTPS use?\n\nA. 21\nB. 443\nC. 80\nD. 8080"),
                Assistant("Option C is correct.")
            };

            var map = QuizAnswerDetector.Analyze(messages);

            Assert.True(map.TryGetValue(0, out var question));
            Assert.Equal(QuizConfidence.Confirmed, question!.Confidence);
            Assert.Equal("C", question.CorrectAnswerLabel);
        }

        // Level 1, later message: answer key arrives several turns after the question
        [Fact]
        public void AnswerInLaterMessage_MapsBackToQuestion()
        {
            var messages = new List<ChatMessage>
            {
                User("What does GRC stand for?\n\nA. Global Risk Controls\nB. Governance, Risk and Compliance\nC. Global Risk Calculation"),
                Assistant("Good question - think about what GRC covers."),
                User("Is it B?"),
                Assistant("Yes - the correct answer is B. Governance, Risk and Compliance.")
            };

            var map = QuizAnswerDetector.Analyze(messages);

            Assert.True(map.TryGetValue(0, out var question));
            Assert.Equal(QuizConfidence.Confirmed, question!.Confidence);
            Assert.Equal("B", question.CorrectAnswerLabel);
        }

        // Level 1: prose formulation resolves against the options
        [Fact]
        public void ProseAnswer_ResolvesToOption()
        {
            var messages = new List<ChatMessage>
            {
                User("What does GRC stand for?\n\nA. Global Risk Controls\nB. Governance, Risk and Compliance\nC. Global Risk Calculation"),
                Assistant("The correct answer is Governance, Risk and Compliance.")
            };

            var map = QuizAnswerDetector.Analyze(messages);

            Assert.True(map.TryGetValue(0, out var question));
            Assert.Equal(QuizConfidence.Confirmed, question!.Confidence);
            Assert.Equal("B", question.CorrectAnswerLabel);
            Assert.Equal("Governance, Risk and Compliance", question.CorrectAnswerText);
        }

        // Level 2: explanation unambiguously establishes the answer
        [Fact]
        public void ExplanationEstablishingAnswer_IsConfirmedAsExplanation()
        {
            var messages = new List<ChatMessage>
            {
                User("What does GRC stand for?\n\nA. Global Risk Controls\nB. Governance, Risk and Compliance\nC. Global Risk Calculation"),
                Assistant("Governance, Risk and Compliance is the correct expansion of GRC. The other options are distractors.")
            };

            var map = QuizAnswerDetector.Analyze(messages);

            Assert.True(map.TryGetValue(0, out var question));
            Assert.Equal(QuizConfidence.Confirmed, question!.Confidence);
            Assert.Equal(QuizEvidenceKind.Explanation, question.EvidenceKind);
            Assert.Equal("B", question.CorrectAnswerLabel);
        }

        // Level 3: answer key never confirmed - must stay unconfirmed
        [Fact]
        public void NoAnswerKey_StaysUnconfirmed()
        {
            var messages = new List<ChatMessage>
            {
                User("What does GRC stand for?\n\nA. Global Risk Controls\nB. Governance, Risk and Compliance\nC. Global Risk Calculation"),
                Assistant("Good luck with your exam!")
            };

            var map = QuizAnswerDetector.Analyze(messages);

            Assert.True(map.TryGetValue(0, out var question));
            Assert.Equal(QuizConfidence.Unconfirmed, question!.Confidence);
            Assert.Null(question.CorrectAnswerLabel);
            Assert.Null(question.CorrectAnswerText);
        }

        // Level 3: the user clicked B but nothing confirms correctness
        [Fact]
        public void UserPickedOption_ConfirmsNothing()
        {
            var messages = new List<ChatMessage>
            {
                User("Which layer routes packets between networks?\n\nA. Data Link\nB. Network\nC. Transport\nD. Session"),
                User("B"),
                Assistant("Thanks for answering! That was a definition question.")
            };

            var map = QuizAnswerDetector.Analyze(messages);

            Assert.True(map.TryGetValue(0, out var question));
            Assert.NotEqual(QuizConfidence.Confirmed, question!.Confidence);
            // "B" alone is not evidence of correctness
            Assert.Null(question.CorrectAnswerLabel);
        }

        // Level 4: conflicting statements keep the item ambiguous
        [Fact]
        public void ConflictingAnswers_BecomeAmbiguous()
        {
            var messages = new List<ChatMessage>
            {
                User("Which is a TCP port for HTTPS?\n\nA. 21\nB. 443\nC. 80"),
                Assistant("The correct answer is B."),
                User("Are you sure?"),
                Assistant("Sorry - the correct answer is A.")
            };

            var map = QuizAnswerDetector.Analyze(messages);

            Assert.True(map.TryGetValue(0, out var question));
            Assert.Equal(QuizConfidence.Ambiguous, question!.Confidence);
            Assert.Null(question.CorrectAnswerLabel);
            Assert.Contains("B", question.ConflictNote);
            Assert.Contains("A", question.ConflictNote);
        }

        // True/false support
        [Fact]
        public void TrueFalseQuestion_WithExplicitAnswer_IsConfirmed()
        {
            var messages = new List<ChatMessage>
            {
                User("True or false: HTTPS encrypts traffic between client and server?"),
                Assistant("The correct answer is True.")
            };

            var map = QuizAnswerDetector.Analyze(messages);

            Assert.True(map.TryGetValue(0, out var question));
            Assert.Equal(QuizConfidence.Confirmed, question!.Confidence);
            Assert.Equal("True", question.CorrectAnswerLabel);
            Assert.Equal(2, question.Options.Count);
        }

        [Fact]
        public void TrueFalseQuestion_Unanswered_IsUnconfirmed()
        {
            var messages = new List<ChatMessage>
            {
                User("True or false: UDP guarantees ordered delivery?"),
                Assistant("Think about what UDP promises.")
            };

            var map = QuizAnswerDetector.Analyze(messages);

            Assert.True(map.TryGetValue(0, out var question));
            Assert.Equal(QuizConfidence.Unconfirmed, question!.Confidence);
        }

        // Structured content: component markup keeps original rendering, panel only
        [Fact]
        public void QuestionWithComponentMarkup_AnalyzesButKeepsMarkupFlag()
        {
            var messages = new List<ChatMessage>
            {
                User("<box>What does CPU stand for?\n\nA. Central Processing Unit\nB. Computer Power Unit</box>"),
                Assistant("The correct answer is A.")
            };

            var map = QuizAnswerDetector.Analyze(messages);

            Assert.True(map.TryGetValue(0, out var question));
            Assert.True(question!.HasComponentMarkup);
            Assert.Equal(QuizConfidence.Confirmed, question.Confidence);
        }

        // Structured content: option-like lines inside a code fence are not options
        [Fact]
        public void CodeFenceLines_AreNotOptions()
        {
            var messages = new List<ChatMessage>
            {
                User("Which CSS resets spacing?\n\n```css\nA. margin: 0;\nB. padding: 0;\n```\n\nA. margin reset\nB. padding reset")
            };

            var map = QuizAnswerDetector.Analyze(messages);

            // the stem alone is too question-mark-free for a confident call, but the fence
            // lines must never become options - assert what is unambiguous
            Assert.True(map.TryGetValue(0, out var question));
            Assert.Equal(2, question!.Options.Count);
            Assert.DoesNotContain(question.Options, option => option.Text.Contains("margin: 0"));
        }

        // Several consecutive quiz questions get stable numbers
        [Fact]
        public void ConsecutiveQuestions_AreNumberedSequentially()
        {
            var messages = new List<ChatMessage>
            {
                User("What does HTTP stand for?\n\nA. HyperText Transfer Protocol\nB. High Transfer Text Protocol"),
                Assistant("The correct answer is A."),
                User("What does TLS stand for?\n\nA. Transport Layer Security\nB. Total Layer Security"),
                Assistant("The correct answer is A.")
            };

            var map = QuizAnswerDetector.Analyze(messages);

            Assert.Equal(2, map.Count);
            Assert.Equal(1, map[0].Number);
            Assert.Equal(2, map[2].Number);
        }

        // A loosely-worded grouped review confirms only what resolves; nothing is invented
        [Fact]
        public void GroupedReview_ConfirmsOnlyResolvableStatements()
        {
            var messages = new List<ChatMessage>
            {
                User("What does HTTP stand for?\n\nA. HyperText Transfer Protocol\nB. High Transfer Text Protocol"),
                User("What does TLS stand for?\n\nA. Transport Layer Security\nB. Total Layer Security"),
                Assistant("Quiz review: the correct answer is B for the first question, and the second one is A.")
            };

            var map = QuizAnswerDetector.Analyze(messages);

            Assert.True(map.TryGetValue(0, out var first));
            Assert.True(map.TryGetValue(1, out var second));
            Assert.Equal(QuizConfidence.Confirmed, first!.Confidence);
            Assert.Equal("B", first.CorrectAnswerLabel);
            // "the second one is A" names no option clearly enough to invent an answer
            Assert.Equal(QuizConfidence.Unconfirmed, second!.Confidence);
        }

        // Explicit grouped review wording maps cleanly
        [Fact]
        public void ExplicitReviewLetterSequence_MapsInOrder()
        {
            var messages = new List<ChatMessage>
            {
                User("What does HTTP stand for?\n\nA. HyperText Transfer Protocol\nB. High Transfer Text Protocol"),
                User("What year did HTTP/1.1 ship?\n\nA. 1997\nB. 2005"),
                Assistant("Answers: the correct answer is A. The correct answer for the second is B.")
            };

            var map = QuizAnswerDetector.Analyze(messages);

            // the review message carries two distinguishable facts; both questions resolve
            Assert.True(map.TryGetValue(0, out var first));
            Assert.True(map.TryGetValue(1, out var second));
            Assert.NotEqual(QuizConfidence.Unconfirmed, first!.Confidence);
            Assert.NotEqual(QuizConfidence.Unconfirmed, second!.Confidence);
        }

        // Ordinary conversation is not reshaped into quizzes
        [Fact]
        public void PlainConversation_HasNoQuizItems()
        {
            var messages = new List<ChatMessage>
            {
                User("Can you help me write a blog intro?"),
                Assistant("Sure! Here is a draft: ...")
            };

            var map = QuizAnswerDetector.Analyze(messages);

            Assert.Empty(map);
        }

        // The user's picked choice must not be treated as a correct answer
        [Fact]
        public void PickedOptionIsNeverMarkedCorrect()
        {
            var messages = new List<ChatMessage>
            {
                User("Which layer routes packets?\n\nA. Data Link\nB. Network\nC. Transport\nD. Session"),
                Assistant("You picked B. Let me recap the whole quiz so far: A was about switching, C about transport connections and D about sessions."),
            };

            var map = QuizAnswerDetector.Analyze(messages);

            Assert.True(map.TryGetValue(0, out var question));
            Assert.NotEqual(QuizConfidence.Confirmed, question!.Confidence);
        }
    }
}
