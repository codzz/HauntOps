"use client";

import { useState } from "react";
import { PlugZap, Save, Unplug } from "lucide-react";
import { tone } from "@/components/badges";
import { ConfirmButton } from "@/components/confirm-button";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { ApiError, api, fieldError } from "@/lib/api";
import type { IntegrationItem, IntegrationKind } from "@/lib/types";
/** The kinds this card shows: source control, Jira and Slack. Log, metric and CI/CD sources have their own cards. */
type CardKind = Extract<IntegrationKind, "GitHub" | "GitLab" | "AzureDevOps" | "Jira" | "Slack">;

interface FieldSpec {
  name: "siteUrl" | "email" | "projectKey" | "channelLabel" | "apiBase";
  label: string;
  placeholder: string;
}

const specs: Record<CardKind, { title: string; secretLabel: string; permission: string; fields: FieldSpec[] }> = {
  GitHub: {
    title: "GitHub (source control)",
    secretLabel: "Fine-grained personal access token",
    permission: "Read-only access to the project's repository: Contents and Metadata (read). The repository comes from the project's repository URL.",
    fields: [],
  },
  GitLab: {
    title: "GitLab (source control)",
    secretLabel: "Access token",
    permission: "A personal, project or group access token with the read_repository scope only. Public projects need none. The project comes from the repository URL.",
    fields: [],
  },
  AzureDevOps: {
    title: "Azure DevOps (source control)",
    secretLabel: "Personal access token",
    permission: "A personal access token with Code (Read) only. Public projects need none. The repository comes from the repository URL.",
    fields: [],
  },
  Jira: {
    title: "Jira (issue tracking)",
    secretLabel: "API token",
    permission: "An account that can create issues in the project. Issues are only created after someone approves them in HauntOps.",
    fields: [
      { name: "siteUrl", label: "Site URL", placeholder: "https://your-site.atlassian.net" },
      { name: "email", label: "Account email", placeholder: "you@example.com" },
      { name: "projectKey", label: "Project key", placeholder: "OPS" },
    ],
  },
  Slack: {
    title: "Slack (notifications)",
    secretLabel: "Incoming webhook URL",
    permission: "An incoming webhook for one channel. Messages are only sent after someone approves them in HauntOps.",
    fields: [{ name: "channelLabel", label: "Channel label (optional, for display)", placeholder: "#incidents" }],
  },
};

const statusStyles: Record<string, string> = {
  Connected: tone.success,
  Failed: tone.destructive,
  NotTested: tone.muted,
};

// GitHub Enterprise only: the API address, when the server does not answer at https://{host}/api/v3.
const API_BASE: FieldSpec = { name: "apiBase", label: "API address (optional; default https://{server}/api/v3)", placeholder: "https://github.example.com/api/v3" };

export function IntegrationCard({ projectId, item, canManage, storageAvailable, onChanged, repositoryKind }: {
  projectId: string; item: IntegrationItem; canManage: boolean; storageAvailable: boolean; onChanged: () => void; repositoryKind?: string;
}) {
  const base = specs[item.kind as CardKind];
  const spec = item.kind === "GitHub" && repositoryKind === "GitHubEnterprise"
    ? { ...base, title: "GitHub Enterprise (source control)", fields: [API_BASE] } : base;
  const [values, setValues] = useState<Record<string, string>>(() =>
    Object.fromEntries(spec.fields.map((f) => [f.name, item.config[f.name] ?? ""])));
  const [secret, setSecret] = useState("");
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState<"save" | "test" | "delete" | null>(null);
  const path = `/projects/${projectId}/integrations/${item.kind.toLowerCase()}`;

  async function run(kind: "save" | "test" | "delete", action: () => Promise<unknown>) {
    setBusy(kind);
    setError(null);
    try {
      await action();
      if (kind === "save") setSecret("");
      onChanged();
    } catch (e) {
      setError(e instanceof ApiError ? e : new ApiError(0, "Something went wrong."));
    } finally {
      setBusy(null);
    }
  }

  const id = (name: string) => `${item.kind}-${name}`;
  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex flex-wrap items-center gap-2">
          {spec.title}
          {!item.configured ? <Badge variant="outline">Not configured</Badge> : (
            <Badge variant="outline" className={statusStyles[item.status ?? "NotTested"]}>
              {item.status === "Connected" ? "Connected" : item.status === "Failed" ? "Connection failed" : "Saved, not tested"}
            </Badge>
          )}
        </CardTitle>
      </CardHeader>
      <CardContent className="space-y-3 text-sm">
        <p className="text-muted-foreground">{spec.permission}</p>
        {item.configured && (
          <div className="space-y-1">
            {item.config.repository && <p>Repository: {item.config.repository}</p>}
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
            // Saving tests the connection straight away, so a wrong credential shows up now rather than at the first use.
            void run("save", async () => {
              await api(path, { method: "PUT", body: JSON.stringify({ ...values, secret: secret || null }) });
              await api(`${path}/test`, { method: "POST" });
            });
          }}>
            {spec.fields.map((f) => (
              <div key={f.name} className="space-y-1">
                <Label htmlFor={id(f.name)}>{f.label}</Label>
                <Input id={id(f.name)} value={values[f.name] ?? ""} placeholder={f.placeholder} aria-invalid={!!fieldError(error, f.name)}
                       onChange={(e) => setValues({ ...values, [f.name]: e.target.value })} />
              </div>
            ))}
            <div className="space-y-1">
              <Label htmlFor={id("secret")}>{spec.secretLabel}{item.configured ? " (leave empty to keep the stored one)" : ""}</Label>
              <Input id={id("secret")} type="password" autoComplete="off" value={secret} onChange={(e) => setSecret(e.target.value)}
                     aria-invalid={!!fieldError(error, "secret")} />
            </div>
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
                  <ConfirmButton size="default" disabled={busy !== null}
                                 title={`Disconnect ${item.kind}?`}
                                 description={`The stored credential and settings are deleted. HauntOps stops using ${item.kind} for this project until someone saves a new credential.`}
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
        {!canManage && <p className="text-muted-foreground">Only project owners can change this integration.</p>}
        {error && (
          <Alert variant="destructive" role="alert">
            <AlertDescription>
              {fieldError(error, "secret") ?? fieldError(error, "repository") ?? fieldError(error, "apiBase") ?? fieldError(error, "siteUrl") ??
               fieldError(error, "email") ?? fieldError(error, "projectKey") ?? fieldError(error, "channelLabel") ?? error.message}
            </AlertDescription>
          </Alert>
        )}
      </CardContent>
    </Card>
  );
}
