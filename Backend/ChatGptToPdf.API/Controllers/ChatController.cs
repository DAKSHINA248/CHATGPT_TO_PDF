using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ChatGptToPdf.API.Data;
using ChatGptToPdf.API.Models.DTOs;
using ChatGptToPdf.API.Models.Entities;
using ChatGptToPdf.API.Models.Enums;
using ChatGptToPdf.API.Services.Interfaces;
using ChatGptToPdf.API.Services.Helpers;

namespace ChatGptToPdf.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Produces("application/json")]
    public class ChatController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly IPdfGeneratorService _pdfService;
        private readonly IChatService _chatService;
        private readonly IFileStorageService _fileStorageService;
        private readonly ILogger<ChatController> _logger;

        public ChatController(
            ApplicationDbContext context,
            IPdfGeneratorService pdfService,
            IChatService chatService,
            IFileStorageService fileStorageService,
            ILogger<ChatController> logger)
        {
            _context = context;
            _pdfService = pdfService;
            _chatService = chatService;
            _fileStorageService = fileStorageService;
            _logger = logger;
        }

        /// <summary>
        /// Process a ChatGPT, Gemini or Grok shareable link and generate PDF
        /// </summary>
        [HttpPost("process")]
        [ProducesResponseType(typeof(ChatResponseDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> ProcessChat([FromBody] ChatInputDto input)
        {
            var processingWatch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                // Validate input
                if (!ModelState.IsValid)
                {
                    return BadRequest(ModelState);
                }

                // Validate link
                if (!_chatService.IsValidChatGptLink(input.ShareableLink))
                {
                    return BadRequest(new { error = "Invalid share link. Paste a shared ChatGPT, Gemini or Grok conversation URL." });
                }

                _logger.LogInformation($"Processing chat: {input.ShareableLink}");

                // Use the messages already loaded by preview when available. This avoids
                // fetching the same share link a second time during PDF generation.
                var messages = input.Messages?.Select(message => new ChatMessage
                {
                    SenderType = Enum.TryParse<SenderType>(message.Sender, true, out var sender)
                        ? sender
                        : SenderType.Assistant,
                    Content = message.Content,
                    Timestamp = message.Timestamp
                }).ToList();

                // When the caller did not supply messages, fetch the conversation here. The
                // returned chat name is ignored for naming (the PDF name comes from the caller)
                // but the combined fetch keeps a single code path for extraction.
                if (messages == null || messages.Count == 0)
                {
                    var (fetchedMessages, _) = await _chatService.ProcessChatLinkWithMetadata(input.ShareableLink);
                    messages = fetchedMessages;
                }
                
                if (!messages.Any())
                {
                    return BadRequest(new { error = "No messages found in the chat" });
                }

                // 2. Generate PDF. The provider drives the theme and the document header; the
                //    extraction pipeline is shared by all three providers.
                var provider = _chatService.GetProviderName(input.ShareableLink);
                var defaultPrefix = provider switch
                {
                    "Gemini" => "Gemini_Conversation_",
                    "Grok" => "Grok_Conversation_",
                    _ => "ChatGPT_Conversation_"
                };
                var pdfName = string.IsNullOrWhiteSpace(input.PdfName) 
                    ? $"{defaultPrefix}{DateTime.Now:yyyyMMdd_HHmmss}" 
                    : input.PdfName;

                var (pdfBytes, filePath) = await _pdfService.GenerateAndSavePdfAsync(
                    messages, pdfName, provider, input.ShareableLink);

                _logger.LogInformation(
                    "PDF export finished for {Provider}: {Messages} messages, {Size} bytes in {Elapsed} ms ({File})",
                    provider,
                    messages.Count,
                    pdfBytes.Length,
                    processingWatch.ElapsedMilliseconds,
                    filePath);

                // 3. Save to database
                var conversation = new ChatConversation
                {
                    PdfName = pdfName,
                    ShareableLink = input.ShareableLink,
                    TotalMessages = messages.Count,
                    CreatedAt = DateTime.UtcNow,
                    PdfPath = filePath,
                    FileSize = pdfBytes.Length,
                    UserNotes = input.UserNotes
                };

                await _context.ChatConversations.AddAsync(conversation);
                await _context.SaveChangesAsync();

                // 4. Save messages
                var messageEntities = messages.Select((msg, index) => new Message
                {
                    ConversationId = conversation.Id,
                    SenderType = msg.SenderType,
                    MessageContent = msg.Content,
                    MessageOrder = index,
                    Timestamp = msg.Timestamp ?? DateTime.UtcNow,
                    MessageId = msg.MessageId
                });

                await _context.Messages.AddRangeAsync(messageEntities);
                await _context.SaveChangesAsync();

                // 5. Prepare response
                var response = new ChatResponseDto
                {
                    ConversationId = conversation.Id,
                    PdfName = conversation.PdfName,
                    PdfPath = conversation.PdfPath ?? string.Empty,
                    TotalMessages = conversation.TotalMessages,
                    CreatedAt = conversation.CreatedAt,
                    FileSize = conversation.FileSize ?? 0,
                    DownloadUrl = $"{Request.Scheme}://{Request.Host}/{conversation.PdfPath}"
                };

                _logger.LogInformation($"Successfully processed chat. Conversation ID: {conversation.Id}");

                return Ok(new
                {
                    success = true,
                    data = response,
                    message = "PDF generated successfully!"
                });
            }
            catch (ArgumentException ex)
            {
                _logger.LogWarning(ex, "Validation error");
                return BadRequest(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex, "Unable to process chat");
                return BadRequest(new { error = ex.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing chat");
                return StatusCode(500, new { 
                    error = ex.Message,
                    details = ex.InnerException?.Message 
                });
            }
        }

        /// <summary>
        /// Fetch and parse a ChatGPT, Gemini or Grok shareable link without generating a PDF
        /// </summary>
        [HttpPost("preview")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> PreviewChat([FromBody] ChatInputDto input)
        {
            try
            {
                if (!ModelState.IsValid)
                {
                    return BadRequest(ModelState);
                }

                if (!_chatService.IsValidChatGptLink(input.ShareableLink))
                {
                    return BadRequest(new { error = "Invalid share link. Paste a shared ChatGPT, Gemini or Grok conversation URL." });
                }

                var (messages, chatName) = await _chatService.ProcessChatLinkWithMetadata(input.ShareableLink);

                return Ok(new
                {
                    success = true,
                    // Best-effort conversation title extracted from the share page; null when
                    // the source does not establish one.
                    chatName,
                    data = messages.Select(message => new
                    {
                        sender = message.SenderType.ToString(),
                        content = message.Content,
                        timestamp = message.Timestamp
                    })
                });
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error previewing chat");
                return StatusCode(500, new
                {
                    error = ex.Message,
                    details = ex.InnerException?.Message
                });
            }
        }

        /// <summary>
        /// Get all conversation history
        /// </summary>
        [HttpGet("history")]
        [ProducesResponseType(typeof(IEnumerable<object>), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetHistory(
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 10,
            [FromQuery] string? search = null)
        {
            try
            {
                var query = _context.ChatConversations.AsQueryable();

                // Apply search filter
                if (!string.IsNullOrWhiteSpace(search))
                {
                    query = query.Where(c => 
                        c.PdfName.Contains(search) || 
                        c.ShareableLink.Contains(search) ||
                        (c.UserNotes != null && c.UserNotes.Contains(search))
                    );
                }

                // Get total count for pagination
                var totalCount = await query.CountAsync();

                // Get paginated results
                var conversations = await query
                    .OrderByDescending(c => c.CreatedAt)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .Select(c => new
                    {
                        c.Id,
                        c.PdfName,
                        c.ShareableLink,
                        c.CreatedAt,
                        c.TotalMessages,
                        c.FileSize,
                        c.PdfPath,
                        c.UserNotes,
                        MessageCount = c.Messages.Count
                    })
                    .ToListAsync();

                return Ok(new
                {
                    success = true,
                    data = conversations,
                    pagination = new
                    {
                        currentPage = page,
                        pageSize = pageSize,
                        totalCount = totalCount,
                        totalPages = (int)Math.Ceiling((double)totalCount / pageSize)
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching history");
                return StatusCode(500, new { error = "Failed to fetch history" });
            }
        }

        /// <summary>
        /// Get a specific conversation by ID
        /// </summary>
        [HttpGet("history/{id}")]
        [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<IActionResult> GetConversation(int id)
        {
            try
            {
                var conversation = await _context.ChatConversations
                    .Include(c => c.Messages)
                    .FirstOrDefaultAsync(c => c.Id == id);

                if (conversation == null)
                {
                    return NotFound(new { error = "Conversation not found" });
                }

                var messages = conversation.Messages
                    .OrderBy(m => m.MessageOrder)
                    .Select(m => new
                    {
                        m.Id,
                        m.SenderType,
                        m.MessageContent,
                        m.Timestamp,
                        m.MessageOrder
                    })
                    .ToList();

                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        conversation.Id,
                        conversation.PdfName,
                        conversation.ShareableLink,
                        conversation.CreatedAt,
                        conversation.TotalMessages,
                        conversation.FileSize,
                        conversation.PdfPath,
                        conversation.UserNotes,
                        Messages = messages
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error fetching conversation {id}");
                return StatusCode(500, new { error = "Failed to fetch conversation" });
            }
        }

        /// <summary>
        /// Delete a conversation by ID
        /// </summary>
        [HttpDelete("history/{id}")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<IActionResult> DeleteConversation(int id)
        {
            try
            {
                var conversation = await _context.ChatConversations
                    .Include(c => c.Messages)
                    .FirstOrDefaultAsync(c => c.Id == id);

                if (conversation == null)
                {
                    return NotFound(new { error = "Conversation not found" });
                }

                // Delete PDF file
                if (!string.IsNullOrEmpty(conversation.PdfPath))
                {
                    await _fileStorageService.DeleteFileAsync(conversation.PdfPath);
                }

                // Delete from database (Messages will be deleted automatically due to cascade)
                _context.ChatConversations.Remove(conversation);
                await _context.SaveChangesAsync();

                _logger.LogInformation($"Deleted conversation {id}");
                
                return NoContent();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error deleting conversation {id}");
                return StatusCode(500, new { error = "Failed to delete conversation" });
            }
        }

        /// <summary>
        /// Download PDF by conversation ID
        /// </summary>
        [HttpGet("download/{id}")]
        [ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<IActionResult> DownloadPdf(int id)
        {
            try
            {
                var conversation = await _context.ChatConversations
                    .FirstOrDefaultAsync(c => c.Id == id);

                if (conversation == null || string.IsNullOrEmpty(conversation.PdfPath))
                {
                    return NotFound(new { error = "PDF not found" });
                }

                var pdfBytes = await _fileStorageService.GetFileAsync(conversation.PdfPath);
                
                if (pdfBytes == null)
                {
                    return NotFound(new { error = "PDF file not found on server" });
                }

                var fileName = Path.GetFileName(conversation.PdfPath);
                
                return File(
                    pdfBytes, 
                    "application/pdf", 
                    fileName
                );
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error downloading PDF for conversation {id}");
                return StatusCode(500, new { error = "Failed to download PDF" });
            }
        }

        /// <summary>
        /// Update conversation notes
        /// </summary>
        [HttpPatch("history/{id}")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<IActionResult> UpdateNotes(int id, [FromBody] UpdateNotesDto updateDto)
        {
            try
            {
                var conversation = await _context.ChatConversations
                    .FirstOrDefaultAsync(c => c.Id == id);

                if (conversation == null)
                {
                    return NotFound(new { error = "Conversation not found" });
                }

                conversation.UserNotes = updateDto.UserNotes;
                await _context.SaveChangesAsync();

                return Ok(new
                {
                    success = true,
                    message = "Notes updated successfully",
                    data = new
                    {
                        conversation.Id,
                        conversation.UserNotes
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error updating notes for conversation {id}");
                return StatusCode(500, new { error = "Failed to update notes" });
            }
        }

        /// <summary>
        /// Get statistics about conversations
        /// </summary>
        [HttpGet("stats")]
        [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetStats()
        {
            try
            {
                var totalConversations = await _context.ChatConversations.CountAsync();
                var totalMessages = await _context.Messages.CountAsync();
                var totalSize = await _context.ChatConversations
                    .Where(c => c.FileSize.HasValue)
                    .SumAsync(c => c.FileSize ?? 0);
                
                var lastWeek = DateTime.UtcNow.AddDays(-7);
                var recentConversations = await _context.ChatConversations
                    .Where(c => c.CreatedAt >= lastWeek)
                    .CountAsync();

                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        totalConversations,
                        totalMessages,
                        totalSizeMB = Math.Round(totalSize / (1024.0 * 1024.0), 2),
                        recentConversations,
                        lastUpdated = DateTime.UtcNow
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching stats");
                return StatusCode(500, new { error = "Failed to fetch statistics" });
            }
        }

        /// <summary>
        /// Test endpoint to verify API is working
        /// </summary>
        [HttpGet("test")]
        [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
        public IActionResult Test()
        {
            return Ok(new
            {
                message = "Chat API is working!",
                timestamp = DateTime.UtcNow,
                version = "1.0.0"
            });
        }
    }

    // DTO for updating notes
    public class UpdateNotesDto
    {
        public string? UserNotes { get; set; }
    }
}
