"use client";

import Link from "next/link";
import { Suspense, useState } from "react";
import { useRouter, useSearchParams } from "next/navigation";
import { Blocks, Plus } from "lucide-react";
import { IntegrationCard } from "@/components/integration-card";
import { DEPLOYMENT_KINDS, DeploymentIntegrationCard, deploymentShownFor, type DeploymentKind } from "@/components/deployment-integration-card";
import { SOURCE_KINDS, SourceIntegrationCard, type SourceKind } from "@/components/source-integration-card";
import { Page, Section } from "@/components/page";
import { EmptyBlock, ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import type { AppConfig, IntegrationItem, IntegrationKind, IntegrationList, Project, RepositoryKind } from "@/lib/types";
import { useApi } from "@/lib/use-api";

// Only the source-control integration of the project's repository host is shown; GitHub also when no repository is set.
function shownFor(kind: IntegrationKind, repository: RepositoryKind): boolean {
  if (kind === "GitLab") return repository === "GitLab";
  if (kind === "AzureDevOps") return repository === "AzureDevOps";
  if (kind === "GitHub") return !["GitLab", "AzureDevOps"].includes(repository);
  return kind === "Jira" || kind === "Slack";
}

function ProjectIntegrations({ project }: { project: Project }) {
  const [version, setVersion] = useState(0);
  const list = useApi<IntegrationList>(`/projects/${project.id}/integrations`, version);
  if (list.loading && !list.data) return <LoadingBlock rows={2} />;
  if (list.error) return <ErrorBlock message={list.error} onRetry={list.reload} />;
  if (!list.data) return null;
  return (
    <div className="space-y-4">
      {!list.data.credentialStorageAvailable && (
        <Alert role="alert">
          <AlertDescription>{list.data.credentialStorageProblem} Integrations can be viewed but not saved until it is set.</AlertDescription>
        </Alert>
      )}
      <div className="grid gap-4 lg:grid-cols-3">
        {list.data.items.filter((item) => shownFor(item.kind, project.repositoryKind)).map((item) => (
          <IntegrationCard key={`${item.kind}-${version}`} projectId={project.id} item={item} canManage={project.myRole === "Owner"}
                           storageAvailable={list.data!.credentialStorageAvailable} onChanged={() => setVersion((v) => v + 1)}
                           repositoryKind={project.repositoryKind} />
        ))}
      </div>
      <section className="space-y-3" aria-labelledby="sources-heading">
        <div className="space-y-1">
          <h3 id="sources-heading" className="text-sm font-semibold">Logs and metrics</h3>
          <p className="max-w-[70ch] text-muted-foreground">
            Investigations read the incident&apos;s time window from these sources, alongside logs sent to the log ingestion API.
            HauntOps only reads. A server on a private network is reached only when the installation sets HAUNTOPS_ALLOW_PRIVATE_HOSTS=true.
          </p>
        </div>
        <div className="grid gap-4 lg:grid-cols-2">
          {list.data.items.filter((item): item is IntegrationItem & { kind: SourceKind } => SOURCE_KINDS.includes(item.kind as SourceKind)).map((item) => (
            <SourceIntegrationCard key={`${item.kind}-${version}`} projectId={project.id} item={item} canManage={project.myRole === "Owner"}
                                   storageAvailable={list.data!.credentialStorageAvailable} onChanged={() => setVersion((v) => v + 1)} />
          ))}
        </div>
      </section>
      <section className="space-y-3" aria-labelledby="cicd-heading">
        <div className="space-y-1">
          <h3 id="cicd-heading" className="text-sm font-semibold">CI/CD</h3>
          <p className="max-w-[70ch] text-muted-foreground">
            Investigations read deployment and pipeline runs from the day before an incident, so a release just before it is weighed as
            evidence. HauntOps only reads.
          </p>
        </div>
        <div className="grid gap-4 lg:grid-cols-2">
          {list.data.items
            .filter((item): item is IntegrationItem & { kind: DeploymentKind } =>
              DEPLOYMENT_KINDS.includes(item.kind as DeploymentKind) && deploymentShownFor(item.kind as DeploymentKind, project.repositoryKind))
            .map((item) => (
              <DeploymentIntegrationCard key={`${item.kind}-${version}`} projectId={project.id} item={item} canManage={project.myRole === "Owner"}
                                         storageAvailable={list.data!.credentialStorageAvailable} onChanged={() => setVersion((v) => v + 1)} />
            ))}
        </div>
      </section>
    </div>
  );
}

export default function IntegrationsPage() {
  return (
    <Suspense fallback={<LoadingBlock rows={2} />}>
      <IntegrationsContent />
    </Suspense>
  );
}

// ?projectId=<id> opens that project, so links from a project page or the setup wizard land on the right one.
function IntegrationsContent() {
  const router = useRouter();
  const projects = useApi<Project[]>("/projects");
  const config = useApi<AppConfig>("/config");
  const [selected, setSelected] = useState<string>(useSearchParams().get("projectId") ?? "");
  const project = projects.data?.find((p) => p.id === selected) ?? projects.data?.[0] ?? null;
  const projectItems = (projects.data ?? []).map((p) => ({ value: p.id, label: p.name }));

  return (
    <Page crumbs={[{ label: "Integrations", icon: Blocks }]}>
    <div className="space-y-10">
      <p className="max-w-[70ch] text-muted-foreground">
        Integrations are optional: a repository and a manually submitted incident are enough to investigate. Credentials are
        encrypted before they are stored and never shown again. Logs arrive through the log ingestion API (docs/log-ingestion.md) or are read from Loki, Elastic or Azure Monitor.
      </p>

      <Card>
        <CardHeader><CardTitle>AI model provider</CardTitle></CardHeader>
        <CardContent className="space-y-1 text-sm">
          {config.data ? (
            <p>
              Mode: <Badge variant="outline">{config.data.modelMode === "live" ? "Live hosted model" : "Recorded replay"}</Badge>
            </p>
          ) : config.error ? <ErrorBlock message={config.error} /> : <LoadingBlock rows={1} />}
          <p className="text-muted-foreground">
            Administrators choose the provider (OpenAI, Anthropic, Azure OpenAI, Gemini, OpenRouter, a local Ollama or any
            OpenAI-compatible server), the model and the key in Settings. Replay mode uses recorded runs only and sends nothing to a provider.
          </p>
          <Link href="/settings#model" className="inline-block font-medium underline underline-offset-2">Change the model in Settings</Link>
        </CardContent>
      </Card>

      {projects.loading && !projects.data && <LoadingBlock rows={2} />}
      {projects.error && <ErrorBlock message={projects.error} onRetry={projects.reload} />}
      {projects.data && projects.data.length === 0 && (
        <EmptyBlock title="No projects yet" description="Integrations belong to a project. Create one first." actionHref="/projects/new" actionLabel="Create a project" actionIcon={Plus} />
      )}
      {project && (
        <Section
          title="Project connections"
          description="Source control (GitHub, GitHub Enterprise, GitLab or Azure DevOps), Jira, Slack, the log and metric sources and CI/CD are configured per project. Only project owners can change them."
          action={
            <div className="flex items-center gap-2">
              <Label htmlFor="integration-project" className="text-muted-foreground">Project</Label>
              <Select items={projectItems} value={project.id} onValueChange={(v) => { if (v) { setSelected(v); router.replace(`/integrations?projectId=${v}`, { scroll: false }); } }}>
                <SelectTrigger id="integration-project" className="w-64 max-w-full">
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  {projectItems.map((i) => <SelectItem key={i.value} value={i.value}>{i.label}</SelectItem>)}
                </SelectContent>
              </Select>
            </div>
          }
        >
          <ProjectIntegrations key={project.id} project={project} />
        </Section>
      )}

    </div>
    </Page>
  );
}
