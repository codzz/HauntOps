"use client";

import { OriginBadge } from "@/components/badges";
import { ErrorBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { eventLabel } from "@/lib/event-labels";
import type { IncidentEvent, Investigation, InvestigationStatus } from "@/lib/types";
import type { LiveState } from "@/lib/use-investigation-events";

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
  const result = typeof p.result === "string" ? p.result : null;
  const limitations = strings(p.limitations);
  const missing = strings(p.missingInformation);
  const notYet = strings(p.stagesNotYetAvailable);
  const evidenceCount = typeof p.evidenceCount === "number" ? p.evidenceCount : 0;
  if (!summary && !error && !note && !result && evidenceCount === 0 && limitations.length + missing.length + notYet.length === 0) return null;
  return (
    <div className="mt-2 space-y-2 rounded-md border bg-muted/30 p-3">
      {summary && <p>{summary}</p>}
      {evidenceCount > 0 && <p className="text-muted-foreground">Evidence collected: {evidenceCount} (see the Evidence tab)</p>}
      {error && <p className="text-destructive">Error: {error}</p>}
      {note && <p className="text-muted-foreground">{note}</p>}
      {result && <p className="text-muted-foreground">{result}</p>}
      {notYet.length > 0 && <p className="text-muted-foreground">Not available yet: {notYet.join(", ")}</p>}
      {limitations.length > 0 && (
        <div>
          <p className="text-xs font-semibold">Limitations</p>
          <ul className="list-disc space-y-0.5 pl-5 text-muted-foreground">{limitations.map((l) => <li key={l}>{l}</li>)}</ul>
        </div>
      )}
      {missing.length > 0 && (
        <div>
          <p className="text-xs font-semibold">Missing information</p>
          <ul className="list-disc space-y-0.5 pl-5 text-muted-foreground">{missing.map((m) => <li key={m}>{m}</li>)}</ul>
        </div>
      )}
    </div>
  );
}

export function StatusNote({ status, investigation }: { status: InvestigationStatus; investigation: Investigation }) {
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

/** Colour follows the stored event type only: finished, failed, unavailable or in progress. */
function dotClass(type: string) {
  if (/\.(completed|succeeded|executed|generated)$/.test(type) || type === "report.generated") return "bg-success";
  if (/\.(failed|dead_lettered|execution_failed)$/.test(type)) return "bg-destructive";
  if (/\.(unavailable|not_executed|rejected)$/.test(type)) return "bg-warning";
  return "bg-muted-foreground/60";
}

const time = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric", hour: "2-digit", minute: "2-digit", second: "2-digit" });

/** Persisted events only. Nothing here is animated or inferred: each line is a stored event. */
export function Timeline({ events, live, error }: { events: IncidentEvent[]; live: LiveState; error: string | null }) {
  return (
    <div className="space-y-4 rounded-card border bg-card px-5 py-4">
      <div className="flex flex-wrap items-center gap-2 text-xs text-muted-foreground">
        {/* A real connection state, not decoration. */}
        <span className={live === "live" ? "size-2 rounded-full bg-success" : "size-2 rounded-full bg-muted-foreground/50"} aria-hidden />
        <span>{liveText[live]}</span>
        <span className="ml-auto tabular-nums">{events.length} event{events.length === 1 ? "" : "s"}</span>
      </div>
      {error && <ErrorBlock message={error} />}
      {events.length === 0 && !error && <p className="text-sm text-muted-foreground">No events recorded yet.</p>}
      <ol aria-label="Investigation timeline" className="relative ml-1 space-y-5 border-l pl-6">
        {events.map((e) => (
          <li key={e.id} className="relative">
            <span className={`absolute top-1 -left-[29px] size-2.5 rounded-full ring-4 ring-card ${dotClass(e.type)}`} aria-hidden />
            <div className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1">
              <span className="flex flex-wrap items-center gap-2">
                <span className="font-medium">{eventLabel(e)}</span>
                <OriginBadge origin={e.origin} />
              </span>
              <time dateTime={e.createdAt} className="text-xs text-muted-foreground tabular-nums">{time.format(new Date(e.createdAt))}</time>
            </div>
            <p className="font-mono text-[11px] text-muted-foreground/80">#{e.sequence} {e.type}</p>
            <EventDetails event={e} />
          </li>
        ))}
      </ol>
    </div>
  );
}
