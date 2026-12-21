"use client";

import { Hint } from "@/components/ui/tooltip";
import { Activity, Bug, Rocket, FileCode2, FlaskConical, GitCommitHorizontal, ScrollText, Search } from "lucide-react";
import { OriginBadge } from "@/components/badges";
import { CappedNote, ErrorBlock, LoadingBlock } from "@/components/states";
import { Badge } from "@/components/ui/badge";
import { apiPage } from "@/lib/api";
import type { Evidence } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const typeIcon: Record<Evidence["type"], typeof Bug> = {
  Log: ScrollText,
  Commit: GitCommitHorizontal,
  SourceFile: FileCode2,
  Analyzer: Search,
  Reproduction: FlaskConical,
  Other: Bug,
  Metric: Activity,
  Deployment: Rocket,
};

const date = new Intl.DateTimeFormat(undefined, { dateStyle: "medium", timeStyle: "short" });

function EvidenceCard({ item }: { item: Evidence }) {
  const recordCount = typeof item.metadata.recordCount === "number" ? item.metadata.recordCount : null;
  const Icon = typeIcon[item.type] ?? Bug;
  return (
    <li className="rounded-card border bg-card px-5">
      <div className="flex gap-3 pt-4 pb-2">
        <span aria-hidden className="grid size-8 shrink-0 place-items-center rounded-md border bg-secondary">
          <Icon className="size-4 text-muted-foreground" strokeWidth={1.75} />
        </span>
        <div className="min-w-0 flex-1 space-y-2">
          <div className="flex flex-wrap items-start justify-between gap-x-3 gap-y-1.5">
            <p className="min-w-0 flex-1 font-semibold break-words">{item.title}</p>
            <span className="flex shrink-0 items-center gap-1.5">
              <Badge variant="outline" className="h-6 rounded-md">{item.type}</Badge>
              <OriginBadge origin={item.origin} />
            </span>
          </div>
          <p className="leading-6 text-muted-foreground">{item.summary}</p>
          {item.excerpt && (
            // Rendered as text. Excerpts come from logs and other untrusted sources and are already redacted.
            <pre className="max-h-48 overflow-auto rounded-md border bg-muted/50 p-3 font-mono text-xs leading-5 whitespace-pre-wrap break-words">{item.excerpt}</pre>
          )}
        </div>
      </div>
      <dl className="flex flex-wrap gap-x-6 gap-y-1 pb-4 pl-11 text-xs">
        <div className="flex gap-1.5">
          <dt className="text-muted-foreground">Reliability</dt>
          <dd>
            <Hint label="A weight used when ranking hypotheses. Not a probability.">
              <span tabIndex={0} className="cursor-help rounded-sm font-medium tabular-nums underline decoration-dotted decoration-muted-foreground/60 underline-offset-3 outline-none focus-visible:ring-2 focus-visible:ring-ring/50">{item.reliability.toFixed(2)}</span>
            </Hint>
          </dd>
        </div>
        <div className="flex gap-1.5">
          <dt className="text-muted-foreground">Collected by</dt>
          <dd className="font-medium">{item.provider}</dd>
        </div>
        <div className="flex gap-1.5">
          <dt className="text-muted-foreground">Original time</dt>
          <dd className="font-medium">{item.occurredAt ? date.format(new Date(item.occurredAt)) : "Unknown"}</dd>
        </div>
        <div className="flex min-w-0 gap-1.5">
          <dt className="text-muted-foreground">Source</dt>
          <Hint label={item.sourceRef ?? "None recorded"} className="font-mono break-all">
            <dd tabIndex={0} className="min-w-0 truncate rounded-sm outline-none focus-visible:ring-2 focus-visible:ring-ring/50 font-mono">
              {item.sourceRef ?? "None recorded"}{recordCount !== null && ` (${recordCount} records)`}
            </dd>
          </Hint>
        </div>
        {item.reliabilityNotes && (
          <div className="flex w-full gap-1.5">
            <dt className="shrink-0 text-muted-foreground">Notes</dt>
            <dd>{item.reliabilityNotes}</dd>
          </div>
        )}
      </dl>
    </li>
  );
}

export function EvidenceList({ incidentId, investigationId, refreshKey }: { incidentId: string; investigationId: string; refreshKey: number }) {
  const page = useApi<{ total: number; items: Evidence[] }>(
    `/incidents/${incidentId}/evidence?investigationId=${investigationId}`, refreshKey, { fetcher: (p) => apiPage<Evidence>(p) });
  const { error, loading, reload } = page;
  const data = page.data?.items ?? null;
  return (
    <section aria-label="Evidence" className="space-y-3">
      <div className="flex flex-wrap items-baseline justify-between gap-2">
        <h2 className="text-sm font-semibold">Evidence{data ? ` (${data.length})` : ""}</h2>
        <p className="text-xs text-muted-foreground">Every finding below points to its source. Excerpts are redacted.</p>
      </div>
      {loading && !data && <LoadingBlock rows={3} />}
      {error && <ErrorBlock message={error} onRetry={reload} />}
      {data && data.length === 0 && (
        <p className="rounded-card border border-dashed py-10 text-center text-muted-foreground">No evidence has been collected for this investigation yet.</p>
      )}
      {data && data.length > 0 && <ul className="space-y-3">{data.map((e) => <EvidenceCard key={e.id} item={e} />)}</ul>}
      {page.data && <CappedNote shown={page.data.items.length} total={page.data.total} noun="evidence items" />}
    </section>
  );
}
