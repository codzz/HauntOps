import { CircleCheck, CircleDashed, CircleDot, OctagonAlert, SignalHigh, SignalLow, SignalMedium } from "lucide-react";
import { Badge } from "@/components/ui/badge";
import { cn } from "@/lib/utils";
import type { DataOrigin, IncidentStatus, Severity } from "@/lib/types";

/** Outlined 24px property chip with a leading state icon. Colour sits on the icon, the label stays readable ink. */
const chip = "h-6 gap-1.5 rounded-md border-border bg-background px-2 font-medium text-foreground [&>svg]:size-3.5!";

export const severityIcon: Record<Severity, { icon: typeof SignalHigh; className: string }> = {
  Critical: { icon: OctagonAlert, className: "text-destructive" },
  High: { icon: SignalHigh, className: "text-orange-600 dark:text-orange-400" },
  Medium: { icon: SignalMedium, className: "text-warning" },
  Low: { icon: SignalLow, className: "text-primary" },
};

export function SeverityBadge({ severity }: { severity: Severity }) {
  const { icon: Icon, className } = severityIcon[severity];
  return (
    <Badge variant="outline" className={chip}>
      <Icon aria-hidden className={className} strokeWidth={2} />
      {severity}
    </Badge>
  );
}

export const statusIcon: Record<IncidentStatus, { icon: typeof CircleDot; className: string }> = {
  Open: { icon: CircleDashed, className: "text-muted-foreground" },
  Investigating: { icon: CircleDot, className: "text-warning" },
  Resolved: { icon: CircleCheck, className: "text-success" },
};

export function StatusBadge({ status }: { status: IncidentStatus }) {
  const { icon: Icon, className } = statusIcon[status];
  return (
    <Badge variant="outline" className={chip}>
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

/** Demo and recorded data must always be labelled. Live data shows nothing. */
export function OriginBadge({ origin, className }: { origin: DataOrigin; className?: string }) {
  if (origin === "Live") return null;
  const label = origin === "Demo" ? "DEMO DATA" : "RECORDED RUN";
  return (
    <Badge
      variant="outline"
      className={cn("h-6 rounded-md border-amber-300 bg-amber-50 px-2 text-[11px] font-semibold tracking-wide text-amber-900 dark:border-amber-700 dark:bg-amber-950/40 dark:text-amber-100", className)}
      title={`${label}: not live evidence`}
    >
      {label}
    </Badge>
  );
}
