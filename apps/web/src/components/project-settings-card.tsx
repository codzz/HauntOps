"use client";

import { useState } from "react";
import { useRouter } from "next/navigation";
import { Save, Trash2 } from "lucide-react";
import { ConfirmButton } from "@/components/confirm-button";
import { ServerChoice } from "@/components/server-choice";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Checkbox } from "@/components/ui/checkbox";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { ApiError, api, fieldError } from "@/lib/api";
import { kindOfUrl, needsServerChoice, type SelfHostedServer } from "@/lib/repository-hosts";
import type { Project } from "@/lib/types";

/**
 * Owners change a project's name, description, repository and branch, or delete it. Only changed fields are sent, so
 * a demo project's local repository reference is never touched by a rename. The server normalises GitHub URLs
 * (branch and file links, .git, SSH remotes) and shows the stored form after saving.
 */
export function ProjectSettingsCard({ project, onSaved }: { project: Project; onSaved: (p: Project) => void }) {
  const router = useRouter();
  const [name, setName] = useState(project.name);
  const [description, setDescription] = useState(project.description ?? "");
  const [repositoryUrl, setRepositoryUrl] = useState(project.repositoryUrl ?? "");
  const [defaultBranch, setDefaultBranch] = useState(project.defaultBranch);
  const [error, setError] = useState<ApiError | null>(null);
  const [saved, setSaved] = useState(false);
  const [busy, setBusy] = useState<"save" | "delete" | null>(null);
  const local = project.repositoryKind === "Local";
  const [server, setServer] = useState<SelfHostedServer>(
    project.repositoryKind === "GitHubEnterprise" || (project.repositoryKind === "GitLab" && !project.repositoryUrl?.startsWith("https://gitlab.com/"))
      ? (project.repositoryKind as SelfHostedServer) : "");
  const [autoBusy, setAutoBusy] = useState(false);
  const [autoLimit, setAutoLimit] = useState(String(project.autoInvestigateLimit));

  // Saved at once, apart from the form: these are switches, not fields to edit.
  async function setSwitch(change: { autoInvestigate: boolean } | { twoApprovers: boolean }) {
    setAutoBusy(true);
    setError(null);
    try {
      onSaved(await api<Project>(`/projects/${project.id}`, { method: "PATCH", body: JSON.stringify(change) }));
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not change the setting."));
    } finally {
      setAutoBusy(false);
    }
  }

  const changes: Record<string, string | number | null> = {};
  if (name.trim() !== project.name) changes.name = name;
  if (description.trim() !== (project.description ?? "")) changes.description = description;
  const serverChanged = needsServerChoice(repositoryUrl) && kindOfUrl(repositoryUrl, server) !== project.repositoryKind;
  if (!local && (repositoryUrl.trim() !== (project.repositoryUrl ?? "") || serverChanged)) {
    changes.repositoryUrl = repositoryUrl;
    changes.repositoryHost = server || null;
  }
  if (defaultBranch.trim() !== project.defaultBranch) changes.defaultBranch = defaultBranch;
  // An empty or partial number is sent as 0, which the server refuses with a message next to the field.
  if (autoLimit.trim() !== String(project.autoInvestigateLimit)) changes.autoInvestigateLimit = Number.parseInt(autoLimit, 10) || 0;
  const dirty = Object.keys(changes).length > 0;

  async function save(e: React.FormEvent) {
    e.preventDefault();
    setBusy("save");
    setError(null);
    setSaved(false);
    try {
      const updated = await api<Project>(`/projects/${project.id}`, { method: "PATCH", body: JSON.stringify(changes) });
      setRepositoryUrl(updated.repositoryUrl ?? "");
      setName(updated.name);
      setDescription(updated.description ?? "");
      setDefaultBranch(updated.defaultBranch);
      setAutoLimit(String(updated.autoInvestigateLimit));
      setSaved(true);
      onSaved(updated);
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not save the project."));
    } finally {
      setBusy(null);
    }
  }

  async function remove() {
    setBusy("delete");
    setError(null);
    try {
      await api(`/projects/${project.id}`, { method: "DELETE" });
      router.push("/projects");
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not delete the project."));
      setBusy(null);
    }
  }

  const field = (key: string) => fieldError(error, key);
  return (
    <Card>
      <CardHeader>
        <CardTitle>Project settings</CardTitle>
        <CardDescription>Only owners see this. Changing the repository asks for a new connection test of its token.</CardDescription>
      </CardHeader>
      <CardContent>
        <form className="grid gap-4 sm:grid-cols-2" onSubmit={save} noValidate>
          <div className="space-y-2">
            <Label htmlFor="settings-name">Name</Label>
            <Input id="settings-name" value={name} onChange={(e) => setName(e.target.value)} aria-invalid={!!field("name")} />
            {field("name") && <p className="text-sm text-destructive">{field("name")}</p>}
          </div>
          <div className="space-y-2">
            <Label htmlFor="settings-branch">Default branch</Label>
            <Input id="settings-branch" value={defaultBranch} onChange={(e) => setDefaultBranch(e.target.value)} aria-invalid={!!field("defaultBranch")} />
            {field("defaultBranch") && <p className="text-sm text-destructive">{field("defaultBranch")}</p>}
          </div>
          <div className="space-y-2 sm:col-span-2">
            <Label htmlFor="settings-repo">Repository URL</Label>
            <Input id="settings-repo" value={repositoryUrl} disabled={local} placeholder="https://github.com/owner/repo or https://gitlab.com/group/project"
                   onChange={(e) => setRepositoryUrl(e.target.value)} aria-invalid={!!field("repositoryUrl")} />
            {local
              ? <p className="text-xs text-muted-foreground">A demo repository set up by the demo profile. It cannot be changed here.</p>
              : <p className="text-xs text-muted-foreground">Leave empty to disconnect the repository. Branch and file links are accepted.</p>}
            {field("repositoryUrl") && <p className="text-sm text-destructive">{field("repositoryUrl")}</p>}
            {!local && needsServerChoice(repositoryUrl) && <ServerChoice name="settings-server" value={server} onChange={setServer} />}
          </div>
          <div className="space-y-2 sm:col-span-2">
            <Label htmlFor="settings-description">Description</Label>
            <Textarea id="settings-description" value={description} onChange={(e) => setDescription(e.target.value)} aria-invalid={!!field("description")} />
            {field("description") && <p className="text-sm text-destructive">{field("description")}</p>}
          </div>
          <div className="space-y-1 rounded-md border p-3 sm:col-span-2">
            <label className="flex items-center gap-2 font-medium">
              <Checkbox checked={project.autoInvestigate} disabled={autoBusy} onCheckedChange={(v) => void setSwitch({ autoInvestigate: v === true })} />
              Investigate new incidents automatically
            </label>
            <p className="text-xs text-muted-foreground">
              Every new incident, from any source, starts an investigation within about 15 seconds, recorded as requested by you.
              In live model mode that sends each incident&apos;s text (secrets redacted) to the model, and every investigation runs
              the repository&apos;s tests.
            </p>
            <div className="space-y-2 pt-2">
              <Label htmlFor="settings-auto-limit">Automatic investigations at once</Label>
              <Input id="settings-auto-limit" type="number" min={1} max={20} step={1} className="w-24" value={autoLimit}
                     onChange={(e) => setAutoLimit(e.target.value)} aria-invalid={!!field("autoInvestigateLimit")}
                     aria-describedby="settings-auto-limit-help" />
              {field("autoInvestigateLimit") && <p className="text-sm text-destructive">{field("autoInvestigateLimit")}</p>}
              <p id="settings-auto-limit-help" className="text-xs text-muted-foreground">
                From 1 to 20. When this many are queued or running, new incidents are still created but wait for someone to start
                them. Investigations that people start are never limited. Saved with the button below.
              </p>
            </div>
          </div>
          <div className="space-y-1 rounded-md border p-3 sm:col-span-2">
            <label className="flex items-center gap-2 font-medium">
              <Checkbox checked={project.twoApprovers} disabled={autoBusy} onCheckedChange={(v) => void setSwitch({ twoApprovers: v === true })}
                        aria-describedby="settings-two-approvers-help" />
              Require two approvers for Jira issues and Slack messages
            </label>
            {field("twoApprovers") && <p role="alert" className="text-sm text-destructive">{field("twoApprovers")}</p>}
            <p id="settings-two-approvers-help" className="text-xs text-muted-foreground">
              Two different owners must approve before anything is sent, and nobody can approve text they proposed or changed. One rejection
              stops it. Needs at least two active owners, or three if owners propose actions too. It also applies to actions
              already waiting; turning it off does not change those.
            </p>
          </div>
          {error && Object.keys(error.fieldErrors).length === 0 && (
            <Alert variant="destructive" role="alert" className="sm:col-span-2"><AlertDescription>{error.message}</AlertDescription></Alert>
          )}
          <div className="flex flex-wrap items-center gap-3 sm:col-span-2">
            <Button type="submit" disabled={!dirty || busy !== null}>
              <Save aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              {busy === "save" ? "Saving…" : "Save changes"}
            </Button>
            <span role="status" aria-live="polite" className="text-sm text-muted-foreground">{saved && !dirty ? "Saved." : ""}</span>
            <ConfirmButton size="default" className="ml-auto" disabled={busy !== null}
                           title={`Delete ${project.name}?`}
                           description="The project and everything in it are deleted for good: incidents, investigations, evidence, reports, logs, tokens and integrations. The audit entry that records the deletion is kept."
                           confirmLabel="Delete project"
                           confirmIcon={<Trash2 aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
                           onConfirm={() => void remove()}>
              <Trash2 aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              {busy === "delete" ? "Deleting…" : "Delete project"}
            </ConfirmButton>
          </div>
        </form>
      </CardContent>
    </Card>
  );
}
