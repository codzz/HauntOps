import Link from "next/link";
import { OriginBadge, SeverityBadge, SourceLabel, StatusBadge } from "@/components/badges";
import { isDetectedFromLogs } from "@/lib/event-labels";
import type { Incident } from "@/lib/types";

const date = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric", hour: "2-digit", minute: "2-digit" });

interface IncidentRowProps {
  incident: Incident;
  /** Off inside a project's own page, where every row would repeat the same project name. */
  showProject?: boolean;
}

/**
 * One list row; the parent list draws the hairlines and must be a size container (`@container`): the row stacks its
 * labels under the title in a narrow card and puts them beside it when the card is wide.
 */
export function IncidentRow({ incident, showProject = true }: IncidentRowProps) {
  return (
    <li>
      <Link
        href={`/incidents/${incident.id}`}
        className="flex min-h-12 flex-col gap-2 px-4 py-2.5 transition-colors outline-none hover:bg-accent/50 focus-visible:bg-accent/50 focus-visible:ring-2 focus-visible:ring-ring/50 focus-visible:ring-inset @xl:flex-row @xl:items-center @xl:justify-between @xl:gap-4"
      >
        <div className="min-w-0">
          <p className="truncate font-medium">{incident.title}</p>
          <p className="truncate text-xs text-muted-foreground">
            {[showProject ? incident.projectName : null, incident.serviceName].filter(Boolean).map((part) => `${part} · `).join("")}
            <time dateTime={incident.createdAt}>{date.format(new Date(incident.createdAt))}</time>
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
