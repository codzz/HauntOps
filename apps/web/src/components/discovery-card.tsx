"use client";

import { useEffect, useState } from "react";
import { OriginBadge } from "@/components/badges";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { ApiError, api } from "@/lib/api";
import type { Detection, Discovery, Project, RepositoryKind, Service } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const KIND_LABELS: Record<RepositoryKind, string> = {
  None: "not connected",
  Local: "local repository on the worker",
  GitHub: "GitHub",
  Unsupported: "unsupported host",
};

function DetectionList({ label, items }: { label: string; items: Detection[] }) {
  return (
    <div>
      <dt className="font-medium">{label}</dt>
      <dd className="text-muted-foreground">
        {items.length === 0 ? (
          "none detected"
        ) : (
          <ul className="space-y-0.5">
            {items.map((d) => (
              <li key={`${d.name}:${d.language ?? ""}`}>
                <span className="text-foreground">{d.name}</span>
                {d.language && <span> ({d.language})</span>}
                <span className="text-xs"> · from {d.detectedBy.map((s) => `${s.path} (${s.rule})`).join("; ")}</span>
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
      </CardHeader>
      <CardContent className="space-y-4 text-sm">
        <div className="space-y-1">
          <p>Repository: {project.repositoryUrl ?? "not connected"} <span className="text-muted-foreground">({KIND_LABELS[project.repositoryKind]})</span></p>
          <p>Default branch: {project.defaultBranch}</p>
          {project.origin === "Demo" && project.repositoryKind === "Local" && (
            <p className="text-muted-foreground">This repository is a demo fixture built from committed snapshots (DEMO DATA), not a live codebase.</p>
          )}
        </div>

        {!connected && <p className="text-muted-foreground">Connect a repository to discover its languages, frameworks, build and test tools.</p>}
        {connected && (
          <div className="flex flex-wrap items-center gap-3">
            <Button onClick={() => void run()} disabled={busy || active}>
              {active ? "Discovery in progress" : d ? "Run discovery again" : "Run discovery"}
            </Button>
            {d && (
              <span className="text-muted-foreground" aria-live="polite">
                Latest run: <Badge variant="outline">{d.status}</Badge>{" "}
                {d.status === "Queued" && "waiting for a worker to pick it up."}
                {d.status === "Running" && `a worker is scanning the repository (attempt ${d.attempts}).`}
                {d.completedAt && `finished ${new Date(d.completedAt).toLocaleString()}.`}
              </span>
            )}
          </div>
        )}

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
          <div className="space-y-4">
            <p className="text-muted-foreground">
              Scanned {r.filesScanned} files at commit <code>{r.commit.slice(0, 12)}</code> on {r.defaultBranch}
              {r.truncated && " (listing truncated)"}.
            </p>
            <div>
              <p className="font-medium">Languages</p>
              {r.languages.length === 0 ? (
                <p className="text-muted-foreground">No source files in a recognised language.</p>
              ) : (
                <ul className="flex flex-wrap gap-2" aria-label="Detected languages">
                  {r.languages.map((l) => (
                    <li key={l.name}><Badge variant="secondary">{l.name} · {l.percent}% ({l.files} files)</Badge></li>
                  ))}
                </ul>
              )}
            </div>
            {r.analysisSupport.length > 0 && (
              <div>
                <p className="font-medium">Code analysis</p>
                <ul aria-label="Code analysis support" className="space-y-0.5 text-muted-foreground">
                  {r.analysisSupport.map((a) => (
                    <li key={a.language}>
                      <span className="text-foreground">{a.language}</span>: {a.supported ? "supported" : "not supported"} · {a.note}
                    </li>
                  ))}
                </ul>
              </div>
            )}
            <dl className="grid gap-3 md:grid-cols-2">
              <DetectionList label="Frameworks" items={r.frameworks} />
              <DetectionList label="Build tools" items={r.buildTools} />
              <DetectionList label="Test frameworks" items={r.testFrameworks} />
              <DetectionList label="Entry points" items={r.entryPoints} />
            </dl>
            <div>
              <p className="font-medium">Modules</p>
              {r.modules.length === 0 ? (
                <p className="text-muted-foreground">No buildable modules found.</p>
              ) : (
                <ul aria-label="Discovered modules" className="divide-y rounded-lg border">
                  {r.modules.map((m) => (
                    <li key={`${m.path}:${m.name}`} className="flex flex-wrap items-center justify-between gap-2 p-3">
                      <span>
                        <span className="font-medium">{m.name}</span>
                        <span className="text-muted-foreground"> · {m.language}{m.buildTool && ` · ${m.buildTool}`} · {m.path || "(repository root)"}</span>
                      </span>
                      {project.myRole === "Owner" && (known.has(m.name.toLowerCase()) ? (
                        <span className="text-muted-foreground">registered as a service</span>
                      ) : (
                        <Button variant="outline" size="sm" onClick={() => void addService(m.name, m.language, m.path)}>Add as service</Button>
                      ))}
                    </li>
                  ))}
                </ul>
              )}
            </div>
            {r.dependencyManifests.length > 0 && (
              <div>
                <p className="font-medium">Dependency manifests</p>
                <p className="text-muted-foreground">{r.dependencyManifests.map((m) => m.path).join(", ")}</p>
              </div>
            )}
            {r.limitations.length > 0 && (
              <div>
                <p className="font-medium">Limitations</p>
                <ul className="list-disc space-y-0.5 pl-5 text-muted-foreground">
                  {r.limitations.map((l) => <li key={l}>{l}</li>)}
                </ul>
              </div>
            )}
          </div>
        )}
        {error && <Alert variant="destructive" role="alert"><AlertDescription>{error}</AlertDescription></Alert>}
      </CardContent>
    </Card>
  );
}
