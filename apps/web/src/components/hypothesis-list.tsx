"use client";

import { OriginBadge } from "@/components/badges";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Badge } from "@/components/ui/badge";
import type { Hypothesis } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { cn } from "@/lib/utils";

const statusStyles: Record<Hypothesis["status"], string> = {
  Supported: "border-emerald-300 bg-emerald-50 text-emerald-900 dark:border-emerald-800 dark:bg-emerald-950/40 dark:text-emerald-200",
  Proposed: "border-sky-300 bg-sky-50 text-sky-900 dark:border-sky-800 dark:bg-sky-950/40 dark:text-sky-200",
  Challenged: "border-amber-300 bg-amber-50 text-amber-900 dark:border-amber-800 dark:bg-amber-950/40 dark:text-amber-200",
  Rejected: "border-slate-300 bg-slate-100 text-slate-700 dark:border-slate-700 dark:bg-slate-800 dark:text-slate-300",
};

const kindLabels: Record<string, string> = {
  code_change: "Code change",
  other_change: "Other change",
  deployment: "Release",
  outside_repository: "Outside the repository",
};

function Block({ title, children }: { title: string; children: React.ReactNode }) {
  return (
    <div className="space-y-1.5">
      <h3 className="text-xs font-semibold">{title}</h3>
      {children}
    </div>
  );
}

function HypothesisCard({ h }: { h: Hypothesis }) {
  const leading = h.rank === 1;
  return (
    <li className={cn("overflow-hidden rounded-lg border bg-card", leading && "border-primary/40 ring-1 ring-primary/15")}>
      <div className="flex gap-4 p-4">
        <span
          aria-hidden
          className={cn(
            "grid size-8 shrink-0 place-items-center rounded-full text-xs font-semibold tabular-nums",
            leading ? "bg-primary text-primary-foreground" : "border bg-secondary text-muted-foreground",
          )}
        >
          {h.rank}
        </span>
        <div className="min-w-0 flex-1 space-y-3">
          <div className="flex flex-wrap items-start justify-between gap-x-4 gap-y-2">
            <div className="flex flex-wrap items-center gap-2">
              <span className="font-semibold">#{h.rank} {kindLabels[h.kind] ?? h.kind}</span>
              <Badge variant="outline" className={cn("h-6 rounded-md", statusStyles[h.status])}>{h.status}</Badge>
              <OriginBadge origin={h.origin} />
            </div>
            <span className="text-right" title="Heuristic ranking value. Not a probability.">
              <span className="block text-lg leading-6 font-semibold tabular-nums">{h.investigativeScore.toFixed(2)}</span>
              <span className="block text-[11px] text-muted-foreground">Investigative score</span>
            </span>
          </div>
          <p className="leading-6">{h.explanation}</p>
          <p className="text-xs text-muted-foreground">
            {h.supportingEvidenceIds.length} supporting, {h.contradictingEvidenceIds.length} contradicting
            {h.affectedServices.length > 0 && <> · Services: {h.affectedServices.join(", ")}</>}
          </p>
          <div className="grid gap-4 md:grid-cols-2">
            {h.verificationPlan.length > 0 && (
              <Block title="How to verify">
                <ol className="list-decimal space-y-0.5 pl-5">{h.verificationPlan.map((v) => <li key={v}>{v}</li>)}</ol>
              </Block>
            )}
            {h.critique.length > 0 && (
              <Block title="Critic">
                <ul className="list-disc space-y-0.5 pl-5 text-muted-foreground">{h.critique.map((c) => <li key={c}>{c}</li>)}</ul>
              </Block>
            )}
            {h.missingEvidence.length > 0 && (
              <Block title="Missing evidence">
                <ul className="list-disc space-y-0.5 pl-5 text-muted-foreground">{h.missingEvidence.map((m) => <li key={m}>{m}</li>)}</ul>
              </Block>
            )}
          </div>
        </div>
      </div>
      <p className="border-t bg-muted/30 px-4 py-2 font-mono text-[11px] text-muted-foreground">{h.scoreRationale}</p>
    </li>
  );
}

export function HypothesisList({ investigationId, refreshKey }: { investigationId: string; refreshKey: number }) {
  const { data, error, loading, reload } = useApi<Hypothesis[]>(`/investigations/${investigationId}/hypotheses`, refreshKey);
  return (
    <section aria-label="Hypotheses" className="space-y-3">
      <div className="space-y-1">
        <h2 className="text-sm font-semibold">Hypotheses</h2>
        <p className="text-xs text-muted-foreground">
          Ranked by investigative score: the reliability of supporting evidence minus that of contradicting evidence. It orders
          hypotheses; it is not a probability.
        </p>
      </div>
      {loading && !data && <LoadingBlock rows={2} />}
      {error && <ErrorBlock message={error} onRetry={reload} />}
      {data && data.length === 0 && (
        <p className="rounded-lg border border-dashed px-4 py-6 text-center text-muted-foreground">No hypotheses yet. They appear when the analyst and critic stage finishes.</p>
      )}
      {data && data.length > 0 && <ol className="space-y-3">{data.map((h) => <HypothesisCard key={h.id} h={h} />)}</ol>}
    </section>
  );
}
