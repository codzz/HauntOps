import Link from "next/link";
import { OriginBadge, SeverityBadge, SourceLabel, StatusBadge } from "@/components/badges";
import { isDetectedFromLogs } from "@/lib/event-labels";
import type { Incident } from "@/lib/types";

const date = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric", hour: "2-digit", minute: "2-digit" });

/** One 48px list row; the parent list draws the hairlines between rows. */
export function IncidentRow({ incident }: { incident: Incident }) {
  return (
    <li>
      <Link
        href={`/incidents/${incident.id}`}
        className="flex min-h-12 flex-col gap-2 px-4 py-2.5 transition-colors outline-none hover:bg-accent/50 focus-visible:bg-accent/50 focus-visible:ring-2 focus-visible:ring-ring/50 focus-visible:ring-inset sm:flex-row sm:items-center sm:justify-between sm:gap-4"
      >
        <div className="min-w-0">
          <p className="truncate font-medium">{incident.title}</p>
          <p className="truncate text-xs text-muted-foreground">
            {incident.projectName}
            {incident.serviceName && <> · {incident.serviceName}</>} · <time dateTime={incident.createdAt}>{date.format(new Date(incident.createdAt))}</time>
            {isDetectedFromLogs(incident.source) && <> · <SourceLabel source={incident.source} className="align-bottom" /></>}
          </p>
        </div>
        <div className="flex shrink-0 flex-wrap items-center gap-1.5">
          <OriginBadge origin={incident.origin} />
          <SeverityBadge severity={incident.severity} />
          <StatusBadge status={incident.status} />
        </div>
      </Link>
    </li>
  );
}
