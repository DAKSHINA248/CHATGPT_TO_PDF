// ========================================
// PDF Generator Component
// ========================================

class PdfGenerator {
    constructor() {
        this.isGenerating = false;
        this.onProgress = null;
        this.onComplete = null;
        this.onError = null;
    }

    /**
     * Generate PDF from messages
     */
    async generate(messages, options = {}) {
        if (this.isGenerating) {
            throw new Error('Already generating PDF');
        }
        
        this.isGenerating = true;
        
        try {
            this.updateProgress(0, 'Starting...');
            
            // Validate input
            if (!messages || messages.length === 0) {
                throw new Error('No messages to generate PDF');
            }
            
            const pdfName = options.pdfName || `ChatGPT_Conversation_${this.getDateString()}`;
            
            this.updateProgress(20, 'Processing messages...');
            
            // Format messages for PDF
            const formattedMessages = this.formatMessages(messages);
            
            this.updateProgress(40, 'Generating PDF...');
            
            // Here you would call your backend API
            // For now, we'll simulate the generation
            const pdfData = await this.generatePdfApi(formattedMessages, pdfName);
            
            this.updateProgress(80, 'Finalizing...');
            
            // Trigger download
            this.downloadPdf(pdfData, pdfName);
            
            this.updateProgress(100, 'Complete!');
            
            if (this.onComplete) {
                this.onComplete(pdfData, pdfName);
            }
            
            this.isGenerating = false;
            return pdfData;
            
        } catch (error) {
            console.error('PDF generation error:', error);
            if (this.onError) {
                this.onError(error);
            }
            this.isGenerating = false;
            throw error;
        }
    }

    /**
     * Format messages for PDF
     */
    formatMessages(messages) {
        return messages.map((msg, index) => {
            const isUser = msg.sender === 'User' || msg.sender === 'user';
            return {
                id: index,
                sender: isUser ? 'User' : 'Assistant',
                content: msg.content || '',
                timestamp: msg.timestamp || new Date().toISOString(),
                order: index
            };
        });
    }

    /**
     * Call backend API to generate PDF
     */
    async generatePdfApi(messages, pdfName) {
        // This should call your backend API
        // For now, we'll simulate with a delay
        await this.delay(2000);
        
        // Simulate PDF data (in production, this would be actual PDF bytes)
        const pdfData = new Blob(
            [`PDF generated for: ${pdfName}\nMessages: ${messages.length}`],
            { type: 'application/pdf' }
        );
        
        return pdfData;
    }

    /**
     * Download PDF
     */
    downloadPdf(pdfData, filename) {
        const url = URL.createObjectURL(pdfData);
        const link = document.createElement('a');
        link.href = url;
        link.download = `${filename}.pdf`;
        document.body.appendChild(link);
        link.click();
        document.body.removeChild(link);
        setTimeout(() => URL.revokeObjectURL(url), 1000);
    }

    /**
     * Update progress
     */
    updateProgress(percent, status) {
        if (this.onProgress) {
            this.onProgress(percent, status);
        }
    }

    /**
     * Get date string for filename
     */
    getDateString() {
        const now = new Date();
        return `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`;
    }

    /**
     * Delay helper
     */
    delay(ms) {
        return new Promise(resolve => setTimeout(resolve, ms));
    }

    /**
     * Set progress callback
     */
    setProgressCallback(callback) {
        this.onProgress = callback;
    }

    /**
     * Set complete callback
     */
    setCompleteCallback(callback) {
        this.onComplete = callback;
    }

    /**
     * Set error callback
     */
    setErrorCallback(callback) {
        this.onError = callback;
    }

    /**
     * Check if currently generating
     */
    isGeneratingPdf() {
        return this.isGenerating;
    }

    /**
     * Cancel generation
     */
    cancel() {
        this.isGenerating = false;
    }
}

// Export for use in other files
if (typeof module !== 'undefined' && module.exports) {
    module.exports = PdfGenerator;
}