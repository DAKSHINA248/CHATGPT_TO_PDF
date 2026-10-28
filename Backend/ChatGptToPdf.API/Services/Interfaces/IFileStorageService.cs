namespace ChatGptToPdf.API.Services.Interfaces
{
    public interface IFileStorageService
    {
        /// <summary>
        /// Saves a file to storage
        /// </summary>
        Task<string> SaveFileAsync(byte[] fileData, string fileName, string subDirectory = "");
        
        /// <summary>
        /// Deletes a file from storage
        /// </summary>
        Task<bool> DeleteFileAsync(string filePath);
        
        /// <summary>
        /// Gets a file from storage
        /// </summary>
        Task<byte[]?> GetFileAsync(string filePath);
        
        /// <summary>
        /// Checks if a file exists
        /// </summary>
        Task<bool> FileExistsAsync(string filePath);
    }
}