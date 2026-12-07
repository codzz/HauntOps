"use client";

import { useEffect, useState } from "react";
import { Plus, ScanSearch } from "lucide-react";
import { OriginBadge } from "@/components/badges";
import { Facts } from "@/components/page";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardAction, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Separator } from "@/components/ui/separator";
import { ApiError, api } from "@/lib/api";
import type { Detection, Discovery, Project, RepositoryKind, Service } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { cn } from "@/lib/utils";

const KIND_LABELS: Record<RepositoryKind, string> = {
  None: "not connected",
  Local: "local repository on the worker",
  GitHub: "GitHub",
  GitHubEnterprise: "GitHub Enterprise",
  GitLab: "GitLab",
  AzureDevOps: "Azure DevOps",
  Unsupported: "unsupported host",
};

/** Fixed palette for the language bar; colours only separate segments, the labels carry the meaning. */
const LANGUAGE_COLOURS = ["bg-primary", "bg-chart-2", "bg-chart-3", "bg-chart-4", "bg-chart-5", "bg-muted-foreground"];

function Group({ title, children, className }: { title: string; children: React.ReactNode; className?: string }) {
  return (
    <div className={cn("space-y-2", className)}>
      <h3 className="text-xs font-medium uppercase tracking-wide text-muted-foreground">{title}</h3>
      {children}
    </div>
  );
}

function DetectionList({ label, items }: { label: string; items: Detection[] }) {
  return (
    <div className="space-y-1.5">
      <dt className="text-xs font-medium uppercase tracking-wide text-muted-foreground">{label}</dt>
      <dd>
        {items.length === 0 ? (
          <span className="text-muted-foreground">None detected</span>
        ) : (
          <ul className="space-y-1.5">
            {items.map((d) => (
              <li key={`${d.name}:${d.language ?? ""}`}>
                <span className="font-medium">{d.name}</span>
                {d.language && <span className="text-muted-foreground"> ({d.language})</span>}
                <span className="block text-xs text-muted-foreground">from {d.detectedBy.map((s) => `${s.path} (${s.rule})`).join("; ")}</span>
              </li>
            ))}
          </ul>
        )}
      </dd>
    </div>
  );
}

/**
 * Repository and discovery results for one project. Shows only what the worker stored; while a run is queued or
 * running it re-fetches the stored record every two seconds instead of animating progress.
 */
export function DiscoveryCard({ project, onServicesChanged }: { project: Project; onServicesChanged: () => void }) {
  const [tick, setTick] = useState(0);
  const discovery = useApi<Discovery | null>(`/projects/${project.id}/discovery`, tick);
  const services = useApi<Service[]>(`/projects/${project.id}/services`, tick);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const d = discovery.data;
  const active = d?.status === "Queued" || d?.status === "Running";
  const connected = project.repositoryKind !== "None";

  useEffect(() => {
    if (!active) return;
    const timer = setInterval(() => setTick((t) => t + 1), 2000);
    return () => clearInterval(timer);
  }, [active]);

  async function run() {
    setBusy(true);
    setError(null);
    try {
      await api(`/projects/${project.id}/discover`, { method: "POST" });
      setTick((t) => t + 1);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Could not start discovery.");
    } finally {
      setBusy(false);
    }
  }

  async function addService(name: string, language: string, path: string) {
    setError(null);
    try {
      await api(`/projects/${project.id}/services`, { method: "POST", body: JSON.stringify({ name, language, path: path || null }) });
      setTick((t) => t + 1);
      onServicesChanged();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Could not add the service.");
    }
  }

  const known = new Set((services.data ?? []).map((s) => s.name.toLowerCase()));
  const r = d?.status === "Completed" ? d.result : null;

  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex flex-wrap items-center gap-2">
          Repository and discovery {project.origin !== "Live" && <OriginBadge origin={project.origin} />}
        </CardTitle>
        <CardDescription>Languages, frameworks, build and test tools found in the repository.</CardDescription>
        {connected && (
          <CardAction>
            <Button variant={d ? "outline" : "default"} onClick={() => void run()} disabled={busy || active}>
              <ScanSearch aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              {active ? "Discovery in progress" : d ? "Run discovery again" : "Run discovery"}
            </Button>
          </CardAction>
        )}
      </CardHeader>
      <CardContent className="space-y-5">
        <Facts
          items={[
            {
              label: "Repository",
              value: (
                <>
                  <span className="break-all">{project.repositoryUrl ?? "Not connected"}</span>{" "}
                  <span className="text-muted-foreground">({KIND_LABELS[project.repositoryKind]})</span>
                </>
              ),
            },
            { label: "Default branch", value: <code className="text-xs">{project.defaultBranch}</code> },
            ...(d
              ? [{
                  label: "Latest run",
                  value: (
                    <span aria-live="polite" className="inline-flex flex-wrap items-center gap-x-2 gap-y-1">
                      <Badge variant={d.status === "Failed" ? "destructive" : "outline"}>{d.status}</Badge>
                      <span className="text-muted-foreground">
                        {d.status === "Queued" && "Waiting for a worker to pick it up."}
                        {d.status === "Running" && `A worker is scanning the repository (attempt ${d.attempts}).`}
                        {d.completedAt && `Finished ${new Date(d.completedAt).toLocaleString()}.`}
                      </span>
                    </span>
                  ),
                }]
              : []),
          ]}
        />
        {project.origin === "Demo" && project.repositoryKind === "Local" && (
          <p className="rounded-md border border-dashed bg-muted/40 px-3 py-2 text-muted-foreground">
            This repository is a demo fixture built from committed snapshots (DEMO DATA), not a live codebase.
          </p>
        )}

        {!connected && <p className="text-muted-foreground">Connect a repository to discover its languages, frameworks, build and test tools.</p>}
        {discovery.loading && !discovery.data && <LoadingBlock rows={1} />}
        {discovery.error && <ErrorBlock message={discovery.error} onRetry={discovery.reload} />}
        {connected && !discovery.loading && !discovery.error && !d && <p className="text-muted-foreground">Discovery has not run for this project yet.</p>}
        {d?.status === "Failed" && (
          <Alert variant="destructive" role="alert">
            <AlertTitle>Discovery failed</AlertTitle>
            <AlertDescription>{d.error ?? "No reason was recorded."}</AlertDescription>
          </Alert>
        )}

        {r && (
          <>
            <Separator />
            <p className="text-muted-foreground">
              Scanned <span className="tabular-nums text-foreground">{r.filesScanned}</span> files at commit <code className="text-xs text-foreground">{r.commit.slice(0, 12)}</code> on {r.defaultBranch}
              {r.truncated && " (listing truncated)"}.
            </p>

            <Group title="Languages">
              {r.languages.length === 0 ? (
                <p className="text-muted-foreground">No source files in a recognised language.</p>
              ) : (
                <>
                  <div aria-hidden className="flex h-2 overflow-hidden rounded-full bg-muted">
                    {r.languages.map((l, i) => (
                      <span key={l.name} className={LANGUAGE_COLOURS[i % LANGUAGE_COLOURS.length]} style={{ width: `${l.percent}%` }} />
                    ))}
                  </div>
                  <ul className="flex flex-wrap gap-x-4 gap-y-1.5" aria-label="Detected languages">
                    {r.languages.map((l, i) => (
                      <li key={l.name} className="flex items-center gap-1.5">
                        <span aria-hidden className={cn("size-2 rounded-full", LANGUAGE_COLOURS[i % LANGUAGE_COLOURS.length])} />
                        <span className="font-medium">{l.name}</span>
                        <span className="tabular-nums text-muted-foreground">{l.percent}% · {l.files} files</span>
                      </li>
                    ))}
                  </ul>
                </>
              )}
            </Group>

            {r.analysisSupport.length > 0 && (
              <Group title="Code analysis">
                <ul aria-label="Code analysis support" className="space-y-1">
                  {r.analysisSupport.map((a) => (
                    <li key={a.language} className="flex items-baseline gap-2">
                      <span aria-hidden className={cn("size-1.5 shrink-0 translate-y-[-1px] rounded-full", a.supported ? "bg-success" : "bg-muted-foreground/50")} />
                      <span>
                        <span className="font-medium">{a.language}</span>: {a.supported ? "supported" : "not supported"}
                        <span className="text-muted-foreground"> · {a.note}</span>
                      </span>
                    </li>
                  ))}
                </ul>
              </Group>
            )}

            <dl className="grid gap-5 sm:grid-cols-2">
              <DetectionList label="Frameworks" items={r.frameworks} />
              <DetectionList label="Build tools" items={r.buildTools} />
              <DetectionList label="Test frameworks" items={r.testFrameworks} />
              <DetectionList label="Entry points" items={r.entryPoints} />
            </dl>

            <Group title="Modules">
              {r.modules.length === 0 ? (
                <p className="text-muted-foreground">No buildable modules found.</p>
              ) : (
                <ul aria-label="Discovered modules" className="divide-y rounded-md border">
                  {r.modules.map((m) => (
                    <li key={`${m.path}:${m.name}`} className="flex flex-wrap items-center justify-between gap-2 px-3 py-2">
                      <span className="min-w-0">
                        <span className="font-medium">{m.name}</span>
                        <span className="block text-xs text-muted-foreground">
                          {m.language}{m.buildTool && ` · ${m.buildTool}`} · <code>{m.path || "(repository root)"}</code>
                        </span>
                      </span>
                      {project.myRole === "Owner" && (known.has(m.name.toLowerCase()) ? (
                        <span className="text-xs text-muted-foreground">Registered as a service</span>
                      ) : (
                        <Button variant="outline" size="sm" onClick={() => void addService(m.name, m.language, m.path)}>
                          <Plus aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                          Add as service
                        </Button>
                      ))}
                    </li>
                  ))}
                </ul>
              )}
            </Group>

            {r.dependencyManifests.length > 0 && (
              <Group title="Dependency manifests">
                <ul className="flex flex-wrap gap-1.5">
                  {r.dependencyManifests.map((m) => (
                    <li key={m.path}><code className="rounded bg-muted px-1.5 py-0.5 text-xs">{m.path}</code></li>
                  ))}
                </ul>
              </Group>
            )}

            {r.limitations.length > 0 && (
              <Group title="Limitations">
                <ul className="list-disc space-y-0.5 pl-5 text-muted-foreground">
                  {r.limitations.map((l) => <li key={l}>{l}</li>)}
                </ul>
              </Group>
            )}
          </>
        )}
        {error && <Alert variant="destructive" role="alert"><AlertDescription>{error}</AlertDescription></Alert>}
      </CardContent>
    </Card>
  );
}
