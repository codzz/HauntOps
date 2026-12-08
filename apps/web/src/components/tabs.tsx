"use client";

import { useRef } from "react";
import { cn } from "@/lib/utils";

export interface TabSpec {
  id: string;
  label: string;
  /** Shown after the label, for example a count. */
  badge?: string | number | null;
}

/**
 * WAI-ARIA tabs: arrow keys, Home and End move between tabs; only the selected tab is in the tab order.
 * The caller renders the selected panel inside <TabPanel>, so inactive panels do not fetch.
 */
export function Tabs({ tabs, selected, onSelect, label }: {
  tabs: TabSpec[]; selected: string; onSelect: (id: string) => void; label: string;
}) {
  const refs = useRef<Record<string, HTMLButtonElement | null>>({});
  function move(to: number) {
    const tab = tabs[(to + tabs.length) % tabs.length];
    onSelect(tab.id);
    refs.current[tab.id]?.focus();
  }
  return (
    <div role="tablist" aria-label={label} className="flex flex-wrap gap-1">
      {tabs.map((t, i) => {
        const active = t.id === selected;
        return (
          <button
            key={t.id}
            ref={(el) => { refs.current[t.id] = el; }}
            role="tab"
            id={`tab-${t.id}`}
            aria-selected={active}
            aria-controls={`panel-${t.id}`}
            tabIndex={active ? 0 : -1}
            onClick={() => onSelect(t.id)}
            onKeyDown={(e) => {
              if (e.key === "ArrowRight") { e.preventDefault(); move(i + 1); }
              else if (e.key === "ArrowLeft") { e.preventDefault(); move(i - 1); }
              else if (e.key === "Home") { e.preventDefault(); move(0); }
              else if (e.key === "End") { e.preventDefault(); move(tabs.length - 1); }
            }}
            className={cn(
              "h-9 rounded-lg px-3 text-sm font-medium transition-colors outline-none focus-visible:ring-2 focus-visible:ring-ring motion-reduce:transition-none",
              active ? "bg-foreground text-background" : "text-muted-foreground hover:bg-card hover:text-foreground",
            )}
          >
            {t.label}
            {t.badge !== undefined && t.badge !== null && t.badge !== "" && (
              <span className="ml-1.5 rounded bg-muted px-1.5 py-0.5 text-xs text-foreground">{t.badge}</span>
            )}
          </button>
        );
      })}
    </div>
  );
}

export function TabPanel({ id, children }: { id: string; children: React.ReactNode }) {
  return (
    <div role="tabpanel" id={`panel-${id}`} aria-labelledby={`tab-${id}`} tabIndex={0} className="outline-none">
      {children}
    </div>
  );
}
