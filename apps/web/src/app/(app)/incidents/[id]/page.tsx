"use client";

import Link from "next/link";
import { useParams } from "next/navigation";
import { OriginBadge, SeverityBadge, StatusBadge } from "@/components/badges";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import type { Incident } from "@/lib/types";
import { useApi } from "@/lib/use-api";

export default function IncidentDetailPage() {
  const { id } = useParams<{ id: string }>();
  const { data: incident, error, loading, reload } = useApi<Incident>(`/incidents/${id}`);

  if (loading) return <LoadingBlock />;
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

      <Card>
        <CardHeader>
          <CardTitle>Summary</CardTitle>
        </CardHeader>
        <CardContent className="space-y-3 text-sm">
          <p className="whitespace-pre-wrap">{incident.description}</p>
          <dl className="grid gap-1 text-muted-foreground sm:grid-cols-2">
            <div>Source: {incident.source}</div>
            <div>Received: {new Date(incident.createdAt).toLocaleString()}</div>
            <div>Occurred: {incident.occurredAt ? new Date(incident.occurredAt).toLocaleString() : "not provided"}</div>
          </dl>
        </CardContent>
      </Card>

      <Card>
        <CardHeader>
          <CardTitle>Investigation</CardTitle>
        </CardHeader>
        <CardContent className="space-y-3 text-sm">
          <p className="text-muted-foreground">
            No investigation has run for this incident. The timeline, evidence, root cause analysis, report and proposed
            actions appear here once an investigation produces real events.
          </p>
          <Button disabled title="The investigation engine is not connected yet">
            Investigate
          </Button>
          <p className="text-xs text-muted-foreground">The Investigate action is disabled until the investigation engine is available.</p>
        </CardContent>
      </Card>
    </div>
  );
}
