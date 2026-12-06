"use client";

import { KeyRound, PowerOff, RefreshCw } from "lucide-react";
import { ConfirmButton } from "@/components/confirm-button";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { api } from "@/lib/api";
import { useApi } from "@/lib/use-api";

interface AlertToken {
  configured: boolean;
  hint: string | null;
  createdAt: string | null;
  lastUsedAt: string | null;
  alertmanagerUrl: string;
  grafanaUrl: string;
}

interface Props {
  projectId: string;
  version: number;
  busy: boolean;
  /** Creates or replaces the token; the card shows the new value once. */
  onCreate: () => void;
  onDelete: () => void;
}

export function createAlertToken(projectId: string) {
  return api<{ value: string }>(`/projects/${projectId}/alert-token`, { method: "POST" });
}

/** The bearer token of the Alertmanager and Grafana receivers. Owners only. */
export function AlertTokenSection({ projectId, version, busy, onCreate, onDelete }: Props) {
  const token = useApi<AlertToken>(`/projects/${projectId}/alert-token`, version);
  return (
    <section aria-label="Alertmanager and Grafana" className="space-y-2">
      <h3 className="flex items-center gap-2 font-medium">
        Alertmanager and Grafana {token.data && <Badge variant="outline">{token.data.configured ? "Enabled" : "Disabled"}</Badge>}
      </h3>
      <p className="text-muted-foreground">
        Point a webhook at <code className="break-all">{token.data?.alertmanagerUrl ?? "…/alertmanager"}</code> or{" "}
        <code className="break-all">{token.data?.grafanaUrl ?? "…/grafana"}</code> and send{" "}
        <code>Authorization: Bearer &lt;token&gt;</code>. Each firing alert creates an incident. Nothing is investigated
        automatically. See docs/ingestion.md.
      </p>
      {token.loading && !token.data && <LoadingBlock rows={1} />}
      {token.error && <ErrorBlock message={token.error} onRetry={token.reload} />}
      {token.data?.configured && (
        <p>
          Alert token <code>{token.data.hint}</code> · created {when(token.data.createdAt, "")} · last used{" "}
          {when(token.data.lastUsedAt, "never")}
        </p>
      )}
      {token.data && (
        <div className="flex flex-wrap gap-2">
          {token.data.configured ? (
            <>
              <ConfirmButton variant="default" size="default" disabled={busy}
                             title="Replace the alert token?"
                             description="The current token stops working immediately. Senders must switch to the new one."
                             confirmLabel="Replace token"
                             confirmIcon={<RefreshCw aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
                             onConfirm={onCreate}>
                <RefreshCw aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                Replace token
              </ConfirmButton>
              <ConfirmButton size="default" disabled={busy}
                             title="Disable the alert receivers?"
                             description="The alert token is deleted and alerts from Alertmanager and Grafana are refused until you create a new one."
                             confirmLabel="Disable receivers"
                             confirmIcon={<PowerOff aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
                             onConfirm={onDelete}>
                <PowerOff aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                Disable receivers
              </ConfirmButton>
            </>
          ) : (
            <Button disabled={busy} onClick={onCreate}>
              <KeyRound aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              Create alert token
            </Button>
          )}
        </div>
      )}
    </section>
  );
}

function when(value: string | null, fallback: string) {
  return value ? new Date(value).toLocaleString() : fallback;
}
