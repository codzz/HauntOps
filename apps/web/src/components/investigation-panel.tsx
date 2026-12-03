"use client";

import { useState } from "react";
import { OriginBadge } from "@/components/badges";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { api } from "@/lib/api";
import { eventLabel } from "@/lib/event-labels";
import type { Investigation } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { type LiveState, useInvestigationEvents } from "@/lib/use-investigation-events";

const liveText: Record<LiveState, string> = {
  connecting: "Connecting to live updates…",
  live: "Live",
  reconnecting: "Reconnecting… missed events are fetched from history when the connection returns",
  offline: "Live updates unavailable. Showing saved history; reload to refresh.",
};

function JobState({ investigation }: { investigation: Investigation }) {
  if (investigation.status === "Queued" && investigation.jobStatus === "Queued") {
    return (
      <p className="text-sm text-muted-foreground">
        Queued. Waiting for an investigation worker to claim the job. No worker has picked it up yet.
      </p>
    );
  }
  if (investigation.jobStatus === "DeadLettered" || investigation.status === "Failed") {
    return (
      <Alert variant="destructive">
        <AlertDescription>
          The investigation failed after {investigation.jobAttempts} of {investigation.jobMaxAttempts} attempts.
          {investigation.jobLastError && <> Last error: {investigation.jobLastError}</>}
        </AlertDescription>
      </Alert>
    );
  }
  return null;
}

function Timeline({ investigation }: { investigation: Investigation }) {
  const { events, live, error } = useInvestigationEvents(investigation.id);
  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-center gap-2 text-xs text-muted-foreground">
        <span className={live === "live" ? "h-2 w-2 rounded-full bg-emerald-500" : "h-2 w-2 rounded-full bg-slate-400"} aria-hidden />
        <span>{liveText[live]}</span>
      </div>
      {error && <ErrorBlock message={error} />}
      {events.length === 0 && !error && <p className="text-sm text-muted-foreground">No events recorded yet.</p>}
      <ol aria-label="Investigation timeline" className="relative space-y-3 border-l pl-5">
        {events.map((e) => (
          <li key={e.id} className="relative">
            <span className="absolute -left-[26px] top-1.5 h-2.5 w-2.5 rounded-full bg-slate-900" aria-hidden />
            <div className="flex flex-wrap items-center gap-2">
              <span className="font-medium">{eventLabel(e.type)}</span>
              <OriginBadge origin={e.origin} />
            </div>
            <p className="text-xs text-muted-foreground">
              {new Date(e.createdAt).toLocaleString()} · #{e.sequence} · <code>{e.type}</code>
            </p>
          </li>
        ))}
      </ol>
    </div>
  );
}

export function InvestigationPanel({ incidentId, onStarted }: { incidentId: string; onStarted: () => void }) {
  const investigations = useApi<Investigation[]>(`/incidents/${incidentId}/investigations`);
  const [busy, setBusy] = useState(false);
  const [startError, setStartError] = useState<string | null>(null);
  const latest = investigations.data?.[0] ?? null;
  const active = latest && (latest.status === "Queued" || latest.status === "Running");

  async function start() {
    setBusy(true);
    setStartError(null);
    try {
      await api<Investigation>(`/incidents/${incidentId}/investigate`, { method: "POST" });
      investigations.reload();
      onStarted();
    } catch (e) {
      setStartError(e instanceof Error ? e.message : "Could not start the investigation.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex flex-wrap items-center gap-2">
          Live investigation
          {latest && <Badge variant="outline">{latest.status}</Badge>}
          {latest && <OriginBadge origin={latest.modelOrigin} />}
        </CardTitle>
      </CardHeader>
      <CardContent className="space-y-4 text-sm">
        {investigations.loading && <LoadingBlock rows={1} />}
        {investigations.error && <ErrorBlock message={investigations.error} onRetry={investigations.reload} />}
        {investigations.data && !latest && (
          <p className="text-muted-foreground">No investigation has run for this incident.</p>
        )}
        {latest && <JobState investigation={latest} />}
        {latest?.modelOrigin === "Recorded" && (
          <p className="text-xs text-muted-foreground">
            Model mode is replay: agent output for this investigation will come from a recorded run, not a live model call.
          </p>
        )}
        {investigations.data && (
          <Button onClick={start} disabled={busy || !!active}>
            {busy ? "Starting…" : active ? "Investigation in progress" : latest ? "Investigate again" : "Investigate"}
          </Button>
        )}
        {startError && (
          <Alert variant="destructive" role="alert">
            <AlertDescription>{startError}</AlertDescription>
          </Alert>
        )}
        {latest && <Timeline key={latest.id} investigation={latest} />}
      </CardContent>
    </Card>
  );
}
