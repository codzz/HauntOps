"use client";

import { useParams } from "next/navigation";
import { Siren } from "lucide-react";
import { OriginBadge, SeverityBadge, SourceLabel, StatusBadge } from "@/components/badges";
import { IncidentWorkspace } from "@/components/incident-workspace";
import { Page } from "@/components/page";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { isDetectedFromLogs } from "@/lib/event-labels";
import type { Incident, Project } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const date = new Intl.DateTimeFormat(undefined, { dateStyle: "medium", timeStyle: "short" });

export default function IncidentDetailPage() {
  const { id } = useParams<{ id: string }>();
  const { data: incident, error, loading, reload } = useApi<Incident>(`/incidents/${id}`);
  const project = useApi<Project>(incident ? `/projects/${incident.projectId}` : null);

  const crumbs = [
    { label: "Incidents", href: "/incidents", icon: Siren },
    ...(incident ? [{ label: incident.projectName, href: `/projects/${incident.projectId}` }, { label: incident.title }] : []),
  ];

  return (
    <Page crumbs={crumbs} titleInBody>
      {loading && !incident && <LoadingBlock />}
      {error && <ErrorBlock message={error} onRetry={reload} />}
      {incident && (
        <div className="space-y-6">
          <div className="space-y-3">
            <h1 className="text-2xl leading-8 font-semibold tracking-tight text-balance">{incident.title}</h1>
            <div className="flex flex-wrap items-center gap-1.5">
              <StatusBadge status={incident.status} />
              <SeverityBadge severity={incident.severity} />
              <OriginBadge origin={incident.origin} />
              {isDetectedFromLogs(incident.source) ? (
                <span className="ml-1 inline-flex flex-wrap items-center gap-x-1 text-xs text-muted-foreground">
                  Reported {date.format(new Date(incident.createdAt))} ·
                  <SourceLabel source={incident.source} />
                </span>
              ) : (
                <span className="ml-1 text-xs text-muted-foreground">
                  Reported {date.format(new Date(incident.createdAt))} via {incident.source}
                </span>
              )}
            </div>
          </div>
          <IncidentWorkspace incident={incident} canDecide={project.data?.myRole === "Owner"} onIncidentChanged={reload} />
        </div>
      )}
    </Page>
  );
}
