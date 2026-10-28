using Microsoft.AspNetCore.Mvc;
using ChatGptToPdf.API.Services.Interfaces;

namespace ChatGptToPdf.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Produces("application/json")]
    public class FileController : ControllerBase
    {
        private readonly IFileStorageService _fileStorageService;
        private readonly ILogger<FileController> _logger;

        public FileController(
            IFileStorageService fileStorageService,
            ILogger<FileController> logger)
        {
            _fileStorageService = fileStorageService;
            _logger = logger;
        }

        /// <summary>
        /// Download a file by path
        /// </summary>
        [HttpGet("download")]
        [ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<IActionResult> DownloadFile([FromQuery] string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    return BadRequest(new { error = "File path is required" });
                }

                var fileBytes = await _fileStorageService.GetFileAsync(path);
                
                if (fileBytes == null)
                {
                    return NotFound(new { error = "File not found" });
                }

                var fileName = Path.GetFileName(path);
                var contentType = GetContentType(fileName);

                return File(fileBytes, contentType, fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error downloading file: {path}");
                return StatusCode(500, new { error = "Failed to download file" });
            }
        }

        /// <summary>
        /// Upload a file
        /// </summary>
        [HttpPost("upload")]
        [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> UploadFile(IFormFile file, [FromQuery] string? subDirectory = "")
        {
            try
            {
                if (file == null || file.Length == 0)
                {
                    return BadRequest(new { error = "No file uploaded" });
                }

                // Validate file size (10MB limit)
                if (file.Length > 10 * 1024 * 1024)
                {
                    return BadRequest(new { error = "File size exceeds 10MB limit" });
                }

                // Validate file type
                var allowedExtensions = new[] { ".pdf", ".txt", ".json", ".docx" };
                var extension = Path.GetExtension(file.FileName).ToLower();
                if (!allowedExtensions.Contains(extension))
                {
                    return BadRequest(new { error = "File type not allowed" });
                }

                using var memoryStream = new MemoryStream();
                await file.CopyToAsync(memoryStream);
                var fileBytes = memoryStream.ToArray();

                var filePath = await _fileStorageService.SaveFileAsync(
                    fileBytes, 
                    file.FileName, 
                    subDirectory ?? ""
                );

                return Ok(new
                {
                    success = true,
                    message = "File uploaded successfully",
                    data = new
                    {
                        fileName = file.FileName,
                        fileSize = file.Length,
                        path = filePath,
                        uploadedAt = DateTime.UtcNow
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error uploading file");
                return StatusCode(500, new { error = "Failed to upload file" });
            }
        }

        /// <summary>
        /// Delete a file
        /// </summary>
        [HttpDelete("delete")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<IActionResult> DeleteFile([FromQuery] string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    return BadRequest(new { error = "File path is required" });
                }

                var deleted = await _fileStorageService.DeleteFileAsync(path);
                
                if (!deleted)
                {
                    return NotFound(new { error = "File not found or could not be deleted" });
                }

                return Ok(new
                {
                    success = true,
                    message = "File deleted successfully"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error deleting file: {path}");
                return StatusCode(500, new { error = "Failed to delete file" });
            }
        }

        private string GetContentType(string fileName)
        {
            var extension = Path.GetExtension(fileName).ToLower();
            return extension switch
            {
                ".pdf" => "application/pdf",
                ".txt" => "text/plain",
                ".json" => "application/json",
                ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                _ => "application/octet-stream"
            };
        }
    }
}