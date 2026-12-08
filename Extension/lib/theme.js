/** Theme preference: "dark" | "light" | "system". */

export function resolveTheme(preference) {
  if (preference === "system") {
    return window.matchMedia?.("(prefers-color-scheme: light)").matches ? "light" : "dark";
  }
  return preference === "light" ? "light" : "dark";
}

export function applyTheme(preference) {
  const theme = resolveTheme(preference);
  document.documentElement.dataset.theme = theme;
  document.documentElement.style.colorScheme = theme;
  return theme;
}

/** Re-apply the theme when the OS preference changes (only in "system" mode). */
export function watchSystemTheme(preference, onChange) {
  if (!window.matchMedia) return () => {};
  const query = window.matchMedia("(prefers-color-scheme: light)");
  const listener = () => {
    if (preference === "system") {
      const theme = applyTheme("system");
      onChange?.(theme);
    }
  };
  query.addEventListener("change", listener);
  return () => query.removeEventListener("change", listener);
}
