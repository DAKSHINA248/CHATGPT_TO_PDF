// ========================================
// File Download Utilities
// ========================================

/**
 * Download a file from a URL
 */
function downloadFileFromUrl(url, filename) {
    const link = document.createElement('a');
    link.href = url;
    link.download = filename || getFilenameFromUrl(url);
    document.body.appendChild(link);
    link.click();
    document.body.removeChild(link);
}

/**
 * Download a blob as a file
 */
function downloadBlob(blob, filename) {
    const url = URL.createObjectURL(blob);
    downloadFileFromUrl(url, filename);
    // Revoke the URL after a delay
    // Keep it alive long enough for slower browsers/download managers.
    setTimeout(() => URL.revokeObjectURL(url), 10000);
}

/**
 * Download a file (handles Blob, byte array, or string URL)
 */
function downloadFile(fileData, filename) {
    if (fileData instanceof Blob) {
        downloadBlob(fileData, filename);
    } else if (typeof fileData === 'string' && (fileData.startsWith('http://') || fileData.startsWith('https://') || fileData.startsWith('/') || fileData.startsWith('blob:'))) {
        downloadFileFromUrl(fileData, filename);
    } else if (fileData instanceof Uint8Array || ArrayBuffer.isView(fileData)) {
        downloadBytes(fileData, filename);
    } else {
        downloadData(fileData, filename);
    }
}

/**
 * Download data as a file
 */
function downloadData(data, filename, mimeType = 'application/octet-stream') {
    const blob = new Blob([data], { type: mimeType });
    downloadBlob(blob, filename);
}

/**
 * Download text as a file
 */
function downloadText(text, filename) {
    downloadData(text, filename, 'text/plain');
}

/**
 * Download JSON as a file
 */
function downloadJson(data, filename) {
    const json = JSON.stringify(data, null, 2);
    downloadText(json, filename || 'data.json');
}

/**
 * Download a file from a byte array (Uint8Array)
 */
function downloadBytes(bytes, filename) {
    const blob = new Blob([bytes], { type: 'application/octet-stream' });
    downloadBlob(blob, filename);
}

/**
 * Download a PDF from a blob
 */
function downloadPdf(blob, filename) {
    downloadBlob(blob, filename || 'document.pdf');
}

/**
 * Get filename from URL
 */
function getFilenameFromUrl(url) {
    try {
        const urlObj = new URL(url);
        const pathname = urlObj.pathname;
        const filename = pathname.split('/').pop();
        return filename || 'download';
    } catch (_) {
        return 'download';
    }
}

/**
 * Get file extension from filename
 */
function getFileExtension(filename) {
    return filename.split('.').pop().toLowerCase();
}

/**
 * Check if a file is a valid type
 */
function isValidFileType(filename, allowedTypes) {
    const ext = getFileExtension(filename);
    return allowedTypes.includes(ext);
}

/**
 * Format file size for display
 */
function formatFileSize(bytes) {
    if (bytes === 0) return '0 B';
    const k = 1024;
    const sizes = ['B', 'KB', 'MB', 'GB', 'TB'];
    const i = Math.floor(Math.log(bytes) / Math.log(k));
    return parseFloat((bytes / Math.pow(k, i)).toFixed(2)) + ' ' + sizes[i];
}

// Expose globally for browser window
window.downloadFile = downloadFile;
window.downloadBlob = downloadBlob;
window.downloadPdf = downloadPdf;
window.downloadFileFromUrl = downloadFileFromUrl;
window.downloadData = downloadData;
window.downloadText = downloadText;
window.downloadJson = downloadJson;
window.downloadBytes = downloadBytes;

// Export for use in other files
if (typeof module !== 'undefined' && module.exports) {
    module.exports = {
        downloadFile,
        downloadFileFromUrl,
        downloadBlob,
        downloadData,
        downloadText,
        downloadJson,
        downloadBytes,
        downloadPdf,
        getFilenameFromUrl,
        getFileExtension,
        isValidFileType,
        formatFileSize
    };
}