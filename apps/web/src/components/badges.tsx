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

/** 24px property chip: a soft fill and a leading state icon. Colour sits on the icon and tint, the label stays ink. */
const chip = "h-6 gap-1.5 rounded-md border-transparent px-2 font-medium text-foreground [&>svg]:size-3.5!";

export const severityIcon: Record<Severity, { icon: typeof SignalHigh; className: string; fill: string }> = {
  Critical: { icon: OctagonAlert, className: "text-destructive", fill: "bg-destructive/12" },
  High: { icon: SignalHigh, className: "text-[color-mix(in_oklch,var(--destructive),var(--warning))]", fill: "bg-warning/15" },
  Medium: { icon: SignalMedium, className: "text-warning", fill: "bg-muted" },
  Low: { icon: SignalLow, className: "text-primary", fill: "bg-muted" },
};

export function SeverityBadge({ severity }: { severity: Severity }) {
  const { icon: Icon, className, fill } = severityIcon[severity];
  return (
    <Badge variant="outline" className={cn(chip, fill)}>
      <Icon aria-hidden className={className} strokeWidth={2} />
      {severity}
    </Badge>
  );
}

export const statusIcon: Record<IncidentStatus, { icon: typeof CircleDot; className: string; fill: string }> = {
  Open: { icon: CircleDashed, className: "text-muted-foreground", fill: "bg-muted" },
  Investigating: { icon: CircleDot, className: "text-warning", fill: "bg-warning/15" },
  Resolved: { icon: CircleCheck, className: "text-success", fill: "bg-success/12" },
};

export function StatusBadge({ status }: { status: IncidentStatus }) {
  const { icon: Icon, className, fill } = statusIcon[status];
  return (
    <Badge variant="outline" className={cn(chip, fill)}>
      <Icon aria-hidden className={className} strokeWidth={2} />
      {status}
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
      className={cn("h-6 rounded-md px-2 text-[11px] font-semibold tracking-wide", tone.warning, className)}
      title={`${label}: not live evidence`}
    >
      {label}
    </Badge>
  );
}
