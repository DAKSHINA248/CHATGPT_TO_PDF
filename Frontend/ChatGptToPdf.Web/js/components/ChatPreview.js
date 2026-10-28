// ========================================
// Chat Preview Component
// ========================================

class ChatPreview {
    constructor(containerId) {
        this.container = document.getElementById(containerId);
        this.messages = [];
        this.isLoading = false;
    }

    /**
     * Set messages and render
     */
    setMessages(messages) {
        this.messages = messages;
        this.render();
    }

    /**
     * Render messages
     */
    render() {
        if (!this.container) return;
        
        if (!this.messages || this.messages.length === 0) {
            this.showEmpty();
            return;
        }
        
        let html = '<div class="message-container">';
        
        this.messages.forEach((msg, index) => {
            const isUser = msg.sender === 'User' || msg.sender === 'user';
            const senderClass = isUser ? 'message-user' : 'message-assistant';
            const avatar = isUser ? '👤' : '🤖';
            const senderName = isUser ? 'You' : 'ChatGPT';
            
            html += `
                <div class="message-bubble ${senderClass}" style="animation-delay: ${index * 0.05}s">
                    <div class="message-header">
                        <div class="message-avatar">${avatar}</div>
                        <span class="message-sender">${senderName}</span>
                        <span class="message-timestamp">${this.formatTimestamp(msg.timestamp)}</span>
                    </div>
                    <div class="message-content">${this.formatContent(msg.content)}</div>
                </div>
            `;
        });
        
        html += '</div>';
        this.container.innerHTML = html;
        this.scrollToBottom();
    }

    /**
     * Show empty state
     */
    showEmpty() {
        this.container.innerHTML = `
            <div class="empty-state-content">
                <i class="fas fa-comment-dots"></i>
                <h3>No messages to display</h3>
                <p>Paste a ChatGPT shareable link to preview the conversation</p>
            </div>
        `;
    }

    /**
     * Show loading state
     */
    showLoading() {
        this.isLoading = true;
        this.container.innerHTML = `
            <div class="loading-messages">
                <div class="spinner-small"></div>
                <p>Loading messages...</p>
            </div>
        `;
    }

    /**
     * Hide loading state
     */
    hideLoading() {
        this.isLoading = false;
    }

    /**
     * Format message content
     */
    formatContent(content) {
        if (!content) return '';
        
        let formatted = content;
        
        // Code blocks
        formatted = formatted.replace(/```([\s\S]*?)```/g, '<pre><code>$1</code></pre>');
        
        // Inline code
        formatted = formatted.replace(/`([^`]+)`/g, '<code>$1</code>');
        
        // Bold
        formatted = formatted.replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>');
        
        // Italic
        formatted = formatted.replace(/\*([^*]+)\*/g, '<em>$1</em>');
        
        // Line breaks
        formatted = formatted.replace(/\n/g, '<br>');
        
        // Links
        formatted = formatted.replace(
            /https?:\/\/[^\s]+/g,
            '<a href="$&" target="_blank" rel="noopener">$&</a>'
        );
        
        return formatted;
    }

    /**
     * Format timestamp
     */
    formatTimestamp(timestamp) {
        if (!timestamp) return '';
        
        const date = new Date(timestamp);
        if (isNaN(date.getTime())) return '';
        
        const now = new Date();
        const diff = now - date;
        
        if (diff < 60000) return 'Just now';
        if (diff < 3600000) {
            const minutes = Math.floor(diff / 60000);
            return `${minutes}m ago`;
        }
        if (diff < 86400000) {
            const hours = Math.floor(diff / 3600000);
            return `${hours}h ago`;
        }
        
        return date.toLocaleTimeString('en-US', {
            hour: '2-digit',
            minute: '2-digit'
        });
    }

    /**
     * Scroll to bottom
     */
    scrollToBottom() {
        if (this.container) {
            this.container.scrollTop = this.container.scrollHeight;
        }
    }

    /**
     * Clear all messages
     */
    clear() {
        this.messages = [];
        this.showEmpty();
    }

    /**
     * Get message count
     */
    getMessageCount() {
        return this.messages.length;
    }

    /**
     * Add a single message
     */
    addMessage(message) {
        this.messages.push(message);
        this.render();
    }

    /**
     * Remove a message by index
     */
    removeMessage(index) {
        if (index >= 0 && index < this.messages.length) {
            this.messages.splice(index, 1);
            this.render();
        }
    }
}

// Export for use in other files
if (typeof module !== 'undefined' && module.exports) {
    module.exports = ChatPreview;
}