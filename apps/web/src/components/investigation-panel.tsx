"use client";

import { useState } from "react";
import { OriginBadge } from "@/components/badges";
import { EvidenceList } from "@/components/evidence-list";
import { HypothesisList } from "@/components/hypothesis-list";
import { ReportView } from "@/components/report-view";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { api } from "@/lib/api";
import { eventLabel, statusFromEvents } from "@/lib/event-labels";
import type { IncidentEvent, Investigation, InvestigationStatus } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { type LiveState, useInvestigationEvents } from "@/lib/use-investigation-events";

const liveText: Record<LiveState, string> = {
  connecting: "Connecting to live updates…",
  live: "Live",
  reconnecting: "Reconnecting… missed events are fetched from history when the connection returns",
  offline: "Live updates unavailable. Showing saved history; reload to refresh.",
};

function strings(value: unknown): string[] {
  return Array.isArray(value) ? value.filter((v): v is string => typeof v === "string") : [];
}

function EventDetails({ event }: { event: IncidentEvent }) {
  const p = event.payload;
  const summary = typeof p.summary === "string" ? p.summary : null;
  const error = typeof p.error === "string" ? p.error : null;
  const note = typeof p.note === "string" ? p.note : null;
  const limitations = strings(p.limitations);
  const missing = strings(p.missingInformation);
  const notYet = strings(p.stagesNotYetAvailable);
  const evidenceCount = typeof p.evidenceCount === "number" ? p.evidenceCount : 0;
  if (!summary && !error && !note && evidenceCount === 0 && limitations.length + missing.length + notYet.length === 0) return null;
  return (
    <div className="mt-1 space-y-1 text-sm">
      {summary && <p>{summary}</p>}
      {evidenceCount > 0 && <p className="text-muted-foreground">Evidence collected: {evidenceCount} (listed below)</p>}
      {error && <p className="text-destructive">Error: {error}</p>}
      {note && <p className="text-muted-foreground">{note}</p>}
      {notYet.length > 0 && <p className="text-muted-foreground">Not available yet: {notYet.join(", ")}</p>}
      {limitations.length > 0 && (
        <div>
          <p className="text-xs font-medium uppercase tracking-wide text-muted-foreground">Limitations</p>
          <ul className="list-disc pl-5 text-muted-foreground">{limitations.map((l) => <li key={l}>{l}</li>)}</ul>
        </div>
      )}
      {missing.length > 0 && (
        <div>
          <p className="text-xs font-medium uppercase tracking-wide text-muted-foreground">Missing information</p>
          <ul className="list-disc pl-5 text-muted-foreground">{missing.map((m) => <li key={m}>{m}</li>)}</ul>
        </div>
      )}
    </div>
  );
}

function StatusNote({ status, investigation }: { status: InvestigationStatus; investigation: Investigation }) {
  if (status === "Queued") {
    return (
      <p className="text-sm text-muted-foreground">
        Queued. Waiting for an investigation worker to claim the job. If this does not change, check that the worker
        service is running.
      </p>
    );
  }
  if (status === "Failed") {
    return (
      <Alert variant="destructive">
        <AlertDescription>
          The investigation failed.
          {investigation.jobLastError && <> Last error: {investigation.jobLastError}</>}
        </AlertDescription>
      </Alert>
    );
  }
  return null;
}

function Timeline({ events, live, error }: { events: IncidentEvent[]; live: LiveState; error: string | null }) {
  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-center gap-2 text-xs text-muted-foreground">
        <span className={live === "live" ? "h-2 w-2 rounded-full bg-emerald-500" : "h-2 w-2 rounded-full bg-slate-400"} aria-hidden />
        <span>{liveText[live]}</span>
      </div>
      {error && <ErrorBlock message={error} />}
      {events.length === 0 && !error && <p className="text-sm text-muted-foreground">No events recorded yet.</p>}
      <ol aria-label="Investigation timeline" className="relative space-y-4 border-l pl-5">
        {events.map((e) => (
          <li key={e.id} className="relative">
            <span className="absolute -left-[26px] top-1.5 h-2.5 w-2.5 rounded-full bg-slate-900" aria-hidden />
            <div className="flex flex-wrap items-center gap-2">
              <span className="font-medium">{eventLabel(e)}</span>
              <OriginBadge origin={e.origin} />
            </div>
            <p className="text-xs text-muted-foreground">
              {new Date(e.createdAt).toLocaleString()} · #{e.sequence} · <code>{e.type}</code>
            </p>
            <EventDetails event={e} />
          </li>
        ))}
      </ol>
    </div>
  );
}

function ActiveInvestigation({ investigation, onRestart, busy }: { investigation: Investigation; onRestart: () => void; busy: boolean }) {
  const { events, live, error } = useInvestigationEvents(investigation.id);
  // Persisted events are newer than the investigation record fetched at page load.
  const status = statusFromEvents(events) ?? investigation.status;
  const active = status === "Queued" || status === "Running";
  // Evidence is written in the same transaction as a stage's terminal event, so refetch when one arrives.
  const finishedStages = events.filter((e) => /^agent\.(completed|unavailable|failed)$/.test(e.type)).length;
  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-center gap-2">
        <Badge variant="outline">{status}</Badge>
        {/* The configured mode, not a claim about the output: "recorded run" labels appear only on events that replayed one. */}
        <Badge variant="outline" title="Model mode the investigation was queued with">
          {investigation.modelOrigin === "Recorded" ? "Replay mode" : "Live model mode"}
        </Badge>
      </div>
      <StatusNote status={status} investigation={investigation} />
      {investigation.modelOrigin === "Recorded" && (
        <p className="text-xs text-muted-foreground">
          Model mode is replay: model output can only come from a recorded run. Without a matching recording, agents say
          so instead of guessing.
        </p>
      )}
      <Button onClick={onRestart} disabled={busy || active}>
        {busy ? "Starting…" : active ? "Investigation in progress" : "Investigate again"}
      </Button>
      <Timeline events={events} live={live} error={error} />
      <ReportView incidentId={investigation.incidentId} investigationId={investigation.id} refreshKey={finishedStages} />
      <HypothesisList investigationId={investigation.id} refreshKey={finishedStages} />
      <EvidenceList incidentId={investigation.incidentId} investigationId={investigation.id} refreshKey={finishedStages} />
    </div>
  );
}

export function InvestigationPanel({ incidentId, onStarted }: { incidentId: string; onStarted: () => void }) {
  const investigations = useApi<Investigation[]>(`/incidents/${incidentId}/investigations`);
  const [busy, setBusy] = useState(false);
  const [startError, setStartError] = useState<string | null>(null);
  const latest = investigations.data?.[0] ?? null;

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
        <CardTitle>Live investigation</CardTitle>
      </CardHeader>
      <CardContent className="space-y-4 text-sm">
        {investigations.loading && !investigations.data && <LoadingBlock rows={1} />}
        {investigations.error && <ErrorBlock message={investigations.error} onRetry={investigations.reload} />}
        {investigations.data && !latest && (
          <>
            <p className="text-muted-foreground">No investigation has run for this incident.</p>
            <Button onClick={start} disabled={busy}>{busy ? "Starting…" : "Investigate"}</Button>
          </>
        )}
        {latest && <ActiveInvestigation key={latest.id} investigation={latest} onRestart={start} busy={busy} />}
        {startError && (
          <Alert variant="destructive" role="alert">
            <AlertDescription>{startError}</AlertDescription>
          </Alert>
        )}
      </CardContent>
    </Card>
  );
}
