"use client";

import { useCallback, useMemo, useSyncExternalStore } from "react";

// A display preference of this browser only: which home widgets are hidden. It holds no project data.
const KEY = "hauntops.home.hidden-widgets.v1";
const listeners = new Set<() => void>();
// Used only when localStorage is blocked, so the choice still applies until the page is reloaded.
let memory: string | null = null;

function subscribe(onChange: () => void) {
  listeners.add(onChange);
  window.addEventListener("storage", onChange);
  return () => {
    listeners.delete(onChange);
    window.removeEventListener("storage", onChange);
  };
}

function read(): string {
  try {
    return window.localStorage.getItem(KEY) ?? "";
  } catch {
    return ""; // storage can be blocked; every widget stays visible
  }
}

function write(ids: string[]) {
  try {
    window.localStorage.setItem(KEY, ids.join(","));
  } catch {
    memory = ids.join(",");
  }
  listeners.forEach((l) => l());
}

const snapshot = () => memory ?? read();

export function useHiddenWidgets() {
  const raw = useSyncExternalStore(subscribe, snapshot, () => "");
  const hidden = useMemo(() => new Set(raw ? raw.split(",") : []), [raw]);

  const setVisible = useCallback((id: string, visible: boolean) => {
    const next = new Set(snapshot() ? snapshot().split(",") : []);
    if (visible) next.delete(id);
    else next.add(id);
    write([...next]);
  }, []);

  const showAll = useCallback(() => write([]), []);

  return { hidden, setVisible, showAll };
}
