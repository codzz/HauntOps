"use client";

import Link from "next/link";
import { useParams } from "next/navigation";
import { OriginBadge, SeverityBadge, StatusBadge } from "@/components/badges";
import { IncidentWorkspace } from "@/components/incident-workspace";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import type { Incident, Project } from "@/lib/types";
import { useApi } from "@/lib/use-api";

export default function IncidentDetailPage() {
  const { id } = useParams<{ id: string }>();
  const { data: incident, error, loading, reload } = useApi<Incident>(`/incidents/${id}`);
  const project = useApi<Project>(incident ? `/projects/${incident.projectId}` : null);

  if (loading && !incident) return <LoadingBlock />;
  if (error) return <ErrorBlock message={error} onRetry={reload} />;
  if (!incident) return null;

  return (
    <div className="space-y-6">
      <div className="space-y-2">
        <p className="text-sm text-muted-foreground">
          <Link href={`/projects/${incident.projectId}`} className="underline-offset-2 hover:underline">
            {incident.projectName}
          </Link>
        </p>
        <h1 className="text-2xl font-semibold tracking-tight">{incident.title}</h1>
        <div className="flex flex-wrap items-center gap-2">
          <OriginBadge origin={incident.origin} />
          <SeverityBadge severity={incident.severity} />
          <StatusBadge status={incident.status} />
        </div>
      </div>
      <IncidentWorkspace incident={incident} canDecide={project.data?.myRole === "Owner"} onIncidentChanged={reload} />
    </div>
  );
}