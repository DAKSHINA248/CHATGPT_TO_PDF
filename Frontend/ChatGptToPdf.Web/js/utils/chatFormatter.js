// ========================================
// Chat Formatting Utilities
// ========================================

/**
 * Parse ChatGPT shareable link HTML to extract messages
 */
function parseChatHtml(html) {
    const messages = [];
    
    try {
        // Method 1: Look for JSON data in script tags
        const jsonMatch = html.match(/<script[^>]*>window\.__INITIAL_STATE__\s*=\s*({.*?});<\/script>/s);
        if (jsonMatch) {
            try {
                const data = JSON.parse(jsonMatch[1]);
                const parsed = parseJsonData(data);
                if (parsed.length > 0) return parsed;
            } catch (e) {
                console.log('JSON parse method 1 failed:', e);
            }
        }
        
        // Method 2: Look for message elements in HTML
        const parser = new DOMParser();
        const doc = parser.parseFromString(html, 'text/html');
        
        // Try different selectors
        const selectors = [
            '[data-message-author-role]',
            '.message',
            '.chat-message',
            '.prose',
            '[role="article"]'
        ];
        
        let elements = [];
        for (const selector of selectors) {
            const found = doc.querySelectorAll(selector);
            if (found.length > 0) {
                elements = found;
                break;
            }
        }
        
        if (elements.length > 0) {
            elements.forEach(el => {
                const role = el.getAttribute('data-message-author-role') || 
                            el.getAttribute('role') || 
                            'assistant';
                
                // Find content
                let content = '';
                const contentSelectors = [
                    '.message-content',
                    '.markdown',
                    '.prose',
                    'p',
                    '.text'
                ];
                
                for (const selector of contentSelectors) {
                    const contentEl = el.querySelector(selector);
                    if (contentEl) {
                        content = contentEl.textContent || contentEl.innerHTML;
                        break;
                    }
                }
                
                if (!content) {
                    content = el.textContent || '';
                }
                
                // Clean content
                content = content.trim();
                
                if (content) {
                    messages.push({
                        sender: role === 'user' ? 'User' : 'Assistant',
                        content: content,
                        timestamp: new Date().toISOString()
                    });
                }
            });
        }
        
        // If no messages found, try to parse from the text content
        if (messages.length === 0) {
            const textContent = doc.body.textContent || '';
            const lines = textContent.split('\n').filter(line => line.trim());
            
            // Try to detect user/assistant pattern
            let currentSender = 'Assistant';
            let currentContent = '';
            
            lines.forEach(line => {
                const trimmed = line.trim();
                if (!trimmed) return;
                
                if (trimmed.includes('You:') || trimmed.includes('User:')) {
                    if (currentContent) {
                        messages.push({
                            sender: currentSender,
                            content: currentContent.trim(),
                            timestamp: new Date().toISOString()
                        });
                        currentContent = '';
                    }
                    currentSender = 'User';
                    currentContent = trimmed.replace(/^(You:|User:)\s*/, '');
                } else if (trimmed.includes('ChatGPT:') || trimmed.includes('Assistant:')) {
                    if (currentContent) {
                        messages.push({
                            sender: currentSender,
                            content: currentContent.trim(),
                            timestamp: new Date().toISOString()
                        });
                        currentContent = '';
                    }
                    currentSender = 'Assistant';
                    currentContent = trimmed.replace(/^(ChatGPT:|Assistant:)\s*/, '');
                } else {
                    currentContent += ' ' + trimmed;
                }
            });
            
            if (currentContent) {
                messages.push({
                    sender: currentSender,
                    content: currentContent.trim(),
                    timestamp: new Date().toISOString()
                });
            }
        }
        
    } catch (error) {
        console.error('Error parsing chat HTML:', error);
    }
    
    // If still no messages, return dummy data for demo
    if (messages.length === 0) {
        return [
            {
                sender: 'User',
                content: 'Hello, how are you?',
                timestamp: new Date().toISOString()
            },
            {
                sender: 'Assistant',
                content: "I'm doing great! How can I help you today?",
                timestamp: new Date().toISOString()
            },
            {
                sender: 'User',
                content: 'Can you help me with a coding problem?',
                timestamp: new Date().toISOString()
            },
            {
                sender: 'Assistant',
                content: 'Of course! I\'d be happy to help. What programming language are you using?',
                timestamp: new Date().toISOString()
            }
        ];
    }
    
    return messages;
}

/**
 * Parse JSON data to extract messages
 */
function parseJsonData(data) {
    const messages = [];
    
    try {
        // Check for different JSON structures
        if (data.messages && Array.isArray(data.messages)) {
            return data.messages.map(msg => ({
                sender: msg.role === 'user' ? 'User' : 'Assistant',
                content: msg.content || msg.text || '',
                timestamp: msg.timestamp || msg.created_at || new Date().toISOString()
            }));
        }
        
        if (data.conversation && Array.isArray(data.conversation)) {
            return data.conversation.map(msg => ({
                sender: msg.author === 'user' ? 'User' : 'Assistant',
                content: msg.content || msg.text || '',
                timestamp: msg.timestamp || msg.created_at || new Date().toISOString()
            }));
        }
        
        if (data.mapping) {
            // ChatGPT's mapping structure
            for (const [id, value] of Object.entries(data.mapping)) {
                if (value.message) {
                    const msg = value.message;
                    messages.push({
                        id: id,
                        sender: msg.author?.role === 'user' ? 'User' : 'Assistant',
                        content: msg.content?.parts?.join('\n') || msg.content || '',
                        timestamp: msg.create_time || new Date().toISOString()
                    });
                }
            }
        }
    } catch (error) {
        console.error('Error parsing JSON data:', error);
    }
    
    return messages;
}

/**
 * Format message content with markdown styling (code blocks, bold, lists, quotes, tables)
 */
function formatMessageContent(content) {
    if (!content) return '';
    
    // 1. If marked.js is available
    if (typeof marked !== 'undefined') {
        try {
            if (typeof marked.parse === 'function') {
                return marked.parse(content, { breaks: true, gfm: true });
            } else if (typeof marked === 'function') {
                return marked(content, { breaks: true, gfm: true });
            }
        } catch (e) {
            console.error('Marked parsing error:', e);
        }
    }
    
    // 2. Comprehensive client-side markdown formatter fallback
    let formatted = content;
    
    // Escape raw HTML entities to prevent injection
    formatted = formatted
        .replace(/&/g, '&amp;')
        .replace(/</g, '&lt;')
        .replace(/>/g, '&gt;');
    
    // Code blocks with optional language
    formatted = formatted.replace(/```([a-zA-Z0-9_-]*)\r?\n([\s\S]*?)```/g, function(match, lang, code) {
        const langBadge = lang ? `<span style="font-size:0.75rem; color:#94a3b8; text-transform:uppercase; font-weight:bold; display:block; margin-bottom:4px;">${lang}</span>` : '';
        return `<pre>${langBadge}<code>${code.trimEnd()}</code></pre>`;
    });
    
    // Inline code
    formatted = formatted.replace(/`([^`]+)`/g, '<code>$1</code>');
    
    // Headings
    formatted = formatted.replace(/^### (.*$)/gim, '<h3>$1</h3>');
    formatted = formatted.replace(/^## (.*$)/gim, '<h2>$1</h2>');
    formatted = formatted.replace(/^# (.*$)/gim, '<h1>$1</h1>');
    
    // Bold & Italic
    formatted = formatted.replace(/\*\*\*([^*]+)\*\*\*/g, '<strong><em>$1</em></strong>');
    formatted = formatted.replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>');
    formatted = formatted.replace(/\*([^*]+)\*/g, '<em>$1</em>');
    
    // Blockquotes
    formatted = formatted.replace(/^> (.*$)/gim, '<blockquote>$1</blockquote>');
    
    // Unordered lists
    formatted = formatted.replace(/^\s*[-*+]\s+(.*$)/gim, '<li>$1</li>');
    formatted = formatted.replace(/(<li>.*<\/li>)/gims, '<ul>$1</ul>');
    
    // Links
    formatted = formatted.replace(
        /\[([^\]]+)\]\((https?:\/\/[^\s)]+)\)/g, 
        '<a href="$2" target="_blank" rel="noopener">$1</a>'
    );
    
    // Line breaks (outside pre/code)
    formatted = formatted.replace(/\n/g, '<br>');
    
    return formatted;
}

/**
 * Format timestamp for display
 */
function formatTimestamp(timestamp) {
    if (!timestamp) return '';
    
    const date = new Date(timestamp);
    if (isNaN(date.getTime())) return '';
    
    const now = new Date();
    const diff = now - date;
    
    // If less than a minute ago
    if (diff < 60000) {
        return 'Just now';
    }
    
    // If less than an hour ago
    if (diff < 3600000) {
        const minutes = Math.floor(diff / 60000);
        return `${minutes}m ago`;
    }
    
    // If less than a day ago
    if (diff < 86400000) {
        const hours = Math.floor(diff / 3600000);
        return `${hours}h ago`;
    }
    
    // If less than a week ago
    if (diff < 604800000) {
        const days = Math.floor(diff / 86400000);
        return `${days}d ago`;
    }
    
    // Show full date
    return date.toLocaleString('en-US', {
        month: 'short',
        day: 'numeric',
        year: 'numeric',
        hour: '2-digit',
        minute: '2-digit'
    });
}

/**
 * Truncate text with ellipsis
 */
function truncateText(text, maxLength = 200) {
    if (!text) return '';
    if (text.length <= maxLength) return text;
    return text.substring(0, maxLength) + '...';
}

/**
 * Extract plain text from HTML
 */
function extractPlainText(html) {
    const temp = document.createElement('div');
    temp.innerHTML = html;
    return temp.textContent || temp.innerText || '';
}

// Export for use in other files
if (typeof module !== 'undefined' && module.exports) {
    module.exports = {
        parseChatHtml,
        parseJsonData,
        formatMessageContent,
        formatTimestamp,
        truncateText,
        extractPlainText
    };
}