using ChatGptToPdf.API.Models.Enums;

namespace ChatGptToPdf.API.Services.Helpers
{
    /// <summary>
    /// Result of validating an extracted conversation before it reaches the PDF renderer.
    /// </summary>
    public sealed record ConversationValidationResult(
        IReadOnlyList<string> Errors,
        int UserCount,
        int AssistantCount,
        IReadOnlyList<string>? Warnings = null)
    {
        public bool IsValid => Errors.Count == 0;

        public IReadOnlyList<string> WarningList => Warnings ?? Array.Empty<string>();

        public int TotalMessages => UserCount + AssistantCount;

        public string DescribeErrors() => string.Join("; ", Errors);
    }

    /// <summary>
    /// Validates the structured conversation model. Extraction must fail loudly instead of
    /// producing a PDF that silently misses messages or prints page markup.
    /// </summary>
    public static class ConversationValidator
    {
        /// <summary>
        /// Longest single message accepted from a share page. A real message never exceeds
        /// this; a much larger value indicates the whole page (or its scripts) was captured.
        /// </summary>
        public const int MaxMessageCharacters = 400_000;

        public static ConversationValidationResult Validate(IReadOnlyList<ChatMessage>? messages)
        {
            var errors = new List<string>();
            var warnings = new List<string>();

            if (messages == null || messages.Count == 0)
            {
                errors.Add("no conversation messages were extracted");
                return new ConversationValidationResult(errors, 0, 0, warnings);
            }

            var userCount = 0;
            var assistantCount = 0;
            var seenMessageIds = new HashSet<string>(StringComparer.Ordinal);
            string? previousNormalized = null;

            for (var index = 0; index < messages.Count; index++)
            {
                var message = messages[index];
                var position = index + 1;

                switch (message.SenderType)
                {
                    case SenderType.User:
                        userCount++;
                        break;
                    case SenderType.Assistant:
                        assistantCount++;
                        break;
                    default:
                        errors.Add($"message {position} has no user/assistant role");
                        break;
                }

                var content = message.Content ?? string.Empty;
                if (string.IsNullOrWhiteSpace(content))
                {
                    errors.Add($"message {position} has empty content");
                    continue;
                }

                if (content.Length > MaxMessageCharacters)
                {
                    errors.Add($"message {position} is {content.Length} characters long and looks like captured page markup");
                }

                var leak = ConversationContentCleaner.DescribeMarkupLeak(content);
                if (leak != null)
                {
                    errors.Add($"message {position} still contains {leak}");
                }

                if (!string.IsNullOrEmpty(message.MessageId))
                {
                    if (!seenMessageIds.Add(message.MessageId))
                    {
                        errors.Add($"message {position} repeats message id {message.MessageId}");
                    }
                }

                // A conversation may legitimately repeat the same text (a retried question, the
                // same instruction twice). That is a warning for the log, never a reason to drop
                // or reject a message: real duplicates are merged by message identity upstream.
                var normalized = content.Trim();
                if (previousNormalized != null && string.Equals(previousNormalized, normalized, StringComparison.Ordinal))
                {
                    warnings.Add($"message {position} repeats the previous message text");
                }

                previousNormalized = normalized;
            }

            if (assistantCount == 0 && userCount > 1)
            {
                errors.Add("no assistant responses were extracted");
            }

            return new ConversationValidationResult(errors, userCount, assistantCount, warnings);
        }

        /// <summary>
        /// Throws a descriptive exception when the conversation is not safe to export.
        /// </summary>
        public static ConversationValidationResult EnsureValid(IReadOnlyList<ChatMessage>? messages)
        {
            var result = Validate(messages);
            if (!result.IsValid)
            {
                throw new InvalidOperationException(
                    "The shared conversation could not be exported because the extracted content failed validation: " +
                    result.DescribeErrors() + ". No PDF was generated.");
            }

            return result;
        }
    }
}
