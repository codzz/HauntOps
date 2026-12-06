"use client";

import { History } from "lucide-react";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { eventLabel } from "@/lib/event-labels";
import { useApi } from "@/lib/use-api";

interface HistoryEntry {
  id: string | null;
  type: string;
  investigationId: string | null;
  actor: string | null;
  source: string | null;
  payload: Record<string, unknown> | null;
  createdAt: string;
}

/** Everything that happened to the incident itself, oldest first, for every project member. */
export function IncidentHistory({ incidentId, refreshKey }: { incidentId: string; refreshKey: number }) {
  const history = useApi<HistoryEntry[]>(`/incidents/${incidentId}/history`, refreshKey);
  return (
    <Card>
      <CardHeader><CardTitle className="flex items-center gap-2"><History aria-hidden className="size-4" strokeWidth={1.75} />History</CardTitle></CardHeader>
      <CardContent className="text-sm">
        {history.loading && !history.data && <LoadingBlock rows={2} />}
        {history.error && <ErrorBlock message={history.error} onRetry={history.reload} />}
        {history.data && (
          <ol aria-label="Incident history" className="space-y-2">
            {history.data.map((e, i) => (
              <li key={e.id ?? `created-${i}`} className="flex flex-wrap items-baseline gap-x-2">
                <time dateTime={e.createdAt} className="text-xs text-muted-foreground tabular-nums">{new Date(e.createdAt).toLocaleString()}</time>
                <span>{eventLabel({ type: e.type, payload: e.payload ?? {} })}</span>
                {e.actor && <span className="text-muted-foreground">by {e.actor}</span>}
                {e.type === "incident.created" && e.source && <span className="text-muted-foreground">via {e.source}</span>}
                {e.type === "incident.resolved" && typeof e.payload?.note === "string" && (
                  <span className="w-full pl-0 text-muted-foreground sm:pl-36">“{e.payload.note}”</span>
                )}
              </li>
            ))}
          </ol>
        )}
      </CardContent>
    </Card>
  );
}
