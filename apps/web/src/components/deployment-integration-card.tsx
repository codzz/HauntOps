"use client";

import { useId, useState } from "react";
import { PlugZap, Save, Unplug } from "lucide-react";
import { tone } from "@/components/badges";
import { ConfirmButton } from "@/components/confirm-button";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Textarea } from "@/components/ui/textarea";
import { ApiError, api, fieldError } from "@/lib/api";
import type { IntegrationItem, IntegrationKind, RepositoryKind } from "@/lib/types";

/** CI/CD history sources, read at investigation time. */
export type DeploymentKind = Extract<IntegrationKind, "GitHubActions" | "GitLabCi" | "AzurePipelines" | "Jenkins">;
export const DEPLOYMENT_KINDS: DeploymentKind[] = ["GitHubActions", "GitLabCi", "AzurePipelines", "Jenkins"];

/** The CI/CD kinds offered for a project: its repository host's own CI, and Jenkins. */
export function deploymentShownFor(kind: DeploymentKind, repository: RepositoryKind): boolean {
  if (kind === "GitHubActions") return repository === "GitHub" || repository === "GitHubEnterprise";
  if (kind === "GitLabCi") return repository === "GitLab";
  if (kind === "AzurePipelines") return repository === "AzureDevOps";
  return true;
}

type Auth = "none" | "basic";
interface DeploymentConfig { pipelines?: string[]; baseUrl?: string; auth?: Auth; jobs?: string[] }

const specs: Record<DeploymentKind, { title: string; help: string }> = {
  GitHubActions: {
    title: "GitHub Actions (CI/CD)",
    help: "Workflow runs are read for the day before an incident. A public repository needs no token; a private one needs a GitHub token with Actions: read.",
  },
  GitLabCi: {
    title: "GitLab CI (CI/CD)",
    help: "Pipelines are read for the day before an incident. A public project needs no token; a private one needs a GitLab token with read_api.",
  },
  AzurePipelines: {
    title: "Azure Pipelines (CI/CD)",
    help: "Builds are read for the day before an incident. The Azure DevOps token needs Build (Read).",
  },
  Jenkins: {
    title: "Jenkins (CI/CD)",
    help: "Builds of the listed jobs are read for the day before an incident. Use a Jenkins user's API token with read access.",
  },
};

const hostNames: Partial<Record<DeploymentKind, string>> = { GitHubActions: "GitHub", GitLabCi: "GitLab", AzurePipelines: "Azure DevOps" };
const statusStyles: Record<string, string> = { Connected: tone.success, Failed: tone.destructive, NotTested: tone.muted };
const errorKeys = ["secret", "repository", "pipelines", "baseUrl", "auth", "jobs"];
const lines = (text: string) => text.split("\n").map((l) => l.trim()).filter(Boolean);

export function DeploymentIntegrationCard({ projectId, item, canManage, storageAvailable, onChanged }: {
  projectId: string; item: IntegrationItem & { kind: DeploymentKind }; canManage: boolean; storageAvailable: boolean; onChanged: () => void;
}) {
  const kind = item.kind;
  const spec = specs[kind];
  const saved = item.config as unknown as DeploymentConfig;
  const titleId = useId();
  const [baseUrl, setBaseUrl] = useState(saved.baseUrl ?? "");
  const [auth, setAuth] = useState<Auth>(saved.auth ?? "none");
  const [names, setNames] = useState((kind === "Jenkins" ? saved.jobs : saved.pipelines)?.join("\n") ?? "");
  const [secret, setSecret] = useState("");
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState<"save" | "test" | "delete" | null>(null);
  const path = `/projects/${projectId}/integrations/${kind.toLowerCase()}`;
  const id = (name: string) => `${kind}-${name}`;
  const jenkins = kind === "Jenkins";

  async function run(action: "save" | "test" | "delete", work: () => Promise<unknown>) {
    setBusy(action);
    setError(null);
    try {
      await work();
      if (action === "save") setSecret("");
      onChanged();
    } catch (e) {
      setError(e instanceof ApiError ? e : new ApiError(0, "Something went wrong."));
    } finally {
      setBusy(null);
    }
  }

  const body = () => JSON.stringify(jenkins
    ? { secret: auth === "basic" && secret ? secret : null, settings: { baseUrl, auth, jobs: lines(names) } }
    : { secret: null, settings: { pipelines: lines(names) } });

  return (
    <Card role="group" aria-labelledby={titleId}>
      <CardHeader>
        <CardTitle className="flex flex-wrap items-center gap-2">
          <span id={titleId}>{spec.title}</span>
          {!item.configured ? <Badge variant="outline">Not configured</Badge> : (
            <Badge variant="outline" className={statusStyles[item.status ?? "NotTested"]}>
              {item.status === "Connected" ? "Connected" : item.status === "Failed" ? "Connection failed" : "Saved, not tested"}
            </Badge>
          )}
        </CardTitle>
      </CardHeader>
      <CardContent className="space-y-3 text-sm">
        <p className="text-muted-foreground">{spec.help}</p>
        {!jenkins && <p className="text-muted-foreground">It uses the {hostNames[kind]} integration&apos;s token; it has no credential of its own.</p>}
        {item.configured && (
          <div className="space-y-1">
            {item.secretHint && <p>Credential: <code>{item.secretHint}</code> (stored encrypted; never shown again)</p>}
            {item.lastCheckResult && (
              <p className={item.status === "Failed" ? "text-destructive" : "text-muted-foreground"}>
                Last check{item.lastCheckedAt ? ` (${new Date(item.lastCheckedAt).toLocaleString()})` : ""}: {item.lastCheckResult}
              </p>
            )}
          </div>
        )}
        {canManage && storageAvailable && (
          <form className="space-y-3" noValidate onSubmit={(e) => {
            e.preventDefault();
            void run("save", async () => {
              await api(path, { method: "PUT", body: body() });
              await api(`${path}/test`, { method: "POST" });
            });
          }}>
            {jenkins && (
              <>
                <div className="space-y-1">
                  <Label htmlFor={id("baseUrl")}>Server address</Label>
                  <Input id={id("baseUrl")} value={baseUrl} placeholder="https://jenkins.example.com" aria-invalid={!!fieldError(error, "baseUrl")}
                         onChange={(e) => setBaseUrl(e.target.value)} />
                </div>
                <div className="space-y-1">
                  <Label htmlFor={id("auth")}>Authentication</Label>
                  <Select items={[{ value: "none", label: "None" }, { value: "basic", label: "User and API token" }]} value={auth}
                          onValueChange={(v) => { if (v) setAuth(v as Auth); }}>
                    <SelectTrigger id={id("auth")} aria-label="Authentication"><SelectValue /></SelectTrigger>
                    <SelectContent>
                      <SelectItem value="none">None</SelectItem>
                      <SelectItem value="basic">User and API token</SelectItem>
                    </SelectContent>
                  </Select>
                </div>
              </>
            )}
            <div className="space-y-1">
              <Label htmlFor={id("names")}>
                {jenkins ? "Jobs (one per line; folders as folder/job)" : "Deployment pipelines (one per line; empty means every run on the default branch)"}
              </Label>
              <Textarea id={id("names")} value={names} rows={3} aria-invalid={!!fieldError(error, jenkins ? "jobs" : "pipelines")}
                        placeholder={jenkins ? "deploy-production" : kind === "GitHubActions" ? "Deploy\nrelease.yml" : "deploy-production"}
                        onChange={(e) => setNames(e.target.value)} />
            </div>
            {jenkins && auth === "basic" && (
              <div className="space-y-1">
                <Label htmlFor={id("secret")}>Credential: user:token{item.secretHint ? " (leave empty to keep the stored one)" : ""}</Label>
                <Input id={id("secret")} type="password" autoComplete="off" value={secret} onChange={(e) => setSecret(e.target.value)}
                       aria-invalid={!!fieldError(error, "secret")} />
              </div>
            )}
            <div className="flex flex-wrap gap-2">
              <Button type="submit" disabled={busy !== null}>
                <Save aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                {busy === "save" ? "Saving and testing…" : "Save and test"}
              </Button>
              {item.configured && (
                <>
                  <Button type="button" variant="outline" disabled={busy !== null} onClick={() => void run("test", () => api(`${path}/test`, { method: "POST" }))}>
                    <PlugZap aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                    {busy === "test" ? "Testing…" : "Test connection"}
                  </Button>
                  <ConfirmButton size="default" disabled={busy !== null} title={`Disconnect ${spec.title}?`}
                                 description="The stored settings are deleted. Investigations stop reading this CI/CD history for this project."
                                 confirmLabel="Disconnect"
                                 confirmIcon={<Unplug aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
                                 onConfirm={() => void run("delete", () => api(path, { method: "DELETE" }))}>
                    <Unplug aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                    {busy === "delete" ? "Disconnecting…" : "Disconnect"}
                  </ConfirmButton>
                </>
              )}
            </div>
          </form>
        )}
        {!canManage && <p className="text-muted-foreground">Only project owners can change this source.</p>}
        {error && (
          <Alert variant="destructive" role="alert">
            <AlertDescription>{errorKeys.map((k) => fieldError(error, k)).find(Boolean) ?? error.message}</AlertDescription>
          </Alert>
        )}
      </CardContent>
    </Card>
  );
}
