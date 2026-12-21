"use client";

import { Hint } from "@/components/ui/tooltip";
import { useState } from "react";
import { ThumbsDown, ThumbsUp } from "lucide-react";
import { OriginBadge, tone } from "@/components/badges";
import { CappedNote, ErrorBlock, LoadingBlock } from "@/components/states";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { ApiError, api, apiPage } from "@/lib/api";
import type { Hypothesis } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { cn } from "@/lib/utils";

const statusStyles: Record<Hypothesis["status"], string> = {
  Supported: tone.success,
  Proposed: tone.info,
  Challenged: tone.warning,
  Rejected: tone.muted,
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

/**
 * "Was this the cause?" Any project member answers; the verdicts build the investigator's accuracy figure on the
 * overview. Clicking the chosen answer again clears it.
 */
function Verdict({ h, onChanged }: { h: Hypothesis; onChanged: () => void }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const current = h.feedback?.verdict ?? null;

  async function give(verdict: "Confirmed" | "Rejected") {
    setBusy(true);
    setError(null);
    try {
      await api(`/hypotheses/${h.id}/feedback`, { method: "PUT", body: JSON.stringify({ verdict: current === verdict ? null : verdict }) });
      onChanged();
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Could not save the verdict.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="flex flex-wrap items-center gap-2" role="group" aria-label={`Verdict on hypothesis ${h.rank}`}>
      <span className="text-xs text-muted-foreground">Was this the cause?</span>
      <Button size="xs" variant={current === "Confirmed" ? "default" : "outline"} aria-pressed={current === "Confirmed"} disabled={busy}
              onClick={() => void give("Confirmed")}>
        <ThumbsUp aria-hidden data-icon="inline-start" strokeWidth={1.75} />
        Yes, the cause
      </Button>
      <Button size="xs" variant={current === "Rejected" ? "default" : "outline"} aria-pressed={current === "Rejected"} disabled={busy}
              onClick={() => void give("Rejected")}>
        <ThumbsDown aria-hidden data-icon="inline-start" strokeWidth={1.75} />
        Not the cause
      </Button>
      {h.feedback && (
        <span className="text-xs text-muted-foreground">
          {h.feedback.givenBy ? `by ${h.feedback.givenBy}, ` : ""}{new Date(h.feedback.givenAt).toLocaleDateString()}
        </span>
      )}
      {error && <span role="alert" className="text-xs text-destructive">{error}</span>}
    </div>
  );
}

function HypothesisCard({ h, onChanged }: { h: Hypothesis; onChanged: () => void }) {
  const leading = h.rank === 1;
  return (
    <li className={cn("rounded-card border bg-card px-5", leading && "border-primary/60 shadow-[inset_3px_0_0_var(--primary)]")}>
      <div className="flex gap-4 pt-4 pb-2">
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
            <Hint label="Heuristic ranking value. Not a probability.">
            <span tabIndex={0} className="cursor-help rounded-md text-right outline-none focus-visible:ring-2 focus-visible:ring-ring/50">
              <span className="block text-lg leading-6 font-semibold tabular-nums">{h.investigativeScore.toFixed(2)}</span>
              <span className="block text-[11px] text-muted-foreground underline decoration-dotted underline-offset-3">Investigative score</span>
            </span>
            </Hint>
          </div>
          <p className="leading-6">{h.explanation}</p>
          <Verdict h={h} onChanged={onChanged} />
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
      <p className="pb-4 pl-12 font-mono text-[11px] text-muted-foreground">{h.scoreRationale}</p>
    </li>
  );
}

export function HypothesisList({ investigationId, refreshKey }: { investigationId: string; refreshKey: number }) {
  const page = useApi<{ total: number; items: Hypothesis[] }>(
    `/investigations/${investigationId}/hypotheses`, refreshKey, { fetcher: (p) => apiPage<Hypothesis>(p) });
  const { error, loading, reload } = page;
  const data = page.data?.items ?? null;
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
        <p className="rounded-card border border-dashed py-10 text-center text-muted-foreground">No hypotheses yet. They appear when the analyst and critic stage finishes.</p>
      )}
      {data && data.length > 0 && <ol className="space-y-3">{data.map((h) => <HypothesisCard key={h.id} h={h} onChanged={reload} />)}</ol>}
      {page.data && <CappedNote shown={page.data.items.length} total={page.data.total} noun="hypotheses" />}
    </section>
  );
}
