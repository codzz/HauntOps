import { CircleCheck, CircleDashed, CircleDot, OctagonAlert, ScrollText, SignalHigh, SignalLow, SignalMedium } from "lucide-react";
import { Badge } from "@/components/ui/badge";
import { isDetectedFromLogs, sourceLabel } from "@/lib/event-labels";
import { cn } from "@/lib/utils";
import type { DataOrigin, IncidentStatus, Severity } from "@/lib/types";

/**
 * Tinted state badges from theme tokens, so they follow light and dark mode. The tint carries the state; the label stays
 * foreground ink where the token colour is too light to read as text (success, warning).
 */
export const tone = {
  success: "border-success/40 bg-success/10 text-foreground",
  warning: "border-warning/50 bg-warning/15 text-foreground",
  destructive: "border-destructive/40 bg-destructive/10 text-destructive",
  info: "border-primary/30 bg-primary/5 text-primary",
  muted: "border-border bg-muted text-muted-foreground",
} as const;

/** A state as an icon and a word. Colour sits on the icon only, so a table of them stays readable. */
const chip = "h-6 gap-1.5 border-0 bg-transparent px-0 text-[13px] font-normal text-foreground [&>svg]:size-3.5!";

export const severityIcon: Record<Severity, { icon: typeof SignalHigh; className: string }> = {
  Critical: { icon: OctagonAlert, className: "text-destructive" },
  High: { icon: SignalHigh, className: "text-[color-mix(in_oklch,var(--destructive),var(--warning))]" },
  Medium: { icon: SignalMedium, className: "text-warning" },
  Low: { icon: SignalLow, className: "text-primary" },
};

interface LabelClassProps {
  /** Classes for the word beside the icon, for example to keep it for screen readers only in a narrow table. */
  labelClassName?: string;
}

export function SeverityBadge({ severity, labelClassName }: { severity: Severity } & LabelClassProps) {
  const { icon: Icon, className } = severityIcon[severity];
  return (
    <Badge variant="outline" className={cn(chip, severity === "Critical" && "font-semibold text-destructive")}>
      <Icon aria-hidden className={className} strokeWidth={2} />
      <span className={labelClassName}>{severity}</span>
    </Badge>
  );
}

export const statusIcon: Record<IncidentStatus, { icon: typeof CircleDot; className: string }> = {
  Open: { icon: CircleDashed, className: "text-muted-foreground" },
  Investigating: { icon: CircleDot, className: "text-warning" },
  Resolved: { icon: CircleCheck, className: "text-success" },
};

export function StatusBadge({ status, labelClassName }: { status: IncidentStatus } & LabelClassProps) {
  const { icon: Icon, className } = statusIcon[status];
  return (
    <Badge variant="outline" className={chip}>
      <Icon aria-hidden className={className} strokeWidth={2} />
      <span className={labelClassName}>{status}</span>
    </Badge>
  );
}

/** Severity as an inline icon plus text, for select options and values. Same icon and colour as `SeverityBadge`. */
export function SeverityLabel({ severity }: { severity: Severity }) {
  const { icon: Icon, className } = severityIcon[severity];
  return (
    <span className="inline-flex min-w-0 items-center gap-1.5">
      <Icon aria-hidden className={cn("size-3.5 shrink-0", className)} strokeWidth={2} />
      <span className="truncate">{severity}</span>
    </span>
  );
}

/** Incident status as an inline icon plus text, for select options and values. Same icon and colour as `StatusBadge`. */
export function StatusLabel({ status }: { status: IncidentStatus }) {
  const { icon: Icon, className } = statusIcon[status];
  return (
    <span className="inline-flex min-w-0 items-center gap-1.5">
      <Icon aria-hidden className={cn("size-3.5 shrink-0", className)} strokeWidth={2} />
      <span className="truncate">{status}</span>
    </span>
  );
}

/** Incident source as text; `auto:logs` reads "Detected from logs" with a leading log icon. */
export function SourceLabel({ source, className }: { source: string; className?: string }) {
  const label = sourceLabel(source);
  if (!isDetectedFromLogs(source)) return <span className={className}>{label}</span>;
  return (
    <span className={cn("inline-flex min-w-0 items-center gap-1", className)}>
      <ScrollText aria-hidden className="size-3.5 shrink-0" strokeWidth={1.75} />
      <span className="truncate">{label}</span>
    </span>
  );
}

/** Demo and recorded data must always be labelled. Live data shows nothing. */
export function OriginBadge({ origin, className }: { origin: DataOrigin; className?: string }) {
  if (origin === "Live") return null;
  const label = origin === "Demo" ? "DEMO DATA" : "RECORDED RUN";
  return (
    <Badge
      variant="outline"
      className={cn("h-5 rounded-[3px] px-1.5 text-[10px] font-semibold tracking-wide", tone.warning, className)}
    >
      {label}
    </Badge>
  );
}
