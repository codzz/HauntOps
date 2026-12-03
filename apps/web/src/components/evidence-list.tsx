"use client";

import { OriginBadge } from "@/components/badges";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Badge } from "@/components/ui/badge";
import type { Evidence } from "@/lib/types";
import { useApi } from "@/lib/use-api";

function EvidenceCard({ item }: { item: Evidence }) {
  const recordCount = typeof item.metadata.recordCount === "number" ? item.metadata.recordCount : null;
  return (
    <li className="space-y-2 rounded-lg border p-4">
      <div className="flex flex-wrap items-center gap-2">
        <span className="font-medium">{item.title}</span>
        <Badge variant="outline">{item.type}</Badge>
        <OriginBadge origin={item.origin} />
      </div>
      <p className="text-sm">{item.summary}</p>
      {item.excerpt && (
        // Rendered as text. Excerpts come from logs and other untrusted sources and are already redacted.
        <pre className="max-h-48 overflow-auto rounded bg-muted p-3 font-mono text-xs whitespace-pre-wrap break-words">{item.excerpt}</pre>
      )}
      <dl className="grid gap-x-6 gap-y-1 text-xs text-muted-foreground sm:grid-cols-2">
        <div>
          <dt className="inline font-medium">Source reliability: </dt>
          <dd className="inline" title="A weight used when ranking hypotheses. Not a probability.">{item.reliability.toFixed(2)}</dd>
        </div>
        <div>
          <dt className="inline font-medium">Collected by: </dt>
          <dd className="inline">{item.provider}</dd>
        </div>
        <div>
          <dt className="inline font-medium">Original time: </dt>
          <dd className="inline">{item.occurredAt ? new Date(item.occurredAt).toLocaleString() : "unknown"}</dd>
        </div>
        <div>
          <dt className="inline font-medium">Source: </dt>
          <dd className="inline font-mono">{item.sourceRef ?? "none recorded"}{recordCount !== null && ` (${recordCount} records)`}</dd>
        </div>
        {item.reliabilityNotes && (
          <div className="sm:col-span-2">
            <dt className="inline font-medium">Notes: </dt>
            <dd className="inline">{item.reliabilityNotes}</dd>
          </div>
        )}
      </dl>
    </li>
  );
}

export function EvidenceList({ incidentId, investigationId, refreshKey }: { incidentId: string; investigationId: string; refreshKey: number }) {
  const { data, error, loading, reload } = useApi<Evidence[]>(
    `/incidents/${incidentId}/evidence?investigationId=${investigationId}`, refreshKey);
  return (
    <section aria-label="Evidence" className="space-y-3">
      <h3 className="text-base font-medium">Evidence</h3>
      {loading && !data && <LoadingBlock rows={2} />}
      {error && <ErrorBlock message={error} onRetry={reload} />}
      {data && data.length === 0 && (
        <p className="text-sm text-muted-foreground">No evidence has been collected for this investigation yet.</p>
      )}
      {data && data.length > 0 && <ul className="space-y-3">{data.map((e) => <EvidenceCard key={e.id} item={e} />)}</ul>}
    </section>
  );
}
