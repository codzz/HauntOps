"use client";

import { useEffect, useState } from "react";
import { cn } from "@/lib/utils";

export interface NavSection {
  id: string;
  label: string;
}

export interface NavGroup {
  label: string;
  sections: NavSection[];
}

/**
 * A settings column: grouped jump links to the sections of a long page, with the section in view marked as a grey
 * pill. Every section stays rendered; this only moves the page.
 */
export function SectionNav({ groups, label }: { groups: NavGroup[]; label: string }) {
  const ids = groups.flatMap((g) => g.sections.map((s) => s.id)).join(",");
  const [current, setCurrent] = useState<string | null>(null);

  useEffect(() => {
    const targets = ids.split(",").map((id) => document.getElementById(id)).filter((el): el is HTMLElement => !!el);
    if (targets.length === 0 || typeof IntersectionObserver === "undefined") return;
    const visible = new Map<string, number>();
    const observer = new IntersectionObserver(
      (entries) => {
        for (const e of entries) {
          if (e.isIntersecting) visible.set(e.target.id, e.boundingClientRect.top);
          else visible.delete(e.target.id);
        }
        // The highest section still in the band near the top of the page is the one being read.
        const first = [...visible.entries()].sort((a, b) => a[1] - b[1])[0];
        if (first) setCurrent(first[0]);
      },
      { rootMargin: "-80px 0px -55% 0px" },
    );
    targets.forEach((t) => observer.observe(t));
    return () => observer.disconnect();
  }, [ids]);

  return (
    <nav aria-label={label} className="space-y-5">
      {groups.filter((g) => g.sections.length > 0).map((g) => (
        <div key={g.label} className="space-y-0.5">
          <p className="px-2.5 pb-1 text-[13px] font-semibold text-muted-foreground">{g.label}</p>
          <ul className="space-y-0.5">
            {g.sections.map((s) => (
              <li key={s.id}>
                <a
                  href={`#${s.id}`}
                  aria-current={current === s.id ? "location" : undefined}
                  className={cn(
                    "flex h-8 items-center rounded-md px-2.5 text-sm outline-none transition-colors focus-visible:ring-2 focus-visible:ring-ring/50 motion-reduce:transition-none",
                    current === s.id ? "bg-sidebar-accent font-medium text-foreground" : "text-muted-foreground hover:bg-muted hover:text-foreground",
                  )}
                >
                  {s.label}
                </a>
              </li>
            ))}
          </ul>
        </div>
      ))}
    </nav>
  );
}

/** A jump target for SectionNav or a section bar: clears the sticky top bar when scrolled to. */
export function Anchor({ id, children }: { id: string; children: React.ReactNode }) {
  return <div id={id} className="scroll-mt-20">{children}</div>;
}
