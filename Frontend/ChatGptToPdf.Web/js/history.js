// ========================================
// History Page Logic
// ========================================

let currentPage = 1;
let totalPages = 1;
let pageSize = 10;
let searchQuery = '';

// Initialize on page load
document.addEventListener('DOMContentLoaded', function() {
    console.log('History page initialized');
    
    // Check for saved theme
    const savedTheme = localStorage.getItem('theme') || 'light';
    document.documentElement.setAttribute('data-theme', savedTheme);
    updateThemeIcon(savedTheme);
    
    // Load history
    loadHistory();
});

// ========================================
// Load History
// ========================================
function loadHistory(page = 1) {
    currentPage = page;
    
    showLoading(true);
    
    const url = `${API_ENDPOINTS.GET_HISTORY}?page=${page}&pageSize=${pageSize}&search=${encodeURIComponent(searchQuery)}`;
    
    fetch(url)
        .then(response => {
            if (!response.ok) {
                throw new Error('Failed to fetch history');
            }
            return response.json();
        })
        .then(data => {
            if (data.success) {
                renderHistory(data.data);
                renderPagination(data.pagination);
                updateStats(data.pagination);
                showLoading(false);
            } else {
                throw new Error(data.error || 'Failed to load history');
            }
        })
        .catch(error => {
            console.error('History error:', error);
            showLoading(false);
            showToast('Failed to load history', 'error');
        });
}

// ========================================
// Render History Items
// ========================================
function renderHistory(items) {
    const container = document.getElementById('historyList');
    const emptyState = document.getElementById('emptyHistory');
    const loadingState = document.getElementById('loadingHistory');
    
    if (!items || items.length === 0) {
        container.innerHTML = '';
        emptyState.style.display = 'block';
        loadingState.style.display = 'none';
        document.getElementById('totalCount').textContent = '0 conversations';
        return;
    }
    
    emptyState.style.display = 'none';
    loadingState.style.display = 'none';
    document.getElementById('totalCount').textContent = `${items.length} conversations`;
    
    // Keep each item's PDF name so the download uses the name the user gave it.
    window.__historyPdfNames = window.__historyPdfNames || {};
    
    let html = '';
    
    items.forEach((item, index) => {
        window.__historyPdfNames[item.id] = item.pdfName;
        const date = new Date(item.createdAt);
        const formattedDate = date.toLocaleDateString('en-US', { 
            month: 'short', 
            day: 'numeric', 
            year: 'numeric' 
        });
        const formattedTime = date.toLocaleTimeString('en-US', { 
            hour: '2-digit', 
            minute: '2-digit' 
        });
        const sizeMB = item.fileSize ? (item.fileSize / (1024 * 1024)).toFixed(2) : '0.00';
        
        html += `
            <div class="history-item" onclick="viewConversation(${item.id})" style="animation-delay: ${index * 0.05}s">
                <div class="history-item-info">
                    <div class="history-item-name">
                        <i class="fas fa-file-pdf pdf-icon"></i>
                        ${escapeHtml(item.pdfName)}
                    </div>
                    <div class="history-item-meta">
                        <span>
                            <i class="fas fa-calendar"></i>
                            ${formattedDate} at ${formattedTime}
                        </span>
                        <span>
                            <i class="fas fa-comments"></i>
                            ${item.totalMessages} messages
                        </span>
                        <span>
                            <i class="fas fa-weight-hanging"></i>
                            ${sizeMB} MB
                        </span>
                        ${item.userNotes ? `<span><i class="fas fa-sticky-note"></i> ${escapeHtml(item.userNotes)}</span>` : ''}
                    </div>
                </div>
                <div class="history-item-actions" onclick="event.stopPropagation();">
                    <button onclick="downloadPdf(${item.id})" class="btn btn-primary" title="Download PDF">
                        <i class="fas fa-download"></i>
                    </button>
                    <button onclick="viewConversation(${item.id})" class="btn btn-secondary" title="View Details">
                        <i class="fas fa-eye"></i>
                    </button>
                    <button onclick="deleteConversation(${item.id})" class="btn btn-danger" title="Delete">
                        <i class="fas fa-trash"></i>
                    </button>
                </div>
            </div>
        `;
    });
    
    container.innerHTML = html;
}

// ========================================
// Render Pagination
// ========================================
function renderPagination(pagination) {
    const container = document.getElementById('pagination');
    
    if (!pagination || pagination.totalPages <= 1) {
        container.innerHTML = '';
        return;
    }
    
    let html = '';
    
    // Previous button
    html += `
        <button onclick="loadHistory(${pagination.currentPage - 1})" 
                ${pagination.currentPage <= 1 ? 'disabled' : ''}>
            <i class="fas fa-chevron-left"></i>
        </button>
    `;
    
    // Page numbers
    const pages = getPageRange(pagination.currentPage, pagination.totalPages);
    pages.forEach(page => {
        const isActive = page === pagination.currentPage;
        html += `
            <button onclick="loadHistory(${page})" 
                    class="${isActive ? 'active' : ''}">
                ${page}
            </button>
        `;
    });
    
    // Next button
    html += `
        <button onclick="loadHistory(${pagination.currentPage + 1})" 
                ${pagination.currentPage >= pagination.totalPages ? 'disabled' : ''}>
            <i class="fas fa-chevron-right"></i>
        </button>
    `;
    
    // Page info
    html += `
        <span class="page-info">
            Page ${pagination.currentPage} of ${pagination.totalPages}
        </span>
    `;
    
    container.innerHTML = html;
}

// ========================================
// Update Stats
// ========================================
function updateStats(pagination) {
    // Get stats from API
    fetch(API_ENDPOINTS.GET_STATS)
        .then(response => response.json())
        .then(data => {
            if (data.success) {
                document.getElementById('statTotal').textContent = data.data.totalConversations || 0;
                document.getElementById('statMessages').textContent = data.data.totalMessages || 0;
                document.getElementById('statWeek').textContent = data.data.recentConversations || 0;
                document.getElementById('statStorage').textContent = `${data.data.totalSizeMB || 0} MB`;
            }
        })
        .catch(error => {
            console.error('Stats error:', error);
        });
}

// ========================================
// Actions
// ========================================
function viewConversation(id) {
    window.location.href = `view.html?id=${id}`;
}

function downloadPdf(id) {
    showToast('Downloading PDF...', 'info');
    
    fetch(API_ENDPOINTS.DOWNLOAD_PDF(id))
        .then(response => {
            if (!response.ok) {
                throw new Error('Failed to download PDF');
            }
            return response.blob();
        })
        .then(blob => {
            const storedName = (window.__historyPdfNames && window.__historyPdfNames[id]) || `conversation_${id}`;
            const link = document.createElement('a');
            link.href = URL.createObjectURL(blob);
            link.download = `${storedName}.pdf`;
            document.body.appendChild(link);
            link.click();
            document.body.removeChild(link);
            URL.revokeObjectURL(link.href);
            
            showToast('PDF downloaded successfully!', 'success');
        })
        .catch(error => {
            console.error('Download error:', error);
            showToast('Failed to download PDF', 'error');
        });
}

function deleteConversation(id) {
    if (!confirm('Are you sure you want to delete this conversation?')) {
        return;
    }
    
    fetch(API_ENDPOINTS.DELETE_CONVERSATION(id), {
        method: 'DELETE'
    })
    .then(response => {
        if (!response.ok) {
            throw new Error('Failed to delete');
        }
        showToast('Conversation deleted successfully', 'success');
        loadHistory(currentPage);
    })
    .catch(error => {
        console.error('Delete error:', error);
        showToast('Failed to delete conversation', 'error');
    });
}

function searchConversations() {
    searchQuery = document.getElementById('searchInput').value.trim();
    loadHistory(1);
}

function refreshHistory() {
    loadHistory(currentPage);
    showToast('History refreshed', 'success');
}

function clearAll() {
    if (!confirm('Are you sure you want to delete all conversations? This cannot be undone.')) {
        return;
    }
    
    // This would require a bulk delete endpoint
    showToast('Clear all feature coming soon', 'info');
}

// ========================================
// Utility Functions
// ========================================
function getPageRange(current, total) {
    const range = [];
    const delta = 2;
    const left = Math.max(1, current - delta);
    const right = Math.min(total, current + delta);
    
    for (let i = left; i <= right; i++) {
        range.push(i);
    }
    
    // Add first page if not included
    if (range[0] > 1) {
        range.unshift(1);
        if (range[1] > 2) {
            range.splice(1, 0, '...');
        }
    }
    
    // Add last page if not included
    if (range[range.length - 1] < total) {
        if (range[range.length - 1] < total - 1) {
            range.push('...');
        }
        range.push(total);
    }
    
    return range;
}

function escapeHtml(text) {
    if (!text) return '';
    const div = document.createElement('div');
    div.textContent = text;
    return div.innerHTML;
}

function showLoading(show) {
    const loading = document.getElementById('loadingHistory');
    const list = document.getElementById('historyList');
    const empty = document.getElementById('emptyHistory');
    
    if (show) {
        loading.style.display = 'block';
        list.style.display = 'none';
        empty.style.display = 'none';
    } else {
        loading.style.display = 'none';
        list.style.display = 'block';
    }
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
// Toast Notification (shared)
// ========================================
function showToast(message, type = 'info') {
    const toast = document.getElementById('toast');
    const toastMessage = toast.querySelector('.toast-message');
    const toastIcon = toast.querySelector('.toast-icon');
    
    toast.className = 'toast';
    toast.classList.add(`toast-${type}`);
    toastMessage.textContent = message;
    
    const icons = {
        success: 'fas fa-check-circle',
        error: 'fas fa-exclamation-circle',
        info: 'fas fa-info-circle'
    };
    toastIcon.className = `toast-icon ${icons[type] || icons.info}`;
    
    toast.style.display = 'flex';
    
    clearTimeout(window.toastTimeout);
    window.toastTimeout = setTimeout(() => {
        hideToast();
    }, 5000);
}

function hideToast() {
    document.getElementById('toast').style.display = 'none';
}

// Expose functions
window.loadHistory = loadHistory;
window.viewConversation = viewConversation;
window.downloadPdf = downloadPdf;
window.deleteConversation = deleteConversation;
window.searchConversations = searchConversations;
window.refreshHistory = refreshHistory;
window.clearAll = clearAll;
window.toggleTheme = toggleTheme;
window.hideToast = hideToast;