import { Badge } from "@/components/ui/badge";
import { cn } from "@/lib/utils";
import type { DataOrigin, IncidentStatus, Severity } from "@/lib/types";

const severityStyles: Record<Severity, string> = {
  Critical: "bg-red-600 text-white",
  High: "bg-orange-500 text-white",
  Medium: "bg-amber-400 text-black",
  Low: "bg-slate-300 text-black",
};

export function SeverityBadge({ severity }: { severity: Severity }) {
  return <Badge className={cn("border-transparent", severityStyles[severity])}>{severity}</Badge>;
}

const statusStyles: Record<IncidentStatus, string> = {
  Open: "bg-sky-100 text-sky-900",
  Investigating: "bg-violet-100 text-violet-900",
  Resolved: "bg-emerald-100 text-emerald-900",
};

export function StatusBadge({ status }: { status: IncidentStatus }) {
  return <Badge className={cn("border-transparent", statusStyles[status])}>{status}</Badge>;
}

/** Demo and recorded data must always be labelled. Live data shows nothing. */
export function OriginBadge({ origin }: { origin: DataOrigin }) {
  if (origin === "Live") return null;
  const label = origin === "Demo" ? "DEMO DATA" : "RECORDED RUN";
  return (
    <Badge variant="outline" className="border-amber-500 bg-amber-50 text-amber-900" title={`${label}: not live evidence`}>
      {label}
    </Badge>
  );
}
