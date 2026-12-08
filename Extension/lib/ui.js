export const $ = (selector, root = document) => root.querySelector(selector);
export const $$ = (selector, root = document) => Array.from(root.querySelectorAll(selector));

export function setHidden(element, hidden) {
  if (element) element.hidden = Boolean(hidden);
}

export function debounce(fn, wait = 350) {
  let timer = null;
  return (...args) => {
    clearTimeout(timer);
    timer = setTimeout(() => fn(...args), wait);
  };
}

const TOAST_ICONS = { success: "✓", error: "!", info: "i", warn: "!" };

/**
 * Show a transient message in a toast element shaped like:
 * <div class="toast"><span class="toast-icon"></span><span class="toast-message"></span></div>
 */
export function showToast(toast, message, type = "info", duration = 4200) {
  if (!toast) return;
  const icon = toast.querySelector(".toast-icon");
  const text = toast.querySelector(".toast-message");
  if (text) text.textContent = message;
  if (icon) icon.textContent = TOAST_ICONS[type] || TOAST_ICONS.info;
  toast.dataset.type = type;
  toast.hidden = false;
  toast.classList.add("is-visible");

  clearTimeout(Number(toast.dataset.timer || 0));
  const timer = window.setTimeout(() => {
    toast.classList.remove("is-visible");
    window.setTimeout(() => {
      if (!toast.classList.contains("is-visible")) toast.hidden = true;
    }, 220);
  }, duration);
  toast.dataset.timer = String(timer);
}

export function hideToast(toast) {
  if (!toast) return;
  clearTimeout(Number(toast.dataset.timer || 0));
  toast.classList.remove("is-visible");
  toast.hidden = true;
}

/** Toggle a button's busy state while preserving its idle markup (icon + label). */
export function setButtonBusy(button, busy, busyLabel = "") {
  if (!button) return;
  if (busy) {
    if (!button.dataset.idleHtml) button.dataset.idleHtml = button.innerHTML;
    button.classList.add("is-busy");
    button.disabled = true;
    if (busyLabel) button.textContent = busyLabel;
  } else {
    button.classList.remove("is-busy");
    button.disabled = false;
    if (button.dataset.idleHtml) {
      button.innerHTML = button.dataset.idleHtml;
      delete button.dataset.idleHtml;
    }
  }
}

export async function copyText(text) {
  try {
    await navigator.clipboard.writeText(String(text));
    return true;
  } catch {
    return false;
  }
}

/** "12 messages" / "1 message" */
export function messageCountLabel(count) {
  const value = Number(count) || 0;
  return `${value} ${value === 1 ? "message" : "messages"}`;
}
