"use client";

import { OriginBadge } from "@/components/badges";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Badge } from "@/components/ui/badge";
import type { Hypothesis } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const statusStyles: Record<Hypothesis["status"], string> = {
  Supported: "border-emerald-500 bg-emerald-50 text-emerald-900",
  Proposed: "border-sky-400 bg-sky-50 text-sky-900",
  Challenged: "border-amber-500 bg-amber-50 text-amber-900",
  Rejected: "border-slate-400 bg-slate-100 text-slate-700",
};

const kindLabels: Record<string, string> = {
  code_change: "Code change",
  other_change: "Other change",
  deployment: "Release",
  outside_repository: "Outside the repository",
};

function HypothesisCard({ h }: { h: Hypothesis }) {
  return (
    <li className="space-y-2 rounded-lg border p-4">
      <div className="flex flex-wrap items-center gap-2">
        <span className="font-medium">#{h.rank} {kindLabels[h.kind] ?? h.kind}</span>
        <Badge variant="outline" className={statusStyles[h.status]}>{h.status}</Badge>
        <span className="text-xs text-muted-foreground" title="Heuristic ranking value. Not a probability.">
          Investigative score {h.investigativeScore.toFixed(2)}
        </span>
        <OriginBadge origin={h.origin} />
      </div>
      <p className="text-sm">{h.explanation}</p>
      <p className="text-xs text-muted-foreground">{h.scoreRationale}</p>
      <p className="text-xs text-muted-foreground">
        Evidence: {h.supportingEvidenceIds.length} supporting, {h.contradictingEvidenceIds.length} contradicting
        {h.affectedServices.length > 0 && <> · Services: {h.affectedServices.join(", ")}</>}
      </p>
      {h.critique.length > 0 && (
        <div>
          <p className="text-xs font-medium uppercase tracking-wide text-muted-foreground">Critic</p>
          <ul className="list-disc pl-5 text-sm text-muted-foreground">{h.critique.map((c) => <li key={c}>{c}</li>)}</ul>
        </div>
      )}
      {h.missingEvidence.length > 0 && (
        <div>
          <p className="text-xs font-medium uppercase tracking-wide text-muted-foreground">Missing evidence</p>
          <ul className="list-disc pl-5 text-sm text-muted-foreground">{h.missingEvidence.map((m) => <li key={m}>{m}</li>)}</ul>
        </div>
      )}
      {h.verificationPlan.length > 0 && (
        <div>
          <p className="text-xs font-medium uppercase tracking-wide text-muted-foreground">How to verify</p>
          <ol className="list-decimal pl-5 text-sm">{h.verificationPlan.map((v) => <li key={v}>{v}</li>)}</ol>
        </div>
      )}
    </li>
  );
}

export function HypothesisList({ investigationId, refreshKey }: { investigationId: string; refreshKey: number }) {
  const { data, error, loading, reload } = useApi<Hypothesis[]>(`/investigations/${investigationId}/hypotheses`, refreshKey);
  return (
    <section aria-label="Hypotheses" className="space-y-3">
      <h3 className="text-base font-medium">Hypotheses</h3>
      <p className="text-xs text-muted-foreground">
        Ranked by investigative score: the reliability of supporting evidence minus that of contradicting evidence. It orders
        hypotheses; it is not a probability.
      </p>
      {loading && !data && <LoadingBlock rows={1} />}
      {error && <ErrorBlock message={error} onRetry={reload} />}
      {data && data.length === 0 && (
        <p className="text-sm text-muted-foreground">No hypotheses yet. They appear when the analyst and critic stage finishes.</p>
      )}
      {data && data.length > 0 && <ol className="space-y-3">{data.map((h) => <HypothesisCard key={h.id} h={h} />)}</ol>}
    </section>
  );
}
