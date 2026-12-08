/**
 * Desktop notification used when a conversion finishes while its tab is in
 * the background. Notifications are best effort; failure is never fatal.
 */
export async function notifyReady({ title, body }) {
  if (!chrome?.notifications?.create) return false;

  try {
    const iconUrl = chrome.runtime.getURL("assets/icon-128.png");
    await new Promise((resolve) => {
      chrome.notifications.create(
        `chat2pdf-${Date.now()}`,
        {
          type: "basic",
          iconUrl,
          title: String(title || "Your PDF is ready"),
          message: String(body || "chat2pdf finished converting the conversation."),
          priority: 1,
        },
        () => {
          void chrome.runtime.lastError;
          resolve();
        },
      );
    });
    return true;
  } catch {
    return false;
  }
}
