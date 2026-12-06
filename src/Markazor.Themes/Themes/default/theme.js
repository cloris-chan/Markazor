const STORAGE_KEY = "markazor-theme";
const THEME_COLORS = { light: "#2f4a56", dark: "#1c2a30" };
const SUN_ICON = '<svg class="markazor-icon" viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false"><circle cx="12" cy="12" r="4"/><path d="M12 2v2m0 16v2M4.93 4.93l1.41 1.41m11.32 11.32 1.41 1.41M2 12h2m16 0h2M4.93 19.07l1.41-1.41m11.32-11.32 1.41-1.41"/></svg>';
const MOON_ICON = '<svg class="markazor-icon" viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false"><path d="M21 12.79A9 9 0 1 1 11.21 3a7 7 0 0 0 9.79 9.79Z"/></svg>';

function readSavedTheme() {
  try {
    const value = localStorage.getItem(STORAGE_KEY);
    if (value === "light" || value === "dark") {
      return value;
    }
  } catch {
  }

  return null;
}

function saveTheme(theme) {
  try {
    localStorage.setItem(STORAGE_KEY, theme);
  } catch {
  }
}

function resolveTheme() {
  const saved = readSavedTheme();
  if (saved) {
    return saved;
  }

  return matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light";
}

function updateToggleButton(button, theme) {
  const isDark = theme === "dark";
  button.setAttribute("aria-pressed", String(isDark));
  button.setAttribute("aria-label", isDark ? "Switch to light theme" : "Switch to dark theme");
  button.setAttribute("title", isDark ? "Light theme" : "Dark theme");
  button.innerHTML = isDark ? SUN_ICON : MOON_ICON;
}

function syncAllToggles(theme) {
  for (const button of document.querySelectorAll(".mk-theme-toggle")) {
    updateToggleButton(button, theme);
  }
}

function applyTheme(theme, persist = false) {
  const root = document.documentElement;
  if (theme === "dark") {
    root.dataset.theme = "dark";
  } else {
    delete root.dataset.theme;
  }

  const meta = document.querySelector('meta[name="theme-color"]');
  if (meta) {
    meta.setAttribute("content", THEME_COLORS[theme] ?? THEME_COLORS.light);
  }

  if (persist) {
    saveTheme(theme);
  }

  syncAllToggles(theme);
  document.dispatchEvent(new CustomEvent("markazor:themechange", { detail: { theme } }));
}

function createToggleButton(theme) {
  const button = document.createElement("button");
  button.type = "button";
  button.className = "mk-theme-toggle";
  updateToggleButton(button, theme);
  button.addEventListener("click", event => {
    event.stopPropagation();
    const next = document.documentElement.dataset.theme === "dark" ? "light" : "dark";
    applyTheme(next, true);
  });
  return button;
}

function mountToggles() {
  const theme = document.documentElement.dataset.theme === "dark" ? "dark" : "light";

  const readerNav = document.querySelector(".site-header nav");
  if (readerNav && !readerNav.querySelector(".mk-theme-toggle")) {
    const toggle = createToggleButton(theme);
    const studioLink = readerNav.querySelector(".site-studio-link");
    if (studioLink) {
      readerNav.insertBefore(toggle, studioLink);
    } else {
      readerNav.append(toggle);
    }
  }

  const studioFooter = document.querySelector(".markazor-studio-footer");
  if (studioFooter && !studioFooter.querySelector(".mk-theme-toggle")) {
    studioFooter.append(createToggleButton(theme));
  } else {
    const studioSidebar = document.querySelector(".markazor-studio-sidebar");
    if (studioSidebar && !studioSidebar.querySelector(".mk-theme-toggle")) {
      studioSidebar.append(createToggleButton(theme));
    }
  }
}

applyTheme(resolveTheme());
mountToggles();

let mountScheduled = false;
const observer = new MutationObserver(() => {
  if (mountScheduled) {
    return;
  }

  mountScheduled = true;
  queueMicrotask(() => {
    mountScheduled = false;
    mountToggles();
  });
});

if (document.body) {
  observer.observe(document.body, { childList: true, subtree: true });
}
