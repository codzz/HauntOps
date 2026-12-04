"use client";

import Link from "next/link";
import { useState } from "react";
import { useParams } from "next/navigation";
import { OriginBadge } from "@/components/badges";
import { IncidentRow } from "@/components/incident-row";
import { IngestionCard } from "@/components/ingestion-card";
import { AuditCard } from "@/components/audit-card";
import { DiscoveryCard } from "@/components/discovery-card";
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
  const [servicesVersion, setServicesVersion] = useState(0);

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
        </CardContent>
      </Card>

      <DiscoveryCard project={p} onServicesChanged={() => setServicesVersion((v) => v + 1)} />

      <ServicesCard projectId={p.id} myRole={p.myRole} refreshKey={servicesVersion} />
      <MembersCard projectId={p.id} myRole={p.myRole} myUserId={me.data?.id ?? null} />
      {p.myRole === "Owner" && <IngestionCard projectId={p.id} />}
      {p.myRole === "Owner" && <AuditCard projectId={p.id} />}

      <section className="space-y-3">
        <h2 className="text-lg font-medium">Recent incidents</h2>
        {incidents.loading && <LoadingBlock rows={2} />}
        {incidents.error && <ErrorBlock message={incidents.error} onRetry={incidents.reload} />}
        {incidents.data && incidents.data.items.length === 0 && (
          <EmptyBlock title="No incidents in this project" description="Submit one to start an investigation." actionHref={`/incidents/new?projectId=${p.id}`} actionLabel="Create incident" />
        )}
        {incidents.data && incidents.data.items.length > 0 && (
          <ul className="divide-y overflow-hidden rounded-lg border">{incidents.data.items.map((i) => <IncidentRow key={i.id} incident={i} />)}</ul>
        )}
      </section>
    </div>
  );
}
