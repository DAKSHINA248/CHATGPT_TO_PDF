// ========================================
// API Client
// ========================================

class ApiClient {
    constructor(baseUrl = API_BASE_URL) {
        this.baseUrl = baseUrl;
        this.headers = {
            'Content-Type': 'application/json',
            'Accept': 'application/json'
        };
    }

    /**
     * Make a GET request
     */
    async get(endpoint, params = {}) {
        const url = new URL(endpoint, this.baseUrl);
        Object.keys(params).forEach(key => {
            if (params[key] !== undefined && params[key] !== null) {
                url.searchParams.append(key, params[key]);
            }
        });
        
        const response = await fetch(url.toString(), {
            method: 'GET',
            headers: this.headers
        });
        
        return this.handleResponse(response);
    }

    /**
     * Make a POST request
     */
    async post(endpoint, data = {}) {
        const response = await fetch(endpoint, {
            method: 'POST',
            headers: this.headers,
            body: JSON.stringify(data)
        });
        
        return this.handleResponse(response);
    }

    /**
     * Make a PUT request
     */
    async put(endpoint, data = {}) {
        const response = await fetch(endpoint, {
            method: 'PUT',
            headers: this.headers,
            body: JSON.stringify(data)
        });
        
        return this.handleResponse(response);
    }

    /**
     * Make a PATCH request
     */
    async patch(endpoint, data = {}) {
        const response = await fetch(endpoint, {
            method: 'PATCH',
            headers: this.headers,
            body: JSON.stringify(data)
        });
        
        return this.handleResponse(response);
    }

    /**
     * Make a DELETE request
     */
    async delete(endpoint) {
        const response = await fetch(endpoint, {
            method: 'DELETE',
            headers: this.headers
        });
        
        return this.handleResponse(response);
    }

    /**
     * Handle API response
     */
    async handleResponse(response) {
        if (!response.ok) {
            let errorMessage = `HTTP error! status: ${response.status}`;
            
            try {
                const errorData = await response.json();
                if (errorData.error) {
                    errorMessage = errorData.error;
                } else if (errorData.message) {
                    errorMessage = errorData.message;
                }
            } catch (_) {
                // If response is not JSON, use status text
                errorMessage = response.statusText || errorMessage;
            }
            
            throw new Error(errorMessage);
        }
        
        // Check if response is JSON
        const contentType = response.headers.get('content-type');
        if (contentType && contentType.includes('application/json')) {
            return response.json();
        }
        
        // For non-JSON responses (like file downloads)
        return response;
    }

    /**
     * Process a chat and generate PDF
     */
    async processChat(shareableLink, pdfName, userNotes = '') {
        const endpoint = API_ENDPOINTS.PROCESS_CHAT;
        return this.post(endpoint, {
            shareableLink,
            pdfName,
            userNotes
        });
    }

    /**
     * Get conversation history
     */
    async getHistory(page = 1, pageSize = 10, search = '') {
        return this.get(API_ENDPOINTS.GET_HISTORY, {
            page,
            pageSize,
            search
        });
    }

    /**
     * Get a single conversation
     */
    async getConversation(id) {
        return this.get(API_ENDPOINTS.GET_CONVERSATION(id));
    }

    /**
     * Delete a conversation
     */
    async deleteConversation(id) {
        return this.delete(API_ENDPOINTS.DELETE_CONVERSATION(id));
    }

    /**
     * Update conversation notes
     */
    async updateNotes(id, notes) {
        return this.patch(API_ENDPOINTS.UPDATE_NOTES(id), {
            userNotes: notes
        });
    }

    /**
     * Download PDF
     */
    async downloadPdf(id) {
        const response = await fetch(API_ENDPOINTS.DOWNLOAD_PDF(id));
        if (!response.ok) {
            throw new Error('Failed to download PDF');
        }
        return response.blob();
    }

    /**
     * Get statistics
     */
    async getStats() {
        return this.get(API_ENDPOINTS.GET_STATS);
    }

    /**
     * Health check
     */
    async healthCheck() {
        return this.get(API_ENDPOINTS.HEALTH);
    }

    /**
     * Upload a file
     */
    async uploadFile(file, subDirectory = '') {
        const formData = new FormData();
        formData.append('file', file);
        
        const url = new URL(API_ENDPOINTS.FILE_UPLOAD(subDirectory));
        url.searchParams.append('subDirectory', subDirectory);
        
        const response = await fetch(url.toString(), {
            method: 'POST',
            body: formData
        });
        
        return this.handleResponse(response);
    }

    /**
     * Delete a file
     */
    async deleteFile(path) {
        return this.delete(API_ENDPOINTS.FILE_DELETE(path));
    }

    /**
     * Download a file by path
     */
    async downloadFile(path) {
        const response = await fetch(API_ENDPOINTS.FILE_DOWNLOAD(path));
        if (!response.ok) {
            throw new Error('Failed to download file');
        }
        return response.blob();
    }
}

// Create a singleton instance
const apiClient = new ApiClient();

// Export for use in other files
if (typeof module !== 'undefined' && module.exports) {
    module.exports = { ApiClient, apiClient };
}