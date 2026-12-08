"use client";

import Link from "next/link";
import { useState } from "react";
import { ArrowLeft, ArrowRight, Blocks, FolderKanban, KeyRound, Plus } from "lucide-react";
import { DiscoveryCard } from "@/components/discovery-card";
import { ServerChoice } from "@/components/server-choice";
import { Page } from "@/components/page";
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert";
import { Button, buttonVariants } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { ApiError, api, fieldError } from "@/lib/api";
import { hostInfo, kindOfUrl, needsServerChoice, type SelfHostedServer } from "@/lib/repository-hosts";
import type { Discovery, DiscoveryStatus, IntegrationItem, Project } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const STEPS = ["Project details", "Repository", "Discovery", "Logs (optional)", "Summary"] as const;

function Steps({ current }: { current: number }) {
  return (
    <ol aria-label="Setup steps" className="grid grid-cols-5 gap-2">
      {STEPS.map((s, i) => (
        <li key={s} aria-current={i === current ? "step" : undefined} className="space-y-1.5">
          <span aria-hidden className={i <= current ? "block h-1 rounded-full bg-primary" : "block h-1 rounded-full bg-border"} />
          <span className={i === current ? "block truncate text-xs font-medium" : "block truncate text-xs text-muted-foreground"}>
            {i + 1}. {s}
          </span>
        </li>
      ))}
    </ol>
  );
}

function Problem({ error }: { error: ApiError | null }) {
  if (!error) return null;
  const first = Object.values(error.fieldErrors)[0]?.[0];
  return <Alert variant="destructive" role="alert"><AlertDescription>{first ?? error.message}</AlertDescription></Alert>;
}

/**
 * Guided project setup: details, repository, discovery, optional log ingestion, summary. Every step after the first
 * works on the saved project, so leaving half way still leaves a usable project. Nothing here is required except a name.
 */
// How the summary describes the repository: the host (except plain GitHub, kept short) and how it is read.
function repositoryNote(kind: Project["repositoryKind"], connected: boolean, hasToken: boolean): string {
  const host = hostInfo(kind);
  if (!host) return "";
  const access = connected ? null : hasToken ? "token check failed" : "read without a token";
  const parts = [kind === "GitHub" ? null : host.label, access].filter(Boolean);
  return parts.length ? ` (${parts.join(", ")})` : "";
}

// The summary reports how discovery actually went; it often finishes before the user reaches this step.
function discoveryNote(status: DiscoveryStatus | undefined): string {
  if (status === "Completed") return "completed; results are on the project page";
  if (status === "Failed") return "failed; the project page says why";
  return "started; results will be on the project page";
}

export default function NewProjectPage() {
  const [step, setStep] = useState(0);
  const [name, setName] = useState("");
  const [description, setDescription] = useState("");
  const [repositoryUrl, setRepositoryUrl] = useState("");
  const [defaultBranch, setDefaultBranch] = useState("main");
  const [server, setServer] = useState<SelfHostedServer>("");
  const [token, setToken] = useState("");
  const [project, setProject] = useState<Project | null>(null);
  const [github, setGithub] = useState<IntegrationItem | null>(null);
  const [ingestToken, setIngestToken] = useState<string | null>(null);
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);
  const discovery = useApi<Discovery | null>(step === 4 && project ? `/projects/${project.id}/discovery` : null);

  async function run(action: () => Promise<void>) {
    setBusy(true);
    setError(null);
    try {
      await action();
    } catch (e) {
      setError(e instanceof ApiError ? e : new ApiError(0, "Something went wrong."));
    } finally {
      setBusy(false);
    }
  }

  // Browser, clone and SSH forms all count: the server normalises them to the form the worker reads.
  const typed = hostInfo(kindOfUrl(repositoryUrl, server));
  const saved = hostInfo(project?.repositoryKind);
  const connected = github?.status === "Connected";
  // Without a token a hosted repository is read anonymously, which works for public repositories. Only a token that
  // was entered and failed its test holds discovery back.
  const readable = project !== null && (project.repositoryKind === "Local" || (saved !== null && (connected || github === null)));

  // Step 1 -> 2: validate locally; the project is created with its repository in step 2. Coming back after the
  // project exists saves name and description changes.
  function details(e: React.FormEvent) {
    e.preventDefault();
    if (!name.trim()) { setError(new ApiError(400, "Name is required.", { name: ["Name is required."] })); return; }
    if (!project) { setError(null); setStep(1); return; }
    void run(async () => {
      if (name.trim() !== project.name || description.trim() !== (project.description ?? "")) {
        setProject(await api<Project>(`/projects/${project.id}`, { method: "PATCH", body: JSON.stringify({ name, description }) }));
      }
      setStep(1);
    });
  }

  // Step 2 -> 3: create the project (or save a corrected URL or branch), save and test the GitHub token if one was
  // given, and start discovery only when the repository can actually be read. A token that fails its test keeps the
  // wizard on this step with the reason, so it can be fixed and tried again.
  function repository(e: React.FormEvent) {
    e.preventDefault();
    void run(async () => {
      let current = project;
      if (!current) {
        current = await api<Project>("/projects", { method: "POST", body: JSON.stringify({ name, description, repositoryUrl, defaultBranch, repositoryHost: server || null }) });
      } else if (repositoryUrl.trim() !== (current.repositoryUrl ?? "") || defaultBranch.trim() !== current.defaultBranch
                 || kindOfUrl(repositoryUrl, server) !== current.repositoryKind) {
        current = await api<Project>(`/projects/${current.id}`, { method: "PATCH", body: JSON.stringify({ repositoryUrl, defaultBranch, repositoryHost: server || null }) });
        setGithub(null);
      }
      setProject(current);
      setRepositoryUrl(current.repositoryUrl ?? "");
      const host = hostInfo(current.repositoryKind);
      let check = host ? github : null;
      if (host && token.trim()) {
        const path = `/projects/${current.id}/integrations/${host.integration.toLowerCase()}`;
        await api(path, { method: "PUT", body: JSON.stringify({ secret: token.trim() }) });
        setToken("");
        check = await api<IntegrationItem>(`${path}/test`, { method: "POST" });
        setGithub(check);
        if (check.status !== "Connected") return; // stay here: the alert says why, and the token can be entered again
      }
      if (current.repositoryKind === "Local" || (host && (check === null || check.status === "Connected"))) {
        await api(`/projects/${current.id}/discover`, { method: "POST" });
      }
      setStep(2);
    });
  }

  return (
    <Page crumbs={[{ label: "Projects", href: "/projects", icon: FolderKanban }, { label: "Set up a project" }]} width="narrow">
    <div className="space-y-6">
      <Steps current={step} />

      {step === 0 && (
        <form className="space-y-4" onSubmit={details} noValidate>
          <div className="space-y-2">
            <Label htmlFor="name">Name</Label>
            <Input id="name" required value={name} onChange={(e) => setName(e.target.value)} aria-invalid={!!fieldError(error, "name")} />
          </div>
          <div className="space-y-2">
            <Label htmlFor="description">Description (optional)</Label>
            <Textarea id="description" value={description} onChange={(e) => setDescription(e.target.value)} />
          </div>
          <Problem error={error} />
          <Button type="submit">
            Next
            <ArrowRight aria-hidden data-icon="inline-end" strokeWidth={1.75} />
          </Button>
        </form>
      )}

      {step === 1 && (
        <form className="space-y-4" onSubmit={repository} noValidate>
          <p className="text-sm text-muted-foreground">
            A repository lets HauntOps map errors to code, list recent changes and run your tests in an isolated sandbox.
            It is optional: incidents and logs can be investigated without one. You can connect it later on the project page.
          </p>
          <div className="space-y-2">
            <Label htmlFor="repositoryUrl">Repository URL (optional)</Label>
            <Input id="repositoryUrl" value={repositoryUrl} placeholder="https://github.com/owner/repo or https://gitlab.com/group/project"
                   onChange={(e) => setRepositoryUrl(e.target.value)} aria-invalid={!!fieldError(error, "repositoryUrl")} />
            <p className="text-xs text-muted-foreground">GitHub, GitHub Enterprise, GitLab (gitlab.com or self-hosted) and Azure DevOps.</p>
          </div>
          {needsServerChoice(repositoryUrl) && <ServerChoice name="wizard-server" value={server} onChange={setServer} />}
          <div className="space-y-2">
            <Label htmlFor="defaultBranch">Default branch</Label>
            <Input id="defaultBranch" value={defaultBranch} onChange={(e) => setDefaultBranch(e.target.value)} aria-invalid={!!fieldError(error, "defaultBranch")} />
          </div>
          {typed && (
            <Card>
              <CardHeader><CardTitle className="text-base">{typed.label} access</CardTitle></CardHeader>
              <CardContent className="space-y-3 text-sm">
                <p>
                  HauntOps only reads the repository. {typed.tokenHelp} It is encrypted before it is stored and never shown again.
                  Public repositories need no token. You can also add it later on the Integrations page.
                </p>
                {github && github.status !== "Connected" && (
                  <Alert variant="destructive" role="alert">
                    <AlertTitle>The token did not work</AlertTitle>
                    <AlertDescription>{github.lastCheckResult ?? "The connection test failed."} Enter a new token and try again, or continue without one.</AlertDescription>
                  </Alert>
                )}
                {connected && (
                  <Alert role="status"><AlertTitle>{typed.label} token connected</AlertTitle><AlertDescription>{github?.lastCheckResult}</AlertDescription></Alert>
                )}
                <div className="space-y-2">
                  <Label htmlFor="github-token">{github ? "New token" : "Token (optional now)"}</Label>
                  <Input id="github-token" type="password" autoComplete="off" value={token} onChange={(e) => setToken(e.target.value)} />
                </div>
              </CardContent>
            </Card>
          )}
          {repositoryUrl.trim() && !typed && !needsServerChoice(repositoryUrl) && (
            <p className="text-sm text-muted-foreground">This address is not a repository HauntOps can read. It is saved, and discovery will say so.</p>
          )}
          <Problem error={error} />
          <div className="flex gap-2">
            <Button type="button" variant="outline" disabled={busy} onClick={() => { setError(null); setStep(0); }}>
              <ArrowLeft aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              Back
            </Button>
            {/* The icon follows the idle label: Plus for "Create project", a trailing arrow for "Next". */}
            <Button type="submit" disabled={busy}>
              {!project && <Plus aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
              {busy ? "Saving…" : !project ? "Create project" : token.trim() ? "Save token and test" : "Next"}
              {project && <ArrowRight aria-hidden data-icon="inline-end" strokeWidth={1.75} />}
            </Button>
            {project && github && !connected && !token.trim() && (
              <Button type="button" variant="ghost" disabled={busy} onClick={() => { setError(null); setStep(2); }}>
                Continue without a working token
              </Button>
            )}
          </div>
        </form>
      )}

      {step === 2 && project && (
        <div className="space-y-4">
          {project.repositoryKind === "None" && <p className="text-sm text-muted-foreground">No repository connected, so there is nothing to discover yet.</p>}
          {saved && github && (
            <Alert role="status">
              <AlertTitle>{saved.label} token: {github.status === "Connected" ? "connected" : github.status === "Failed" ? "check failed" : "saved"}</AlertTitle>
              <AlertDescription>{github.lastCheckResult}</AlertDescription>
            </Alert>
          )}
          {saved && github === null && (
            <p className="text-sm text-muted-foreground">
              Reading the repository without a token: this works for public repositories. If it is private, discovery says so;
              then add a read-only token on the{" "}
              <Link href={`/integrations?projectId=${project.id}`} className="underline underline-offset-2">Integrations page</Link>.
            </p>
          )}
          {saved && github !== null && !connected && (
            <p className="text-sm text-muted-foreground">
              Discovery waits for a working {saved.label} token. Go back to add one, or add it later on the{" "}
              <Link href={`/integrations?projectId=${project.id}`} className="underline underline-offset-2">Integrations page</Link>.
            </p>
          )}
          {readable && <DiscoveryCard project={project} onServicesChanged={() => undefined} />}
          <Button onClick={() => setStep(3)}>
            Next
            <ArrowRight aria-hidden data-icon="inline-end" strokeWidth={1.75} />
          </Button>
        </div>
      )}

      {step === 3 && project && (
        <div className="space-y-4 text-sm">
          <p>
            Logs make investigations much stronger: HauntOps groups errors, follows request ids and maps stack traces to code.
            Send them with a project token, either as structured JSON or from an OpenTelemetry exporter (OTLP/HTTP, JSON).
            A token can only write logs to this project.
          </p>
          {ingestToken ? (
            <Alert role="status">
              <AlertTitle>New ingestion token</AlertTitle>
              <AlertDescription className="space-y-2">
                <p>Copy it now; it is not shown again.</p>
                <code aria-label="New ingestion token" className="block break-all rounded bg-muted p-2 font-mono text-xs">{ingestToken}</code>
                <p>OTLP endpoint: <code>/api/v1/projects/{project.id}/otlp/v1/logs</code> · JSON endpoint: <code>/api/v1/projects/{project.id}/logs</code></p>
              </AlertDescription>
            </Alert>
          ) : (
            <Button variant="outline" disabled={busy} onClick={() => void run(async () => {
              const r = await api<{ value: string }>(`/projects/${project.id}/tokens`, { method: "POST", body: JSON.stringify({ name: "first collector" }) });
              setIngestToken(r.value);
            })}>
              <KeyRound aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              Create an ingestion token
            </Button>
          )}
          <Problem error={error} />
          <div className="flex gap-2">
            <Button onClick={() => setStep(4)}>
              {ingestToken ? "Next" : "Skip for now"}
              <ArrowRight aria-hidden data-icon="inline-end" strokeWidth={1.75} />
            </Button>
          </div>
        </div>
      )}

      {step === 4 && project && (
        <Card>
          <CardHeader><CardTitle>{project.name} is ready</CardTitle></CardHeader>
          <CardContent className="space-y-3 text-sm">
            <ul aria-label="Setup summary" className="list-disc space-y-1 pl-5">
              <li>Repository: {project.repositoryUrl ?? "not connected"}{repositoryNote(project.repositoryKind, connected, github !== null)}</li>
              <li>Discovery: {readable ? discoveryNote(discovery.data?.status) : "not run"}</li>
              <li>Log ingestion: {ingestToken ? "token created" : "not set up"}</li>
            </ul>
            <p className="text-muted-foreground">Next, submit an incident. An investigation uses whatever this project has: logs, the repository, or only the description.</p>
            <div className="flex flex-wrap gap-2">
              <Link href={`/incidents/new?projectId=${project.id}`} data-slot="button" className={buttonVariants()}>
                <Plus aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                Create an incident
              </Link>
              <Link href={`/projects/${project.id}`} data-slot="button" className={buttonVariants({ variant: "outline" })}>
                <FolderKanban aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                Open the project
              </Link>
              <Link href={`/integrations?projectId=${project.id}`} data-slot="button" className={buttonVariants({ variant: "outline" })}>
                <Blocks aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                Integrations
              </Link>
            </div>
          </CardContent>
        </Card>
      )}
    </div>
    </Page>
  );
}
