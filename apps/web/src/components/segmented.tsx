"use client";

import { useRef } from "react";
import { cn } from "@/lib/utils";

export interface SegmentOption<T extends string> {
  value: T;
  label: string;
  /** Accessible name when the visible label is an abbreviation, for example "Last 7 days" for "7D". */
  ariaLabel?: string;
}

interface SegmentedControlProps<T extends string> {
  label: string;
  options: readonly SegmentOption<T>[];
  value: T;
  onChange: (value: T) => void;
  /** "box": one bordered group (date ranges). "pills": loose grey pills (quick views above a list). */
  variant?: "box" | "pills";
  className?: string;
}

/**
 * One bordered 32px group of options with the chosen one filled grey, like a date-range control. A radio group:
 * arrow keys move the choice, only the chosen option is in the tab order.
 */
export function SegmentedControl<T extends string>({ label, options, value, onChange, variant = "box", className }: SegmentedControlProps<T>) {
  const refs = useRef<(HTMLButtonElement | null)[]>([]);
  function go(index: number) {
    onChange(options[index].value);
    refs.current[index]?.focus();
  }
  const move = (from: number, step: number) => go((from + step + options.length) % options.length);
  // With no option matching the value (for example an unknown URL value), the first stays reachable by Tab.
  const tabbable = Math.max(0, options.findIndex((o) => o.value === value));
  return (
    <div
      role="radiogroup"
      aria-label={label}
      className={cn(
        "inline-flex h-8 items-stretch",
        variant === "box" ? "overflow-hidden rounded-md border bg-background" : "gap-1",
        className,
      )}
    >
      {options.map((o, i) => {
        const checked = o.value === value;
        return (
          <button
            key={o.value}
            ref={(el) => { refs.current[i] = el; }}
            type="button"
            role="radio"
            aria-checked={checked}
            aria-label={o.ariaLabel}
            tabIndex={i === tabbable ? 0 : -1}
            onClick={() => onChange(o.value)}
            onKeyDown={(e) => {
              if (e.key === "ArrowRight" || e.key === "ArrowDown") { e.preventDefault(); move(i, 1); }
              else if (e.key === "ArrowLeft" || e.key === "ArrowUp") { e.preventDefault(); move(i, -1); }
              else if (e.key === "Home") { e.preventDefault(); go(0); }
              else if (e.key === "End") { e.preventDefault(); go(options.length - 1); }
            }}
            className={cn(
              "px-3 text-[13px] font-medium whitespace-nowrap transition-colors outline-none focus-visible:z-10 focus-visible:ring-2 focus-visible:ring-ring/50 focus-visible:ring-inset motion-reduce:transition-none",
              variant === "box" ? "border-l first:border-l-0" : "rounded-md text-sm",
              checked
                ? variant === "box" ? "bg-muted text-foreground" : "bg-sidebar-accent text-foreground"
                : "text-muted-foreground hover:bg-muted hover:text-foreground",
            )}
          >
            {o.label}
          </button>
        );
      })}
    </div>
  );
}
