"use client";

import Link from "next/link";
import { useParams } from "next/navigation";
import { OriginBadge } from "@/components/badges";
import { IncidentRow } from "@/components/incident-row";
import { MembersCard } from "@/components/members-card";
import { ServicesCard } from "@/components/services-card";
import { EmptyBlock, ErrorBlock, LoadingBlock } from "@/components/states";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import type { IncidentList, Project, User } from "@/lib/types";
import { useApi } from "@/lib/use-api";

export default function ProjectDetailPage() {
  const { id } = useParams<{ id: string }>();
  const project = useApi<Project>(`/projects/${id}`);
  const incidents = useApi<IncidentList>(`/incidents?projectId=${id}&take=10`);
  const me = useApi<User>("/auth/me");

  if (project.loading) return <LoadingBlock />;
  if (project.error) return <ErrorBlock message={project.error} onRetry={project.reload} />;
  if (!project.data) return null;
  const p = project.data;

  return (
    <div className="space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <h1 className="flex flex-wrap items-center gap-2 text-2xl font-semibold tracking-tight">
          {p.name} <OriginBadge origin={p.origin} />
        </h1>
        <Link href={`/incidents/new?projectId=${p.id}`}>
          <Button>Create incident</Button>
        </Link>
      </div>

      <Card>
        <CardHeader>
          <CardTitle>Details</CardTitle>
        </CardHeader>
        <CardContent className="space-y-1 text-sm">
          {p.description && <p>{p.description}</p>}
          <p>Default branch: {p.defaultBranch}</p>
          <p>Repository: {p.repositoryUrl ?? "not connected"}</p>
          <p>Last discovery: {p.lastDiscoveryAt ? new Date(p.lastDiscoveryAt).toLocaleString() : "not run yet"}</p>
          <p className="text-muted-foreground">
            Languages and frameworks appear here after repository discovery. No discovery has run for this project.
          </p>
        </CardContent>
      </Card>

      <ServicesCard projectId={p.id} myRole={p.myRole} />
      <MembersCard projectId={p.id} myRole={p.myRole} myUserId={me.data?.id ?? null} />

      <section className="space-y-3">
        <h2 className="text-lg font-medium">Recent incidents</h2>
        {incidents.loading && <LoadingBlock rows={2} />}
        {incidents.error && <ErrorBlock message={incidents.error} onRetry={incidents.reload} />}
        {incidents.data && incidents.data.items.length === 0 && (
          <EmptyBlock title="No incidents in this project" description="Submit one to start an investigation." actionHref={`/incidents/new?projectId=${p.id}`} actionLabel="Create incident" />
        )}
        {incidents.data && incidents.data.items.length > 0 && (
          <ul className="space-y-2">{incidents.data.items.map((i) => <IncidentRow key={i.id} incident={i} />)}</ul>
        )}
      </section>
    </div>
  );
}
