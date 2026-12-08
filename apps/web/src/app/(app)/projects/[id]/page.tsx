"use client";

import Link from "next/link";
import { useState } from "react";
import { useParams } from "next/navigation";
import { FolderKanban, Plus, Siren } from "lucide-react";
import { OriginBadge } from "@/components/badges";
import { IncidentRow } from "@/components/incident-row";
import { IngestionCard } from "@/components/ingestion-card";
import { AuditCard } from "@/components/audit-card";
import { DetectionCard } from "@/components/detection-card";
import { DiscoveryCard } from "@/components/discovery-card";
import { MembersCard } from "@/components/members-card";
import { ModelUsageCard } from "@/components/model-usage-card";
import { ProjectNotificationsCard } from "@/components/notification-settings";
import { ProjectModelCard } from "@/components/project-model-card";
import { ProjectSettingsCard } from "@/components/project-settings-card";
import { Facts, Page, Section } from "@/components/page";
import { ServicesCard } from "@/components/services-card";
import { EmptyBlock, ErrorBlock, LoadingBlock } from "@/components/states";
import { buttonVariants } from "@/components/ui/button";
import type { IncidentList, Project, User } from "@/lib/types";
import { useApi } from "@/lib/use-api";

export default function ProjectDetailPage() {
  const { id } = useParams<{ id: string }>();
  const project = useApi<Project>(`/projects/${id}`);
  const incidents = useApi<IncidentList>(`/incidents?projectId=${id}&take=10`);
  const me = useApi<User>("/auth/me");
  const [servicesVersion, setServicesVersion] = useState(0);
  const p = project.data;
  const hasIncidents = !!incidents.data && incidents.data.total > 0;

  return (
    <Page
      crumbs={[{ label: "Projects", href: "/projects", icon: FolderKanban }, ...(p ? [{ label: p.name }] : [{ label: "Project" }])]}
      extra={p && <OriginBadge origin={p.origin} className="ml-2" />}
      actions={
        p && (
          <Link href={`/incidents/new?projectId=${p.id}`} data-slot="button" className={buttonVariants({ className: "px-3" })}>
            <Plus aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            Create incident
          </Link>
        )
      }
    >
      {project.loading && !p && <LoadingBlock />}
      {project.error && <ErrorBlock message={project.error} onRetry={project.reload} />}
      {p && (
        <div className="grid gap-8 lg:grid-cols-[minmax(0,1fr)_18rem]">
          <div className="min-w-0 space-y-8">
            <Section
              title="Recent incidents"
              description={hasIncidents && `${incidents.data!.items.length} of ${incidents.data!.total} incident${incidents.data!.total === 1 ? "" : "s"}`}
              action={
                hasIncidents && (
                  <Link href={`/incidents?projectId=${p.id}`} data-slot="button" className={buttonVariants({ variant: "outline", size: "sm" })}>
                    <Siren aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                    View all incidents
                  </Link>
                )
              }
            >
              {incidents.loading && !incidents.data && <LoadingBlock rows={2} />}
              {incidents.error && <ErrorBlock message={incidents.error} onRetry={incidents.reload} />}
              {incidents.data && incidents.data.items.length === 0 && (
                <EmptyBlock title="No incidents in this project" description="Submit one to start an investigation." actionHref={`/incidents/new?projectId=${p.id}`} actionLabel="Create incident" actionIcon={Plus} />
              )}
              {incidents.data && incidents.data.items.length > 0 && (
                <ul className="divide-y overflow-hidden rounded-lg border bg-card">{incidents.data.items.map((i) => <IncidentRow key={i.id} incident={i} />)}</ul>
              )}
            </Section>
            <DiscoveryCard project={p} onServicesChanged={() => setServicesVersion((v) => v + 1)} />
            <ServicesCard projectId={p.id} myRole={p.myRole} refreshKey={servicesVersion} />
            <DetectionCard projectId={p.id} myRole={p.myRole} projectOrigin={p.origin} autoInvestigate={p.autoInvestigate} />
            {p.myRole && <ProjectModelCard project={p} onChanged={() => project.reload()} />}
            {p.myRole && <ModelUsageCard projectId={p.id} />}
            {p.myRole && <ProjectNotificationsCard projectId={p.id} isOwner={p.myRole === "Owner"} />}
            {p.myRole === "Owner" && <IngestionCard projectId={p.id} />}
            {p.myRole === "Owner" && <ProjectSettingsCard key={p.id} project={p} onSaved={() => project.reload()} />}
            {p.myRole === "Owner" && <AuditCard projectId={p.id} />}
          </div>

          {/* Properties rail, like an issue tracker's detail panel. */}
          <aside aria-label="Project details" className="space-y-6 lg:sticky lg:top-20 lg:self-start">
            <div className="space-y-3 rounded-lg border bg-card p-4">
              <h2 className="text-sm font-semibold">Details</h2>
              {p.description && <p className="text-muted-foreground">{p.description}</p>}
              <Facts
                className="grid-cols-[6rem_1fr]"
                items={[
                  { label: "Repository", value: p.repositoryUrl ?? "Not connected" },
                  { label: "Branch", value: p.defaultBranch },
                  { label: "Languages", value: p.languages.length > 0 ? p.languages.join(", ") : "Not discovered" },
                  { label: "Open", value: `${p.openIncidents} incident${p.openIncidents === 1 ? "" : "s"}` },
                  { label: "Your role", value: p.myRole ?? "None" },
                ]}
              />
            </div>
            <MembersCard projectId={p.id} myRole={p.myRole} myUserId={me.data?.id ?? null} />
          </aside>
        </div>
      )}
    </Page>
  );
}
