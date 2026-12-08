// ========================================
// Bulk Download Page Logic
// ========================================

let bulkRunning = false;

// Initialize on page load
document.addEventListener('DOMContentLoaded', function () {
    const savedTheme = localStorage.getItem('theme') || 'dark';
    document.documentElement.setAttribute('data-theme', savedTheme);
    updateThemeIcon(savedTheme);

    // Start with a few empty rows so there is something to type into.
    addRow();
    addRow();
    addRow();
});

// ========================================
// Table Rows
// ========================================
function addRow(link = '', name = '') {
    const tbody = document.getElementById('bulkRows');
    if (!tbody) return null;

    const tr = document.createElement('tr');
    tr.innerHTML = `
        <td class="col-link">
            <input type="url" class="bulk-input bulk-link" placeholder="https://chatgpt.com/share/…" aria-label="Conversation link" />
        </td>
        <td class="col-name">
            <input type="text" class="bulk-input bulk-name" placeholder="PDF name (optional)" aria-label="PDF name" />
        </td>
        <td class="col-actions">
            <span class="bulk-status" aria-live="polite"></span>
            <button type="button" class="btn-icon bulk-delete" title="Remove row" aria-label="Remove row">
                <i class="fas fa-xmark"></i>
            </button>
        </td>
    `;

    tr.querySelector('.bulk-link').value = link;
    tr.querySelector('.bulk-name').value = name;
    tr.querySelector('.bulk-delete').addEventListener('click', function () {
        if (bulkRunning) return;
        tr.remove();
        if (!document.getElementById('bulkRows').children.length) addRow();
        updateRowCount();
    });

    tbody.appendChild(tr);
    updateRowCount();
    return tr;
}

function updateRowCount() {
    const tbody = document.getElementById('bulkRows');
    const count = tbody ? tbody.children.length : 0;
    const label = document.getElementById('rowCount');
    if (label) label.textContent = `${count} row${count === 1 ? '' : 's'}`;
}

function collectRows() {
    const tbody = document.getElementById('bulkRows');
    return Array.from(tbody.children).map(tr => ({
        tr,
        link: tr.querySelector('.bulk-link').value.trim(),
        name: tr.querySelector('.bulk-name').value.trim()
    }));
}

function setRowStatus(row, status, message) {
    const cell = row.tr.querySelector('.bulk-status');
    row.tr.setAttribute('data-status', status);
    if (cell) {
        const icons = {
            working: '<i class="fas fa-circle-notch fa-spin"></i>',
            done: '<i class="fas fa-check"></i>',
            error: '<i class="fas fa-triangle-exclamation"></i>'
        };
        cell.innerHTML = icons[status] || '';
        cell.title = message || '';
    }
}

function clearRowStatus(row) {
    row.tr.removeAttribute('data-status');
    const cell = row.tr.querySelector('.bulk-status');
    if (cell) {
        cell.innerHTML = '';
        cell.title = '';
    }
}

// ========================================
// Names
// ========================================
function defaultPdfName(link) {
    const isGemini = link.includes('gemini.google.com') || link.includes('share.gemini.google');
    const isGrok = link.includes('grok.com');
    const prefix = isGemini ? 'Gemini_Conversation_' : isGrok ? 'Grok_Conversation_' : 'ChatGPT_Conversation_';
    const now = new Date();
    const pad = value => String(value).padStart(2, '0');
    const stamp = `${now.getFullYear()}${pad(now.getMonth() + 1)}${pad(now.getDate())}_${pad(now.getHours())}${pad(now.getMinutes())}${pad(now.getSeconds())}`;
    return `${prefix}${stamp}`;
}

function sanitizeEntryName(name) {
    const cleaned = name
        .replace(/[<>:"/\\|?*\u0000-\u001f]+/g, ' ')
        .replace(/\s+/g, ' ')
        .trim()
        .slice(0, 100);
    return cleaned || 'conversation';
}

/** Keep ZIP entry names unique without overwriting earlier PDFs. */
function uniqueEntryName(name, used) {
    const base = sanitizeEntryName(name);
    let candidate = `${base}.pdf`;
    let counter = 2;
    while (used.has(candidate.toLowerCase())) {
        candidate = `${base} (${counter}).pdf`;
        counter++;
    }
    used.add(candidate.toLowerCase());
    return candidate;
}

// ========================================
// Conversion
// ========================================
async function generateBulk() {
    if (bulkRunning) return;

    const rows = collectRows();
    const filled = rows.filter(row => row.link || row.name);
    rows.forEach(clearRowStatus);

    if (!filled.length) {
        showToast('Add at least one conversation link', 'error');
        return;
    }

    const valid = [];
    filled.forEach(row => {
        if (!row.link) {
            setRowStatus(row, 'error', 'Link is required');
            return;
        }
        if (!isValidUrl(row.link) || !isChatGptLink(row.link)) {
            setRowStatus(row, 'error', 'Not a ChatGPT, Gemini or Grok share link');
            return;
        }
        valid.push(row);
    });

    if (!valid.length) {
        showToast('No valid links to convert', 'error');
        return;
    }
    if (valid.length !== filled.length) {
        showToast(`${filled.length - valid.length} row(s) skipped: a valid link is required`, 'error');
    }

    bulkRunning = true;
    setBusy(true);

    const zip = new JSZip();
    const usedNames = new Set();
    const failures = [];
    let completed = 0;

    showProgress(true);
    updateProgress(0, `0 of ${valid.length} converted`);

    for (const row of valid) {
        const pdfName = row.name || defaultPdfName(row.link);
        setRowStatus(row, 'working', `Converting ${pdfName}…`);
        updateStatusLine(`Converting ${completed + 1} of ${valid.length}: ${pdfName}`);

        try {
            const result = await convertOne(row.link, pdfName);
            zip.file(uniqueEntryName(pdfName, usedNames), result.blob);
            setRowStatus(row, 'done', `${pdfName}.pdf · ${result.totalMessages} messages`);
        } catch (error) {
            console.error('Bulk conversion failed:', row.link, error);
            failures.push(`${row.link} — ${error.message || 'Conversion failed'}`);
            setRowStatus(row, 'error', error.message || 'Conversion failed');
        }

        completed++;
        updateProgress(
            Math.round((completed / valid.length) * 100),
            `${completed} of ${valid.length} converted`
        );
    }

    if (failures.length) {
        zip.file('errors.txt', `These links could not be converted:\n\n${failures.join('\n')}\n`);
    }

    const succeeded = valid.length - failures.length;
    if (!succeeded) {
        updateStatusLine('Nothing could be converted — check the row errors.');
        showToast('No PDFs were generated. Check the row errors.', 'error');
        bulkRunning = false;
        setBusy(false);
        return;
    }

    try {
        updateStatusLine('Packing the ZIP…');
        const zipBlob = await zip.generateAsync({ type: 'blob' });
        downloadFile(zipBlob, `chat2pdf-bulk-${zipStamp()}.zip`);
        updateStatusLine(`Downloaded ${succeeded} PDF${succeeded === 1 ? '' : 's'} as a ZIP.`);
        showToast(
            failures.length
                ? `ZIP downloaded with ${succeeded} PDFs · ${failures.length} failed (see errors.txt)`
                : `ZIP downloaded with ${succeeded} PDFs`,
            failures.length ? 'info' : 'success'
        );
    } catch (error) {
        console.error('ZIP error:', error);
        showToast('Failed to build the ZIP file', 'error');
    }

    bulkRunning = false;
    setBusy(false);
}

/** Convert one link through the same endpoint the single-converter uses. */
async function convertOne(link, pdfName) {
    const response = await fetch(API_ENDPOINTS.PROCESS_CHAT, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
            shareableLink: link,
            pdfName: pdfName,
            userNotes: '',
            messages: []
        })
    });

    if (!response.ok) {
        const error = await response.json().catch(() => ({}));
        throw new Error(error.error || error.details || `Conversion failed (HTTP ${response.status})`);
    }

    const result = await response.json();
    const data = result.data || {};
    if (!data.conversationId) {
        throw new Error('The server did not return a conversation id');
    }

    const pdfResponse = await fetch(API_ENDPOINTS.DOWNLOAD_PDF(data.conversationId));
    if (!pdfResponse.ok) {
        throw new Error(`PDF download failed (HTTP ${pdfResponse.status})`);
    }

    const contentType = pdfResponse.headers.get('content-type') || '';
    if (!contentType.includes('pdf')) {
        throw new Error('The server returned a non-PDF response');
    }

    return {
        blob: await pdfResponse.blob(),
        totalMessages: data.totalMessages || 0
    };
}

// ========================================
// UI State
// ========================================
function setBusy(busy) {
    const generateBtn = document.getElementById('bulkGenerateBtn');
    const addBtn = document.getElementById('addRowBtn');
    if (generateBtn) {
        generateBtn.disabled = busy;
        generateBtn.innerHTML = busy
            ? '<i class="fas fa-circle-notch fa-spin"></i> Converting…'
            : '<i class="fas fa-download"></i> Convert all &amp; download ZIP';
    }
    if (addBtn) addBtn.disabled = busy;
    document.querySelectorAll('.bulk-delete').forEach(btn => { btn.disabled = busy; });
    document.querySelectorAll('.bulk-input').forEach(input => { input.readOnly = busy; });
}

function showProgress(show) {
    const panel = document.getElementById('bulkProgress');
    if (panel) panel.style.display = show ? 'block' : 'none';
}

function updateProgress(percent, text) {
    const fill = document.getElementById('bulkProgressFill');
    const label = document.getElementById('bulkProgressText');
    if (fill) fill.style.width = `${percent}%`;
    if (label) label.textContent = `${percent}%`;
    if (text) {
        const line = document.getElementById('bulkStatusLine');
        if (line) line.textContent = text;
    }
}

function updateStatusLine(text) {
    const line = document.getElementById('bulkStatusLine');
    if (line) line.textContent = text;
}

function zipStamp() {
    const now = new Date();
    const pad = value => String(value).padStart(2, '0');
    return `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}_${pad(now.getHours())}${pad(now.getMinutes())}`;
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
// Toast Notification
// ========================================
function showToast(message, type = 'info') {
    const toast = document.getElementById('toast');
    if (!toast) return;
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
    window.toastTimeout = setTimeout(hideToast, 6000);
}

function hideToast() {
    const toast = document.getElementById('toast');
    if (toast) toast.style.display = 'none';
}

// ========================================
// Expose functions to global scope
// ========================================
window.addRow = addRow;
window.generateBulk = generateBulk;
window.toggleTheme = toggleTheme;
window.hideToast = hideToast;
