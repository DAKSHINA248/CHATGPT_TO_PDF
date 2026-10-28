// ========================================
// Validation Utilities
// ========================================

/**
 * Check if a string is a valid URL
 */
function isValidUrl(string) {
    try {
        const url = new URL(string);
        return url.protocol === 'http:' || url.protocol === 'https:';
    } catch (_) {
        return false;
    }
}

/**
 * Check if a URL is a valid ChatGPT, Gemini, or Grok shareable link
 */
function isChatGptLink(url) {
    if (!isValidUrl(url)) return false;
    
    try {
        const urlObj = new URL(url);
        const hostname = urlObj.hostname;
        
        // Check if it's a supported AI chat domain
        const validDomains = [
            'chat.openai.com',
            'chatgpt.com',
            'openai.com',
            'gemini.google.com',
            'share.gemini.google',
            'grok.com'
        ];
        
        const isValidDomain = validDomains.some(domain =>
            hostname === domain || hostname.endsWith(`.${domain}`)
        );
        
        if (!isValidDomain) return false;
        
        const isGeminiShare = (hostname === 'gemini.google.com' || hostname === 'share.gemini.google') &&
             urlObj.pathname !== '/';
        const isGrokShare = (hostname === 'grok.com' || hostname.endsWith('.grok.com')) &&
             (urlObj.pathname.includes('/share/') || urlObj.pathname.includes('/c/') || urlObj.pathname !== '/');

         return isGeminiShare ||
             isGrokShare ||
             url.includes('/share/') ||
               url.includes('/c/') || 
               url.includes('/chat/');
    } catch (_) {
        return false;
    }
}

/**
 * Validate PDF name
 */
function isValidPdfName(name) {
    if (!name || name.trim().length === 0) return false;
    if (name.length > 200) return false;
    
    // Check for invalid characters
    const invalidChars = /[<>:"/\\|?*]/g;
    return !invalidChars.test(name);
}

/**
 * Sanitize a string for use as a filename
 */
function sanitizeFileName(name) {
    return name
        .replace(/[<>:"/\\|?*]/g, '')
        .replace(/\s+/g, '_')
        .trim()
        .substring(0, 200);
}

/**
 * Validate JSON input
 */
function isValidJson(string) {
    try {
        JSON.parse(string);
        return true;
    } catch (_) {
        return false;
    }
}

/**
 * Validate email (for contact forms)
 */
function isValidEmail(email) {
    const emailRegex = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;
    return emailRegex.test(email);
}

/**
 * Validate phone number
 */
function isValidPhone(phone) {
    const phoneRegex = /^[\+]?[(]?[0-9]{3}[)]?[-\s\.]?[0-9]{3}[-\s\.]?[0-9]{4,6}$/;
    return phoneRegex.test(phone);
}

/**
 * Check if a string is empty or only whitespace
 */
function isEmptyOrWhitespace(str) {
    return !str || str.trim().length === 0;
}

/**
 * Validate file size (in bytes)
 */
function isValidFileSize(bytes, maxBytes = 10 * 1024 * 1024) {
    return bytes <= maxBytes;
}

/**
 * Validate file type against allowed extensions
 */
function isValidFileType(fileName, allowedExtensions) {
    const extension = fileName.split('.').pop().toLowerCase();
    return allowedExtensions.includes(extension);
}

// Export for use in other files
if (typeof module !== 'undefined' && module.exports) {
    module.exports = {
        isValidUrl,
        isChatGptLink,
        isValidPdfName,
        sanitizeFileName,
        isValidJson,
        isValidEmail,
        isValidPhone,
        isEmptyOrWhitespace,
        isValidFileSize,
        isValidFileType
    };
}