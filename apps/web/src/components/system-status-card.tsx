"use client";

import { useState } from "react";
import { RotateCcw } from "lucide-react";
import { tone } from "@/components/badges";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { api } from "@/lib/api";
import { useApi } from "@/lib/use-api";

interface SystemStatus {
  version: string;
  profile: string;
  encryptionKeyConfigured: boolean;
  workers: { workerId: string; version: string; modelMode: string; sandboxReachable: boolean | null; startedAt: string; seenAt: string; healthy: boolean }[];
  model: { source: string; mode: string; provider: string | null; model: string | null; status: string | null; lastCheckResult: string | null };
  jobs: Record<string, number>;
  liveUpdatesWaiting: number;
  liveUpdatesUndeliverable: number;
  checkedAt: string;
}

function State({ ok, children }: { ok: boolean | null; children: React.ReactNode }) {
  const style = ok === null ? tone.muted : ok ? tone.success : tone.destructive;
  return <Badge variant="outline" className={style}>{children}</Badge>;
}

/** For administrators: is every part of HauntOps working, and which versions run. Read-only. */
export function SystemStatusCard() {
  const status = useApi<SystemStatus>("/admin/status");
  const [retrying, setRetrying] = useState(false);
  const [retryError, setRetryError] = useState<string | null>(null);

  async function retry() {
    setRetrying(true);
    setRetryError(null);
    try {
      await api("/admin/live-updates/retry", { method: "POST" });
    } catch (e) {
      setRetryError(e instanceof Error ? e.message : "Could not retry.");
    } finally {
      setRetrying(false);
      status.reload();
    }
  }
  const s = status.data;
  const healthyWorkers = s?.workers.filter((w) => w.healthy) ?? [];
  const sandbox = healthyWorkers.find((w) => w.sandboxReachable !== null)?.sandboxReachable ?? null;
  return (
    <Card>
      <CardHeader>
        <CardTitle>System status</CardTitle>
        <CardDescription>{s ? `API version ${s.version} · checked ${new Date(s.checkedAt).toLocaleTimeString()}` : "Whether every part of HauntOps is working."}</CardDescription>
      </CardHeader>
      <CardContent className="space-y-3 text-sm">
        {status.loading && !s && <LoadingBlock rows={2} />}
        {status.error && <ErrorBlock message={status.error} onRetry={status.reload} />}
        {s && (
          <dl className="grid grid-cols-[10rem_1fr] gap-x-3 gap-y-2" aria-label="System status">
            <dt className="text-muted-foreground">Worker</dt>
            <dd className="space-y-1">
              {s.workers.length === 0 && <State ok={false}>No worker has reported</State>}
              {s.workers.map((w) => (
                <p key={w.workerId} className="flex flex-wrap items-center gap-2">
                  <State ok={w.healthy}>{w.healthy ? "Running" : "Not responding"}</State>
                  <span>{w.workerId} · version {w.version} · last seen {new Date(w.seenAt).toLocaleTimeString()}</span>
                </p>
              ))}
              {s.workers.length > 0 && healthyWorkers.length === 0 && (
                <p className="text-xs text-muted-foreground">A worker reports every 30 seconds between jobs; during a long investigation it may look silent for a few minutes.</p>
              )}
            </dd>
            <dt className="text-muted-foreground">Test sandbox</dt>
            <dd><State ok={sandbox}>{sandbox === null ? "Not configured or unknown" : sandbox ? "Reachable" : "Not reachable"}</State></dd>
            <dt className="text-muted-foreground">Model</dt>
            <dd className="space-y-1">
              <p>
                {s.model.mode === "live" ? `Live: ${s.model.provider ?? "provider not set"}${s.model.model ? `, ${s.model.model}` : ""}` : "Recorded replay (no model calls)"}
                <span className="text-muted-foreground"> · {s.model.source === "database" ? "set in Settings" : "from .env"}</span>
              </p>
              {s.model.status && <State ok={s.model.status === "Connected" ? true : s.model.status === "Failed" ? false : null}>{s.model.status === "NotTested" ? "Not tested" : s.model.status}</State>}
            </dd>
            <dt className="text-muted-foreground">Credential storage</dt>
            <dd><State ok={s.encryptionKeyConfigured}>{s.encryptionKeyConfigured ? "Encryption key set" : "HAUNTOPS_ENCRYPTION_KEY missing"}</State></dd>
            <dt className="text-muted-foreground">Investigation jobs</dt>
            <dd>{Object.entries(s.jobs).map(([k, n]) => `${k} ${n}`).join(" · ")}</dd>
            <dt className="text-muted-foreground">Live updates</dt>
            <dd>
              <State ok={s.liveUpdatesUndeliverable === 0}>{s.liveUpdatesUndeliverable === 0 ? "Delivering" : `${s.liveUpdatesUndeliverable} could not be delivered`}</State>
              {s.liveUpdatesWaiting > 0 && <span className="ml-2 text-muted-foreground">{s.liveUpdatesWaiting} waiting</span>}
              {s.liveUpdatesUndeliverable > 0 && (
                <Button variant="outline" size="sm" className="ml-2" disabled={retrying} onClick={() => void retry()}>
                  <RotateCcw aria-hidden data-icon="inline-start" strokeWidth={1.75} />{retrying ? "Retrying…" : "Retry delivery"}
                </Button>
              )}
              {retryError && <p role="alert" className="text-destructive">{retryError}</p>}
            </dd>
          </dl>
        )}
      </CardContent>
    </Card>
  );
}
