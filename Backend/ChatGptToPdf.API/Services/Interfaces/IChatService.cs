using ChatGptToPdf.API.Services.Helpers;

namespace ChatGptToPdf.API.Services.Interfaces
{
    public interface IChatService
    {
        /// <summary>
        /// Fetches chat content from a ChatGPT shareable link
        /// </summary>
        Task<string> FetchChatFromLink(string shareableLink);
        
        /// <summary>
        /// Processes chat from link and returns parsed messages
        /// </summary>
        Task<List<ChatMessage>> ProcessChatLink(string shareableLink);

        /// <summary>
        /// Processes chat from link and returns parsed messages together with the chat name
        /// extracted from the share page, when the source exposes one. The name is best-effort:
        /// null when the source does not establish a title.
        /// </summary>
        Task<(List<ChatMessage> Messages, string? ChatName)> ProcessChatLinkWithMetadata(string shareableLink);
        
        /// <summary>
        /// Validates if a link is a valid ChatGPT shareable link
        /// </summary>
        bool IsValidChatGptLink(string link);
    }
}