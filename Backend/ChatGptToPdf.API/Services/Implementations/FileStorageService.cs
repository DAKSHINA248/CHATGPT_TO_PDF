using ChatGptToPdf.API.Services.Interfaces;

namespace ChatGptToPdf.API.Services.Implementations
{
    public class FileStorageService : IFileStorageService
    {
        private readonly IWebHostEnvironment _environment;
        private readonly ILogger<FileStorageService> _logger;

        public FileStorageService(
            IWebHostEnvironment environment,
            ILogger<FileStorageService> logger)
        {
            _environment = environment;
            _logger = logger;
        }

        private string WebRootPath => _environment.WebRootPath
            ?? Path.Combine(_environment.ContentRootPath, "wwwroot");

        public async Task<string> SaveFileAsync(byte[] fileData, string fileName, string subDirectory = "")
        {
            try
            {
                // Create base directory
                var basePath = Path.Combine(WebRootPath, "uploads", subDirectory);
                if (!Directory.Exists(basePath))
                {
                    Directory.CreateDirectory(basePath);
                }

                // Generate unique filename
                var fileExtension = Path.GetExtension(fileName);
                var fileNameWithoutExt = Path.GetFileNameWithoutExtension(fileName);
                var sanitizedFileName = SanitizeFileName(fileNameWithoutExt);
                var uniqueFileName = $"{sanitizedFileName}_{DateTime.Now:yyyyMMdd_HHmmss}{fileExtension}";
                
                var filePath = Path.Combine(basePath, uniqueFileName);

                // Save file
                await System.IO.File.WriteAllBytesAsync(filePath, fileData);
                
                _logger.LogInformation($"File saved: {filePath}");
                
                // Return relative path
                return Path.Combine("uploads", subDirectory, uniqueFileName).Replace("\\", "/");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error saving file: {fileName}");
                throw;
            }
        }

        public async Task<bool> DeleteFileAsync(string filePath)
        {
            try
            {
                if (string.IsNullOrEmpty(filePath))
                    return false;

                var fullPath = Path.Combine(WebRootPath, filePath);
                
                if (!System.IO.File.Exists(fullPath))
                    return false;

                await Task.Run(() => System.IO.File.Delete(fullPath));
                _logger.LogInformation($"File deleted: {filePath}");
                
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error deleting file: {filePath}");
                return false;
            }
        }

        public async Task<byte[]?> GetFileAsync(string filePath)
        {
            try
            {
                if (string.IsNullOrEmpty(filePath))
                    return null;

                var fullPath = Path.Combine(WebRootPath, filePath);
                
                if (!System.IO.File.Exists(fullPath))
                    return null;

                return await System.IO.File.ReadAllBytesAsync(fullPath);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error reading file: {filePath}");
                return null;
            }
        }

        public async Task<bool> FileExistsAsync(string filePath)
        {
            if (string.IsNullOrEmpty(filePath))
                return false;

            var fullPath = Path.Combine(WebRootPath, filePath);
            return await Task.FromResult(System.IO.File.Exists(fullPath));
        }

        private string SanitizeFileName(string fileName)
        {
            var invalidChars = Path.GetInvalidFileNameChars();
            var sanitized = new string(fileName
                .Where(ch => !invalidChars.Contains(ch))
                .ToArray());
            
            return string.IsNullOrEmpty(sanitized) ? "file" : sanitized.Trim();
        }
    }
}
