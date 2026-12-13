// ========================================
// Main Application
// ========================================

// Global state
let currentMessages = [];
let previewedLink = '';
let isProcessing = false;
let previewRenderVersion = 0;

// Conversation fetch cache keyed by share link. Fetching is shared between the
// name preloader, the Preview button and Generate PDF so that opening the page
// triggers at most one backend fetch per link.
let chatFetchCache = {};
// The most recent chat name the app put into the PDF name field. Used so that
// auto-fill only ever replaces its own previous value, never user input.
let lastAutoPdfName = '';

// Initialize on page load
document.addEventListener('DOMContentLoaded', function() {
    console.log('Chat2PDF App initialized');
    
    // Check for saved theme (dark is the house style)
    const savedTheme = localStorage.getItem('theme') || 'dark';
    document.documentElement.setAttribute('data-theme', savedTheme);
    updateThemeIcon(savedTheme);
    
    // Auto-focus on link input without yanking the page past the hero.
    document.getElementById('shareableLink').focus({ preventScroll: true });
    
    // Enter key support
    document.getElementById('shareableLink').addEventListener('keydown', function(e) {
        if (e.key === 'Enter') {
            e.preventDefault();
            previewChat();
        }
    });
    
    // Prefill the PDF name with the chat name as soon as a valid share link is
    // in the field; the name stays fully editable afterwards.
    const linkInput = document.getElementById('shareableLink');
    let preloadDebounce = null;
    linkInput.addEventListener('input', function() {
        clearTimeout(preloadDebounce);
        preloadDebounce = setTimeout(preloadChatName, 500);
    });
    linkInput.addEventListener('change', preloadChatName);
    
    // Autofilled links should not wait for interaction.
    if (linkInput.value.trim()) {
        preloadChatName();
    }
    
    document.getElementById('pdfName').addEventListener('keydown', function(e) {
        if (e.key === 'Enter') {
            e.preventDefault();
            generatePDF();
        }
    });
});

// ========================================
// Chat Name Prefill & Shared Fetch
// ========================================

/**
 * If the link field holds a valid share link, make sure the conversation is
 * being fetched in the background and its chat name lands in the PDF name field.
 */
function preloadChatName() {
    if (isProcessing) return;
    
    const link = document.getElementById('shareableLink').value.trim();
    if (!isValidUrl(link) || !isChatGptLink(link)) return;
    
    getChatData(link).catch(() => {
        // Silent: preloading is opportunistic; Preview/Generate report errors.
    });
}

/**
 * Fetch the conversation for a link exactly once, no matter who calls first
 * (preloader, Preview, or Generate PDF). On success the PDF name field is
 * prefilled with the chat name extracted from the share page.
 */
function getChatData(link) {
    if (!chatFetchCache[link]) {
        chatFetchCache[link] = fetchChatData(link)
            .then(data => {
                autoFillPdfName(data.chatName);
                return data;
            })
            .catch(error => {
                // Drop the failed entry so the next attempt refetches.
                delete chatFetchCache[link];
                throw error;
            });
    }
    return chatFetchCache[link];
}

/**
 * Put the chat name in the PDF name field — but only when the field is empty
 * or still holding a previously auto-filled name, so the user never loses what
 * they typed themselves.
 */
function autoFillPdfName(chatName) {
    if (!chatName) return;
    
    const field = document.getElementById('pdfName');
    const current = field.value.trim();
    if (current && current !== lastAutoPdfName) return; // user's own value
    
    lastAutoPdfName = sanitizePdfFileName(chatName);
    field.value = lastAutoPdfName;
}

/**
 * Make a string safe to use as a PDF filename.
 */
function sanitizePdfFileName(name) {
    return name
        .replace(/[\\/:*?"<>|\r\n]+/g, ' ')
        .replace(/\s+/g, ' ')
        .trim()
        .slice(0, 100);
}

// ========================================
// Preview Chat
// ========================================
function previewChat() {
    if (isProcessing) return;
    
    const link = document.getElementById('shareableLink').value.trim();
    
    if (!isValidUrl(link)) {
        showToast('Please enter a valid ChatGPT, Gemini, or Grok shareable link', 'error');
        document.getElementById('shareableLink').focus();
        return;
    }
    
    if (!isChatGptLink(link)) {
        showToast('Please enter a valid ChatGPT, Gemini, or Grok shareable link', 'error');
        document.getElementById('shareableLink').focus();
        return;
    }
    
    isProcessing = true;
    showLoading('Fetching chat data...');
    
    // Get chat data from the link (reuses the preloader's fetch when one is
    // already in flight or finished for this link).
    getChatData(link)
        .then(async data => {
            const messages = data.messages;
            if (!messages || messages.length === 0) {
                throw new Error('No messages found in this chat');
            }
            
            currentMessages = messages;
            previewedLink = link;
            const rendered = await renderChatPreview(messages);
            if (!rendered) {
                hideLoading();
                isProcessing = false;
                return;
            }
            hideLoading();
            showToast(`Loaded ${messages.length} messages`, 'success');
            isProcessing = false;
        })
        .catch(error => {
            console.error('Preview error:', error);
            hideLoading();
            showToast(error.message || 'Failed to fetch chat data. Please check the link and try again.', 'error');
            isProcessing = false;
        });
}

// ========================================
// Generate PDF
// ========================================
async function generatePDF() {
    if (isProcessing) return;
    
    const link = document.getElementById('shareableLink').value.trim();
    let pdfName = document.getElementById('pdfName').value.trim();
    
    if (!isValidUrl(link)) {
        showToast('Please enter a valid ChatGPT, Gemini, or Grok shareable link', 'error');
        document.getElementById('shareableLink').focus();
        return;
    }
    
    if (!isChatGptLink(link)) {
        showToast('Please enter a valid ChatGPT, Gemini, or Grok shareable link', 'error');
        document.getElementById('shareableLink').focus();
        return;
    }
    
    if (!pdfName) {
        // Auto-generate name from date
        const isGemini = link.includes('gemini.google.com') || link.includes('share.gemini.google');
        const isGrok = link.includes('grok.com');
        const prefix = isGemini ? 'Gemini_Conversation_' : isGrok ? 'Grok_Conversation_' : 'ChatGPT_Conversation_';
        const now = new Date();
        pdfName = `${prefix}${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`;
        document.getElementById('pdfName').value = pdfName;
    }
    
    isProcessing = true;
    setProcessingState(true);
    showLoading('Processing chat and generating PDF...', false);
    updateProgress(25, 'Fetching conversation...');
    
    let messagesForPdf = link === previewedLink ? currentMessages : [];

    // Reuse the conversation already fetched for the chat-name prefill, so PDF
    // generation is a single backend fetch even without pressing Preview first.
    const pendingData = chatFetchCache[link];
    if (pendingData && messagesForPdf.length === 0) {
        try {
            const data = await pendingData;
            if (data && data.messages) {
                messagesForPdf = data.messages;
            }
        } catch (_) {
            // Ignore: generation will fall back to fetching on the backend.
        }
    }

    generatePdfViaApi(link, pdfName, messagesForPdf)
        .then(result => {
            updateProgress(90, 'Downloading PDF...');
            
            if (result.pdfBlob) {
                // Download the PDF immediately as the requested file name.
                downloadFile(result.pdfBlob, `${pdfName}.pdf`);
            } else {
                // The fallback path already sent the browser to the backend's
                // download URL, which downloads the file via its own headers.
            }
            
            updateProgress(100, 'Complete!');
            hideLoading();
            showToast('PDF generated and downloaded successfully!', 'success');
            isProcessing = false;
            setProcessingState(false);
            
        })
        .catch(error => {
            console.error('PDF generation error:', error);
            hideLoading();
            showToast(error.message || 'Failed to generate PDF. Please try again.', 'error');
            isProcessing = false;
            setProcessingState(false);
        });
}

// ========================================
// API Functions
// ========================================
async function fetchChatData(link) {
    try {
        const response = await fetch(API_ENDPOINTS.PREVIEW_CHAT, {
            method: 'POST',
            headers: {
                'Content-Type': 'application/json',
            },
            body: JSON.stringify({
                shareableLink: link,
                pdfName: 'preview',
                userNotes: ''
            })
        });

        if (!response.ok) {
            const error = await response.json().catch(() => ({}));
            throw new Error(error.error || `HTTP error! status: ${response.status}`);
        }

        const result = await response.json();
        return {
            messages: result.data || [],
            chatName: result.chatName || ''
        };
    } catch (error) {
        console.error('Fetch error:', error);
        throw error;
    }
}

async function generatePdfViaApi(link, pdfName, messages = []) {
    try {
        updateProgress(50, 'Converting conversation to PDF...');
        
        // Call your backend API
        const response = await fetch(API_ENDPOINTS.PROCESS_CHAT, {
            method: 'POST',
            headers: {
                'Content-Type': 'application/json',
            },
            body: JSON.stringify({
                shareableLink: link,
                pdfName: pdfName,
                userNotes: '',
                messages: messages.map(message => ({
                    sender: message.sender,
                    content: message.content,
                    timestamp: message.timestamp
                }))
            })
        });
        
        if (!response.ok) {
            const error = await response.json().catch(() => ({}));
            throw new Error(error.error || error.details || 'Failed to generate PDF');
        }
        
        const result = await response.json();
        updateProgress(75, 'Downloading generated PDF...');
        
        const conversationId = result.data && result.data.conversationId;
        const fallbackUrl = (result.data && result.data.downloadUrl) ||
            (conversationId != null ? API_ENDPOINTS.DOWNLOAD_PDF(conversationId) : '');
        
        // Primary: fetch the PDF as a blob so the browser saves it under the
        // requested file name.
        try {
            const pdfResponse = await fetch(API_ENDPOINTS.DOWNLOAD_PDF(conversationId));
            if (!pdfResponse.ok) {
                throw new Error(`HTTP status ${pdfResponse.status}`);
            }
            
            const contentType = pdfResponse.headers.get('content-type') || '';
            if (!contentType.includes('pdf')) {
                throw new Error('Server returned a non-PDF response');
            }
            
            const pdfBlob = await pdfResponse.blob();
            return { pdfBlob, fallbackUrl };
        } catch (downloadError) {
            console.error('Blob download failed, falling back to direct download:', downloadError);
            
            // Fallback: send the browser straight to the backend's download URL.
            // The endpoint responds with Content-Disposition: attachment, so the
            // file downloads immediately even across origins. Used whenever the
            // blob path fails (network, CORS proxy, or non-PDF response).
            if (fallbackUrl) {
                window.location.href = fallbackUrl;
                return { pdfBlob: null, fallbackUrl };
            }
            
            throw new Error('Failed to download PDF');
        }
    } catch (error) {
        console.error('API error:', error);
        throw error;
    }
}

// ========================================
// UI Functions
// ========================================
function showLoading(message, hidePreview = true) {
    document.getElementById('emptyState').style.display = 'none';
    if (hidePreview) {
        document.getElementById('chatPreview').style.display = 'none';
    }
    document.getElementById('loadingState').style.display = 'block';
    document.getElementById('loadingStatus').textContent = message;
    document.getElementById('progressFill').style.width = '0%';
    document.getElementById('progressText').textContent = '0%';
}

function setProcessingState(processing) {
    document.getElementById('previewBtn').disabled = processing;
    document.getElementById('generateBtn').disabled = processing;
    document.getElementById('shareableLink').readOnly = processing;
    document.getElementById('pdfName').readOnly = processing;
}

function hideLoading() {
    document.getElementById('loadingState').style.display = 'none';
}

function updateProgress(percentage, message) {
    document.getElementById('progressFill').style.width = percentage + '%';
    document.getElementById('progressText').textContent = percentage + '%';
    if (message) {
        document.getElementById('loadingStatus').textContent = message;
    }
}

async function renderChatPreview(messages) {
    const container = document.getElementById('chatPreview');
    const previewContainer = document.getElementById('chatPreviewContent');
    const renderVersion = ++previewRenderVersion;
    const batchSize = 8;
    
    container.style.display = 'block';
    document.getElementById('emptyState').style.display = 'none';
    
    // Update message count
    document.getElementById('messageCount').textContent = `${messages.length} messages`;
    
    const isGemini = previewedLink && (previewedLink.includes('gemini.google.com') || previewedLink.includes('share.gemini.google'));
    const isGrok = previewedLink && previewedLink.includes('grok.com');
    previewContainer.innerHTML = '<div class="message-container"></div>';
    const messageContainer = previewContainer.firstElementChild;

    for (let start = 0; start < messages.length; start += batchSize) {
        if (renderVersion !== previewRenderVersion) return false;

        const batchEnd = Math.min(start + batchSize, messages.length);
        let html = '';
        for (let index = start; index < batchEnd; index++) {
            const msg = messages[index];
            const isUser = msg.sender === 'User' || msg.sender === 'user';
            const senderClass = isUser ? 'message-user' : 'message-assistant';
            const avatar = isUser ? '👤' : (isGemini ? '✦' : (isGrok ? '✕' : '🤖'));
            const senderName = isUser ? 'You' : (isGemini ? 'Gemini' : (isGrok ? 'Grok' : 'ChatGPT'));

            html += `
                <div class="message-bubble ${senderClass}">
                    <div class="message-header">
                        <div class="message-avatar">${avatar}</div>
                        <span class="message-sender">${senderName}</span>
                        <span class="message-timestamp">${formatTimestamp(msg.timestamp)}</span>
                    </div>
                    <div class="message-content">${formatMessageContent(msg.content)}</div>
                </div>
            `;
        }
        messageContainer.insertAdjacentHTML('beforeend', html);

        if (batchEnd < messages.length) {
            await new Promise(resolve => setTimeout(resolve, 0));
        }
    }
    
    // Scroll to bottom
    container.scrollTop = container.scrollHeight;
    return renderVersion === previewRenderVersion;
}

function clearPreview() {
    previewRenderVersion++;
    document.getElementById('chatPreview').style.display = 'none';
    document.getElementById('emptyState').style.display = 'block';
    currentMessages = [];
    previewedLink = '';
}

// ========================================
// Toast Notification
// ========================================
function showToast(message, type = 'info') {
    const toast = document.getElementById('toast');
    const toastMessage = toast.querySelector('.toast-message');
    const toastIcon = toast.querySelector('.toast-icon');
    
    toast.className = 'toast';
    toast.classList.add(`toast-${type}`);
    toastMessage.textContent = message;
    
    // Set icon
    const icons = {
        success: 'fas fa-check-circle',
        error: 'fas fa-exclamation-circle',
        info: 'fas fa-info-circle'
    };
    toastIcon.className = `toast-icon ${icons[type] || icons.info}`;
    
    toast.style.display = 'flex';
    
    // Auto hide after 5 seconds
    clearTimeout(window.toastTimeout);
    window.toastTimeout = setTimeout(() => {
        hideToast();
    }, 5000);
}

function hideToast() {
    document.getElementById('toast').style.display = 'none';
}

// ========================================
// Theme Toggle
// ========================================
function toggleTheme() {
    const currentTheme = document.documentElement.getAttribute('data-theme');
    const newTheme = currentTheme === 'dark' ? 'light' : 'dark';
    
    document.documentElement.setAttribute('data-theme', newTheme);
    localStorage.setItem('theme', newTheme);
    updateThemeIcon(newTheme);
}

function updateThemeIcon(theme) {
    const icon = document.querySelector('.theme-toggle i');
    if (icon) {
        icon.className = theme === 'dark' ? 'fas fa-sun' : 'fas fa-moon';
    }
}

// ========================================
// Expose functions to global scope
// ========================================
window.previewChat = previewChat;
window.generatePDF = generatePDF;
window.clearPreview = clearPreview;
window.toggleTheme = toggleTheme;
window.hideToast = hideToast;