"use client";

import { useId, useState } from "react";
import { Plus, PlugZap, Save, Trash2, Unplug } from "lucide-react";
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
import type { IntegrationItem, IntegrationKind } from "@/lib/types";

/** The log and metric sources: read at investigation time, never written to. */
export type SourceKind = Extract<IntegrationKind, "Prometheus" | "Loki" | "Elastic" | "AzureMonitor">;
export const SOURCE_KINDS: SourceKind[] = ["Prometheus", "Loki", "Elastic", "AzureMonitor"];

type Auth = "none" | "bearer" | "basic" | "apiKey";
interface Query { name: string; query: string }
interface SourceConfig {
  baseUrl?: string; auth?: Auth; query?: string; serviceLabel?: string; levelLabel?: string; index?: string;
  fields?: Record<string, string>; queries?: Query[]; tenantId?: string; clientId?: string; workspaceId?: string;
}

const MAX_QUERIES = 10;
const EXAMPLE_QUERY: Query = { name: "5xx rate", query: 'sum(rate(http_requests_total{service=~"{services}",code=~"5.."}[5m]))' };
const ELASTIC_FIELDS: { key: string; label: string; fallback: string }[] = [
  { key: "timestamp", label: "Timestamp field", fallback: "@timestamp" },
  { key: "message", label: "Message field", fallback: "message" },
  { key: "level", label: "Level field", fallback: "log.level" },
  { key: "service", label: "Service field", fallback: "service.name" },
  { key: "requestId", label: "Request id field", fallback: "trace.id" },
];
const AUTH_LABELS: Record<Auth, string> = { none: "None", bearer: "Bearer token", basic: "Basic (user:password)", apiKey: "API key" };

const specs: Record<SourceKind, { title: string; help: string }> = {
  Prometheus: {
    title: "Prometheus (metrics)",
    help: "PromQL queries run over the investigation window. {services} becomes the investigated services. Read-only access is enough.",
  },
  Loki: {
    title: "Grafana Loki (logs)",
    help: "Records for the investigation window are read with one LogQL query; {services} becomes the investigated services. Read-only access is enough.",
  },
  Elastic: {
    title: "Elastic (logs)",
    help: "Records for the investigation window are searched in the index pattern. An API key with read access to those indices is enough.",
  },
  AzureMonitor: {
    title: "Azure Monitor (logs)",
    help: "An app registration with the Log Analytics Reader role on the workspace. The query must return timestamp, level, service and message.",
  },
};

const statusStyles: Record<string, string> = { Connected: tone.success, Failed: tone.destructive, NotTested: tone.muted };

const errorKeys = ["secret", "baseUrl", "auth", "queries", "query", "labels", "index", "fields", "tenantId", "clientId", "workspaceId"];

export function SourceIntegrationCard({ projectId, item, canManage, storageAvailable, onChanged }: {
  projectId: string; item: IntegrationItem & { kind: SourceKind }; canManage: boolean; storageAvailable: boolean; onChanged: () => void;
}) {
  const kind = item.kind;
  const spec = specs[kind];
  const saved = item.config as unknown as SourceConfig;
  const titleId = useId();
  const [settings, setSettings] = useState<SourceConfig>(() => ({
    auth: "none", ...saved,
    queries: saved.queries?.length ? saved.queries : [EXAMPLE_QUERY],
    fields: { ...saved.fields },
  }));
  const [secret, setSecret] = useState("");
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState<"save" | "test" | "delete" | null>(null);
  const path = `/projects/${projectId}/integrations/${kind.toLowerCase()}`;
  const id = (name: string) => `${kind}-${name}`;
  const set = (patch: Partial<SourceConfig>) => setSettings((s) => ({ ...s, ...patch }));
  const usesSecret = kind === "AzureMonitor" || settings.auth !== "none";
  const authOptions: Auth[] = kind === "Elastic" ? ["none", "bearer", "basic", "apiKey"] : ["none", "bearer", "basic"];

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

  function body() {
    const s = settings;
    const common = { baseUrl: s.baseUrl ?? "", auth: s.auth ?? "none" };
    const payload = kind === "Prometheus" ? { ...common, queries: s.queries }
      : kind === "Loki" ? { ...common, query: s.query, serviceLabel: s.serviceLabel, levelLabel: s.levelLabel }
      : kind === "Elastic" ? { ...common, index: s.index, fields: s.fields }
      : { tenantId: s.tenantId, clientId: s.clientId, workspaceId: s.workspaceId, query: s.query };
    return JSON.stringify({ secret: usesSecret && secret ? secret : null, settings: payload });
  }

  const text = (name: keyof SourceConfig, label: string, placeholder: string) => (
    <div className="space-y-1">
      <Label htmlFor={id(name)}>{label}</Label>
      <Input id={id(name)} value={(settings[name] as string | undefined) ?? ""} placeholder={placeholder}
             aria-invalid={!!fieldError(error, name)} onChange={(e) => set({ [name]: e.target.value })} />
    </div>
  );

  const queries = settings.queries ?? [];
  const setQuery = (index: number, patch: Partial<Query>) => set({ queries: queries.map((q, i) => (i === index ? { ...q, ...patch } : q)) });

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
            // Saving tests the connection straight away, so a wrong address or credential shows up now.
            void run("save", async () => {
              await api(path, { method: "PUT", body: body() });
              await api(`${path}/test`, { method: "POST" });
            });
          }}>
            {kind !== "AzureMonitor" && (
              <>
                {text("baseUrl", "Server address", kind === "Prometheus" ? "https://prometheus.example.com" : kind === "Loki" ? "https://loki.example.com" : "https://elastic.example.com:9200")}
                <div className="space-y-1">
                  <Label htmlFor={id("auth")}>Authentication</Label>
                  <Select items={authOptions.map((a) => ({ value: a, label: AUTH_LABELS[a] }))} value={settings.auth ?? "none"}
                          onValueChange={(v) => { if (v) set({ auth: v as Auth }); }}>
                    <SelectTrigger id={id("auth")} aria-label="Authentication"><SelectValue /></SelectTrigger>
                    <SelectContent>
                      {authOptions.map((a) => <SelectItem key={a} value={a}>{AUTH_LABELS[a]}</SelectItem>)}
                    </SelectContent>
                  </Select>
                </div>
              </>
            )}
            {kind === "AzureMonitor" && (
              <>
                {text("tenantId", "Tenant id", "00000000-0000-0000-0000-000000000000")}
                {text("clientId", "Client id (app registration)", "00000000-0000-0000-0000-000000000000")}
                {text("workspaceId", "Workspace id", "00000000-0000-0000-0000-000000000000")}
              </>
            )}
            {kind === "Loki" && (
              <>
                {text("query", "LogQL query", '{service_name=~"{services}"}')}
                <div className="grid gap-3 sm:grid-cols-2">
                  {text("serviceLabel", "Service label", "service_name")}
                  {text("levelLabel", "Level label", "level")}
                </div>
              </>
            )}
            {kind === "Elastic" && (
              <>
                {text("index", "Index pattern", "logs-*")}
                <div className="grid gap-3 sm:grid-cols-2">
                  {ELASTIC_FIELDS.map((f) => (
                    <div key={f.key} className="space-y-1">
                      <Label htmlFor={id(`field-${f.key}`)}>{f.label}</Label>
                      <Input id={id(`field-${f.key}`)} value={settings.fields?.[f.key] ?? ""} placeholder={f.fallback}
                             aria-invalid={!!fieldError(error, "fields")}
                             onChange={(e) => set({ fields: { ...settings.fields, [f.key]: e.target.value } })} />
                    </div>
                  ))}
                </div>
              </>
            )}
            {kind === "AzureMonitor" && (
              <div className="space-y-1">
                <Label htmlFor={id("query")}>KQL query (leave empty for the default AppTraces query)</Label>
                <Textarea id={id("query")} value={settings.query ?? ""} rows={4} className="font-mono"
                          aria-invalid={!!fieldError(error, "query")} onChange={(e) => set({ query: e.target.value })} />
              </div>
            )}
            {kind === "Prometheus" && (
              <fieldset className="space-y-2">
                <legend className="font-medium">Queries</legend>
                {queries.map((q, i) => (
                  <div key={i} className="flex flex-wrap items-end gap-2">
                    <div className="w-40 space-y-1">
                      <Label htmlFor={id(`q${i}-name`)}>Query {i + 1} name</Label>
                      <Input id={id(`q${i}-name`)} value={q.name} onChange={(e) => setQuery(i, { name: e.target.value })}
                             aria-invalid={!!fieldError(error, "queries")} />
                    </div>
                    <div className="min-w-48 flex-1 space-y-1">
                      <Label htmlFor={id(`q${i}-query`)}>Query {i + 1} PromQL</Label>
                      <Input id={id(`q${i}-query`)} value={q.query} className="font-mono" onChange={(e) => setQuery(i, { query: e.target.value })}
                             aria-invalid={!!fieldError(error, "queries")} />
                    </div>
                    <Button type="button" variant="outline" size="icon" aria-label={`Remove query ${i + 1}`} disabled={queries.length <= 1}
                            onClick={() => set({ queries: queries.filter((_, j) => j !== i) })}>
                      <Trash2 aria-hidden strokeWidth={1.75} />
                    </Button>
                  </div>
                ))}
                <Button type="button" variant="outline" disabled={queries.length >= MAX_QUERIES}
                        onClick={() => set({ queries: [...queries, { name: "", query: "" }] })}>
                  <Plus aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                  Add query
                </Button>
              </fieldset>
            )}
            {usesSecret && (
              <div className="space-y-1">
                <Label htmlFor={id("secret")}>
                  {kind === "AzureMonitor" ? "Credential: client secret" : `Credential: ${AUTH_LABELS[settings.auth ?? "none"].toLowerCase()}`}
                  {item.secretHint ? " (leave empty to keep the stored one)" : ""}
                </Label>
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
                                 description="The stored settings and credential are deleted. Investigations stop reading this source for this project."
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
