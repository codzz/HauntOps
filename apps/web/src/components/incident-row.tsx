import Link from "next/link";
import { OriginBadge, SeverityBadge, StatusBadge } from "@/components/badges";
import type { Incident } from "@/lib/types";

export function IncidentRow({ incident }: { incident: Incident }) {
  return (
    <li>
      <Link
        href={`/incidents/${incident.id}`}
        className="flex flex-col gap-2 rounded-lg border p-4 transition-colors hover:bg-muted/50 sm:flex-row sm:items-center sm:justify-between"
      >
        <div className="min-w-0">
          <p className="truncate font-medium">{incident.title}</p>
          <p className="text-sm text-muted-foreground">
            {incident.projectName} · {new Date(incident.createdAt).toLocaleString()}
          </p>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <OriginBadge origin={incident.origin} />
          <SeverityBadge severity={incident.severity} />
          <StatusBadge status={incident.status} />
        </div>
      </Link>
    </li>
  );
}
