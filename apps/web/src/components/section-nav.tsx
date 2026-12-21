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
 * A settings column: grouped jump links to the sections of a long page, with the section being read marked as a grey
 * pill. Every section stays rendered; this only moves the page.
 */
export function SectionNav({ groups, label }: { groups: NavGroup[]; label: string }) {
  const ids = groups.flatMap((g) => g.sections.map((s) => s.id)).join(",");
  const [current, setCurrent] = useState<string | null>(null);

  useEffect(() => {
    const list = ids.split(",").filter(Boolean);
    if (list.length === 0) return;
    let frame = 0;
    // Measured fresh on every scroll: the section being read is the last one whose top has passed the band under the
    // sticky top bar. At the end of the page the last section wins, even when it is too short to reach the band.
    const measure = () => {
      frame = 0;
      const targets = list.map((id) => document.getElementById(id)).filter((el): el is HTMLElement => !!el);
      if (targets.length === 0) return;
      // The page scrolls inside <main> from md and in the document below it.
      const main = targets[0].closest("main");
      const scroller = main && main.scrollHeight > main.clientHeight ? main : document.scrollingElement;
      const atEnd = !!scroller && scroller.scrollTop + scroller.clientHeight >= scroller.scrollHeight - 4;
      let next = targets[0].id;
      for (const t of targets) if (t.getBoundingClientRect().top <= 120) next = t.id;
      setCurrent(atEnd ? targets[targets.length - 1].id : next);
    };
    const onScroll = () => { if (!frame) frame = requestAnimationFrame(measure); };
    measure();
    window.addEventListener("scroll", onScroll, { capture: true, passive: true });
    window.addEventListener("resize", onScroll, { passive: true });
    return () => {
      if (frame) cancelAnimationFrame(frame);
      window.removeEventListener("scroll", onScroll, { capture: true });
      window.removeEventListener("resize", onScroll);
    };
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
                  onClick={() => setCurrent(s.id)}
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
