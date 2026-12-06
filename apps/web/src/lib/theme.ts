/**
 * Light, dark or the system's choice. Stored in localStorage; the root layout applies it before the first paint
 * (THEME_SCRIPT), so there is no flash of the wrong theme.
 */
export type Theme = "system" | "light" | "dark";

const KEY = "hauntops-theme";
const EVENT = "hauntops:theme";

export const THEME_SCRIPT =
  `(function(){try{var t=localStorage.getItem('${KEY}');var d=t==='dark'||(t!=='light'&&window.matchMedia('(prefers-color-scheme: dark)').matches);` +
  `document.documentElement.classList.toggle('dark',d);}catch(e){}})();`;

export function readTheme(): Theme {
  try {
    const t = localStorage.getItem(KEY);
    return t === "light" || t === "dark" ? t : "system";
  } catch {
    return "system";
  }
}

function apply(theme: Theme): void {
  const dark = theme === "dark" || (theme === "system" && window.matchMedia("(prefers-color-scheme: dark)").matches);
  document.documentElement.classList.toggle("dark", dark);
}

export function writeTheme(theme: Theme): void {
  try {
    if (theme === "system") localStorage.removeItem(KEY);
    else localStorage.setItem(KEY, theme);
  } catch {
    // Private mode without storage: the choice lasts for this page only.
  }
  apply(theme);
  window.dispatchEvent(new Event(EVENT));
}

/** For useSyncExternalStore: theme changes in this tab, in other tabs, and system changes while on "system". */
export function subscribeTheme(onChange: () => void): () => void {
  const media = window.matchMedia("(prefers-color-scheme: dark)");
  const onSystem = () => { if (readTheme() === "system") apply("system"); onChange(); };
  const onStorage = (e: StorageEvent) => { if (e.key === KEY) { apply(readTheme()); onChange(); } };
  media.addEventListener("change", onSystem);
  window.addEventListener("storage", onStorage);
  window.addEventListener(EVENT, onChange);
  return () => {
    media.removeEventListener("change", onSystem);
    window.removeEventListener("storage", onStorage);
    window.removeEventListener(EVENT, onChange);
  };
}
