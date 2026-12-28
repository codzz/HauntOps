"use client";

import Link from "next/link";
import { useState } from "react";
import { useParams } from "next/navigation";
import { Plus, ScrollText, Siren } from "lucide-react";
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
import { DetailTable, Page, SectionBar } from "@/components/page";
import { ServicesCard } from "@/components/services-card";
import { EmptyBlock, ErrorBlock, LoadingBlock } from "@/components/states";
import { buttonVariants } from "@/components/ui/button";
import type { IncidentList, Project, User } from "@/lib/types";

/** The sections of a project page the reader can jump to; owner-only ones appear for owners. */
function sections(p: Project) {
  return [
    { id: "incidents", label: "Incidents" },
    { id: "repository", label: "Repository" },
    { id: "services", label: "Services" },
    { id: "detection", label: "Detection" },
    ...(p.myRole ? [{ id: "model", label: "AI model" }, { id: "notifications", label: "Notifications" }] : []),
    ...(p.myRole === "Owner" ? [{ id: "ingestion", label: "Log ingestion" }, { id: "settings", label: "Settings" }, { id: "audit", label: "Audit log" }] : []),
  ];
}

/** A jump target: keeps the section clear of the sticky bars when scrolled to. */
function Anchor({ id, children }: { id: string; children: React.ReactNode }) {
  return <div id={id} className="scroll-mt-28">{children}</div>;
}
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
      crumbs={[{ label: "Projects", href: "/projects" }, ...(p ? [{ label: p.name }] : [{ label: "Project" }])]}
      extra={p && <OriginBadge origin={p.origin} />}
      actions={
        p && (
          <span className="flex items-center gap-2">
            <Link href={`/projects/${p.id}/logs`} data-slot="button" className={buttonVariants({ variant: "outline", className: "px-3" })}>
              <ScrollText aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              Logs
            </Link>
            <Link href={`/incidents/new?projectId=${p.id}`} data-slot="button" className={buttonVariants({ className: "px-3" })}>
              <Plus aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              Create incident
            </Link>
          </span>
        )
      }
    >
      {project.loading && !p && <LoadingBlock />}
      {project.error && <ErrorBlock message={project.error} onRetry={project.reload} />}
      {p && (
        <div className="space-y-6">
          {p.description && <p className="-mt-2 max-w-[72ch] text-[15px] leading-6 text-muted-foreground">{p.description}</p>}
          <SectionBar sections={sections(p)} />
          <div className="grid gap-6 xl:grid-cols-[minmax(0,1fr)_21rem]">
            {/* Properties rail, like an issue tracker's detail panel: first in reading order, beside the cards from xl. */}
            <aside aria-label="Project details" className="grid content-start items-start gap-6 md:grid-cols-2 xl:order-last xl:grid-cols-1 xl:self-start">
              <section className="overflow-hidden rounded-card border bg-card">
                <h2 className="border-b px-5 pt-3.5 pb-3 text-base font-bold tracking-[-0.01em]">Details</h2>
                <DetailTable
                  rows={[
                    { label: "Repository", value: p.repositoryUrl ? <span className="break-all">{p.repositoryUrl.replace(/^https?:\/\//, "")}</span> : "Not connected" },
                    { label: "Branch", value: <span className="font-mono text-[13px]">{p.defaultBranch}</span> },
                    { label: "Languages", value: p.languages.length > 0 ? p.languages.join(", ") : "Not discovered" },
                    { label: "Open", value: `${p.openIncidents} incident${p.openIncidents === 1 ? "" : "s"}` },
                    { label: "Your role", value: p.myRole ?? "None" },
                  ]}
                />
              </section>
              <MembersCard projectId={p.id} myRole={p.myRole} myUserId={me.data?.id ?? null} />
            </aside>
            <div className="min-w-0 space-y-6">
              <section id="incidents" aria-label="Recent incidents" className="scroll-mt-28 overflow-hidden rounded-card border bg-card">
                <div className="flex flex-wrap items-start justify-between gap-3 border-b px-5 pt-3.5 pb-3">
                  <div>
                    <h2 className="text-base leading-6 font-bold tracking-[-0.01em]">Recent incidents</h2>
                    {hasIncidents && (
                      <p className="mt-0.5 text-[13px] text-muted-foreground">
                        {incidents.data!.items.length} of {incidents.data!.total} incident{incidents.data!.total === 1 ? "" : "s"}
                      </p>
                    )}
                  </div>
                  {hasIncidents && (
                    <Link href={`/incidents?projectId=${p.id}`} data-slot="button" className={buttonVariants({ variant: "outline", size: "sm" })}>
                      <Siren aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                      View all incidents
                    </Link>
                  )}
                </div>
                {incidents.loading && !incidents.data && <div className="p-5"><LoadingBlock rows={2} /></div>}
                {incidents.error && <div className="p-5"><ErrorBlock message={incidents.error} onRetry={incidents.reload} /></div>}
                {incidents.data && incidents.data.items.length === 0 && (
                  <div className="p-5">
                    <EmptyBlock title="No incidents in this project" description="Submit one to start an investigation." actionHref={`/incidents/new?projectId=${p.id}`} actionLabel="Create incident" actionIcon={Plus} />
                  </div>
                )}
                {incidents.data && incidents.data.items.length > 0 && (
                  <ul className="@container divide-y divide-border/70 [&_a]:px-5">{incidents.data.items.map((i) => <IncidentRow key={i.id} incident={i} showProject={false} />)}</ul>
                )}
              </section>
              <Anchor id="repository"><DiscoveryCard project={p} onServicesChanged={() => setServicesVersion((v) => v + 1)} /></Anchor>
              <Anchor id="services"><ServicesCard projectId={p.id} myRole={p.myRole} refreshKey={servicesVersion} /></Anchor>
              <Anchor id="detection"><DetectionCard projectId={p.id} myRole={p.myRole} projectOrigin={p.origin} autoInvestigate={p.autoInvestigate} /></Anchor>
              {p.myRole && (
                <Anchor id="model">
                  <div className="space-y-6">
                    <ProjectModelCard project={p} onChanged={() => project.reload()} />
                    <ModelUsageCard projectId={p.id} />
                  </div>
                </Anchor>
              )}
              {p.myRole && <Anchor id="notifications"><ProjectNotificationsCard projectId={p.id} isOwner={p.myRole === "Owner"} /></Anchor>}
              {p.myRole === "Owner" && <Anchor id="ingestion"><IngestionCard projectId={p.id} /></Anchor>}
              {p.myRole === "Owner" && <Anchor id="settings"><ProjectSettingsCard key={p.id} project={p} onSaved={() => project.reload()} /></Anchor>}
              {p.myRole === "Owner" && <Anchor id="audit"><AuditCard projectId={p.id} /></Anchor>}
            </div>

          </div>
        </div>
      )}
    </Page>
  );
}
