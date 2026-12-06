"use client";

import { useState } from "react";
import { Ban, Check, KeyRound, PowerOff, RefreshCw, Webhook } from "lucide-react";
import { AlertTokenSection, createAlertToken } from "@/components/alert-token-section";
import { ConfirmButton } from "@/components/confirm-button";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { ApiError, api } from "@/lib/api";
import { useApi } from "@/lib/use-api";

interface Token {
  id: string;
  name: string;
  prefix: string;
  createdAt: string;
  lastUsedAt: string | null;
  revokedAt: string | null;
}

interface WebhookSecret {
  configured: boolean;
  hint: string | null;
  createdAt: string | null;
  lastUsedAt: string | null;
  url: string;
}

function when(value: string | null, fallback: string) {
  return value ? new Date(value).toLocaleString() : fallback;
}

/** Shows a new credential once. It is not stored in the browser and cannot be shown again. */
function ShowOnce({ label, value, onDone }: { label: string; value: string; onDone: () => void }) {
  return (
    <Alert role="status">
      <AlertTitle>{label}</AlertTitle>
      <AlertDescription className="space-y-2">
        <p>Copy it now. HauntOps stores only {label.includes("token") ? "a hash of it" : "an encrypted copy"} and will not show it again.</p>
        <code aria-label={label} className="block break-all rounded bg-muted p-2 font-mono text-xs">{value}</code>
        <Button size="sm" variant="outline" onClick={onDone}>
          <Check aria-hidden data-icon="inline-start" strokeWidth={1.75} />
          I have copied it
        </Button>
      </AlertDescription>
    </Alert>
  );
}

/** Project tokens for log ingestion, the alert webhook signing secret and the alert receiver token. Owners only. */
export function IngestionCard({ projectId }: { projectId: string }) {
  const [version, setVersion] = useState(0);
  const tokens = useApi<Token[]>(`/projects/${projectId}/tokens`, version);
  const webhook = useApi<WebhookSecret>(`/projects/${projectId}/webhook-secret`, version);
  const [name, setName] = useState("");
  const [shown, setShown] = useState<{ label: string; value: string } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function run<T>(action: () => Promise<T>, show?: (result: T) => { label: string; value: string }) {
    setBusy(true);
    setError(null);
    try {
      const result = await action();
      if (show) setShown(show(result));
      setVersion((v) => v + 1);
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Something went wrong.");
    } finally {
      setBusy(false);
    }
  }

  const rotate = () => void run(
    () => api<{ value: string }>(`/projects/${projectId}/webhook-secret`, { method: "POST" }),
    (r) => ({ label: "New webhook signing secret", value: r.value }));

  const active = (tokens.data ?? []).filter((t) => !t.revokedAt);
  return (
    <Card>
      <CardHeader><CardTitle>Sending data to this project</CardTitle></CardHeader>
      <CardContent className="space-y-5 text-sm">
        {shown && <ShowOnce label={shown.label} value={shown.value} onDone={() => setShown(null)} />}

        <section aria-label="Ingestion tokens" className="space-y-2">
          <h3 className="font-medium">Log ingestion tokens</h3>
          <p className="text-muted-foreground">
            Send <code>Authorization: Bearer &lt;token&gt;</code> to <code>POST /api/v1/projects/{projectId}/logs</code> (structured
            JSON) or <code>/api/v1/projects/{projectId}/otlp/v1/logs</code> (OpenTelemetry, OTLP/HTTP JSON). A token only writes
            logs to this project.
          </p>
          {tokens.loading && !tokens.data && <LoadingBlock rows={1} />}
          {tokens.error && <ErrorBlock message={tokens.error} onRetry={tokens.reload} />}
          {tokens.data && active.length === 0 && <p className="text-muted-foreground">No active tokens.</p>}
          {active.length > 0 && (
            <ul className="divide-y rounded-lg border">
              {active.map((t) => (
                <li key={t.id} className="flex flex-wrap items-center justify-between gap-2 p-3">
                  <span>
                    <span className="font-medium">{t.name}</span> <code className="text-xs">{t.prefix}…</code>
                    <span className="text-muted-foreground"> · created {when(t.createdAt, "")} · last used {when(t.lastUsedAt, "never")}</span>
                  </span>
                  <ConfirmButton disabled={busy}
                                 title={`Revoke ${t.name}?`}
                                 description="This token stops working immediately. Collectors that use it can no longer send logs to this project. This cannot be undone."
                                 confirmLabel="Revoke token"
                                 confirmIcon={<Ban aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
                                 onConfirm={() => void run(() => api(`/projects/${projectId}/tokens/${t.id}`, { method: "DELETE" }))}>
                    <Ban aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                    Revoke
                  </ConfirmButton>
                </li>
              ))}
            </ul>
          )}
          <form className="flex flex-wrap items-end gap-3" noValidate onSubmit={(e) => {
            e.preventDefault();
            void run(() => api<{ value: string }>(`/projects/${projectId}/tokens`, { method: "POST", body: JSON.stringify({ name }) }),
              (r) => { setName(""); return { label: "New ingestion token", value: r.value }; });
          }}>
            <div className="min-w-48 flex-1 space-y-1">
              <Label htmlFor="token-name">Token name</Label>
              <Input id="token-name" value={name} placeholder="otel-collector" onChange={(e) => setName(e.target.value)} />
            </div>
            <Button type="submit" disabled={busy || !name.trim()}>
              <KeyRound aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              Create token
            </Button>
          </form>
        </section>

        <section aria-label="Alert webhook" className="space-y-2">
          <h3 className="flex items-center gap-2 font-medium">
            Alert webhook {webhook.data && <Badge variant="outline">{webhook.data.configured ? "Enabled" : "Disabled"}</Badge>}
          </h3>
          <p className="text-muted-foreground">
            Each signed alert sent to <code>POST {webhook.data?.url ?? "/api/v1/webhooks/alerts/…"}</code> creates an incident.
            Sign <code>&lt;timestamp&gt;.&lt;body&gt;</code> with HMAC-SHA256 and send <code>X-HauntOps-Timestamp</code> and
            <code> X-HauntOps-Signature: sha256=&lt;hex&gt;</code>. See docs/ingestion.md.
          </p>
          {webhook.error && <ErrorBlock message={webhook.error} onRetry={webhook.reload} />}
          {webhook.data?.configured && (
            <p>Signing secret <code>{webhook.data.hint}</code> · created {when(webhook.data.createdAt, "")} · last used {when(webhook.data.lastUsedAt, "never")}</p>
          )}
          {webhook.data && (
            <div className="flex flex-wrap gap-2">
              {webhook.data.configured ? (
                <>
                  <ConfirmButton variant="default" size="default" disabled={busy}
                                 title="Rotate the signing secret?"
                                 description="The current secret stops working immediately. Senders must switch to the new one."
                                 confirmLabel="Rotate secret"
                                 confirmIcon={<RefreshCw aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
                                 onConfirm={rotate}>
                    <RefreshCw aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                    Rotate secret
                  </ConfirmButton>
                  <ConfirmButton size="default" disabled={busy}
                                 title="Disable the alert webhook?"
                                 description="The signing secret is deleted and signed alerts are refused until you enable the webhook again with a new secret."
                                 confirmLabel="Disable webhook"
                                 confirmIcon={<PowerOff aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
                                 onConfirm={() => void run(() => api(`/projects/${projectId}/webhook-secret`, { method: "DELETE" }))}>
                    <PowerOff aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                    Disable webhook
                  </ConfirmButton>
                </>
              ) : (
                <Button disabled={busy} onClick={rotate}>
                  <Webhook aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                  Enable webhook
                </Button>
              )}
            </div>
          )}
        </section>

        <AlertTokenSection projectId={projectId} version={version} busy={busy}
                           onCreate={() => void run(() => createAlertToken(projectId), (r) => ({ label: "New alert token", value: r.value }))}
                           onDelete={() => void run(() => api(`/projects/${projectId}/alert-token`, { method: "DELETE" }))} />
        {error && <Alert variant="destructive" role="alert"><AlertDescription>{error}</AlertDescription></Alert>}
      </CardContent>
    </Card>
  );
}
