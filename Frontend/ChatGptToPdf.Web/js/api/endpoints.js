// ========================================
// API Endpoints Configuration
// ========================================

// Get base URL from environment or default
const API_BASE_URL = window.API_BASE_URL || 'http://localhost:5195';

const API_ENDPOINTS = {
    // Chat endpoints
    PREVIEW_CHAT: `${API_BASE_URL}/api/chat/preview`,
    PROCESS_CHAT: `${API_BASE_URL}/api/chat/process`,
    GET_HISTORY: `${API_BASE_URL}/api/chat/history`,
    GET_CONVERSATION: (id) => `${API_BASE_URL}/api/chat/history/${id}`,
    DELETE_CONVERSATION: (id) => `${API_BASE_URL}/api/chat/history/${id}`,
    UPDATE_NOTES: (id) => `${API_BASE_URL}/api/chat/history/${id}`,
    DOWNLOAD_PDF: (id) => `${API_BASE_URL}/api/chat/download/${id}`,
    GET_STATS: `${API_BASE_URL}/api/chat/stats`,
    TEST: `${API_BASE_URL}/api/chat/test`,
    
    // Health endpoints
    HEALTH: `${API_BASE_URL}/api/health`,
    HEALTH_DETAILED: `${API_BASE_URL}/api/health/detailed`,
    
    // File endpoints
    FILE_DOWNLOAD: (path) => `${API_BASE_URL}/api/file/download?path=${encodeURIComponent(path)}`,
    FILE_UPLOAD: (subDirectory = '') => `${API_BASE_URL}/api/file/upload?subDirectory=${encodeURIComponent(subDirectory)}`,
    FILE_DELETE: (path) => `${API_BASE_URL}/api/file/delete?path=${encodeURIComponent(path)}`
};

// Export for use in other files
if (typeof module !== 'undefined' && module.exports) {
    module.exports = API_ENDPOINTS;
}