"use client";

import Link from "next/link";
import { Download, Printer } from "lucide-react";
import { OriginBadge } from "@/components/badges";
import { ReportText } from "@/components/report-text";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { buttonVariants } from "@/components/ui/button";
import type { DataOrigin } from "@/lib/types";
import { useApi } from "@/lib/use-api";

/** Mirrors contracts/incident-report.schema.json (the parts shown here). */
export interface ReportContent {
  origin: DataOrigin;
  generatedAt: string;
  headline: string;
  knownFacts: { text: string; evidenceRefs: string[] }[];
  unknowns: string[];
  timeline: { at: string; label: string; evidenceRefs: string[] }[];
  nextSteps: string[];
  similarIncidents: { id: string; title: string; resolvedAt: string | null; resolutionNote: string | null; origin: DataOrigin }[];
  limitations: string[];
}

export interface Report {
  id: string;
  origin: DataOrigin;
  createdAt: string;
  content: ReportContent;
  /** The current text: the latest edit, or the generated Markdown (revisionId null). */
  markdown: string;
  revisionId: string | null;
  editedBy: string | null;
  editedAt: string | null;
  revisionCount: number;
}

const time = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric", hour: "2-digit", minute: "2-digit" });

function Refs({ refs }: { refs: string[] }) {
  if (refs.length === 0) return null;
  return (
    <span className="ml-1 inline-flex gap-1 align-middle">
      {refs.map((r) => (
        <span key={r} className="rounded border bg-background px-1 font-mono text-[10px] leading-4 text-muted-foreground" title="Evidence reference in the downloaded report">({r})</span>
      ))}
    </span>
  );
}

/** One report section: a heading in the left column and its content on the right, like a printed document. */
function Part({ title, children }: { title: string; children: React.ReactNode }) {
  return (
    <div className="grid gap-2 border-t py-4 first:border-t-0 md:grid-cols-[11rem_1fr] md:gap-6">
      <h3 className="text-xs font-semibold text-muted-foreground md:pt-0.5">{title}</h3>
      <div className="min-w-0">{children}</div>
    </div>
  );
}

export function ReportView({ incidentId, investigationId, refreshKey }: { incidentId: string; investigationId: string; refreshKey: number }) {
  const query = `investigationId=${investigationId}`;
  const { data, error, loading, reload } = useApi<Report | null>(`/incidents/${incidentId}/report?${query}`, refreshKey);
  const r = data?.content;
  return (
    <section aria-label="Report" className="space-y-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 className="flex items-center gap-2 text-sm font-semibold">Report {data && <OriginBadge origin={data.origin} />}</h2>
        {data && (
          // A plain link: the API serves the Markdown as a download, so it is never rendered as HTML.
          <a href={`/api/v1/incidents/${incidentId}/report.md?${query}`} download data-slot="button" className={buttonVariants({ variant: "outline", size: "sm" })} role="button">
            <Download aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            {data.revisionId ? "Download text (edited)" : "Download Markdown"}
          </a>
        )}
        {data && (
          <Link href={`/print/incidents/${incidentId}`} data-slot="button" className={buttonVariants({ variant: "outline", size: "sm" })}>
            <Printer aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            Postmortem (print or PDF)
          </Link>
        )}
      </div>
      {loading && !data && <LoadingBlock rows={3} />}
      {error && <ErrorBlock message={error} onRetry={reload} />}
      {!loading && !error && !data && (
        <p className="rounded-lg border border-dashed px-4 py-6 text-center text-muted-foreground">No report yet. It is written when every stage of the investigation has finished.</p>
      )}
      {r && (
        <article className="overflow-hidden rounded-lg border bg-card">
          <header className="space-y-2 border-b bg-muted/30 px-5 py-4">
            <p className="text-[15px] leading-6 font-semibold">{r.headline}</p>
            <p className="text-xs text-muted-foreground">
              Generated {new Date(r.generatedAt).toLocaleString()} from stored records. No model wrote this report; references
              such as E1 point to the evidence list in the downloaded report.
            </p>
          </header>
          <div className="px-5">
            <Part title="What is known">
              {r.knownFacts.length === 0 ? (
                <p className="text-muted-foreground">Nothing is established by evidence.</p>
              ) : (
                <ul className="list-disc space-y-1 pl-5">{r.knownFacts.map((f) => <li key={f.text}>{f.text}<Refs refs={f.evidenceRefs} /></li>)}</ul>
              )}
            </Part>
            {r.unknowns.length > 0 && (
              <Part title="What remains unknown">
                <ul className="list-disc space-y-1 pl-5 text-muted-foreground">{r.unknowns.map((u) => <li key={u}>{u}</li>)}</ul>
              </Part>
            )}
            {r.timeline.length > 0 && (
              <Part title="Timeline">
                <ol aria-label="Report timeline" className="space-y-1.5">
                  {r.timeline.map((t) => (
                    <li key={`${t.at}-${t.label}`} className="grid grid-cols-[8.5rem_1fr] gap-3">
                      <time dateTime={t.at} className="text-xs leading-5 text-muted-foreground tabular-nums">{time.format(new Date(t.at))}</time>
                      <span>{t.label}<Refs refs={t.evidenceRefs} /></span>
                    </li>
                  ))}
                </ol>
              </Part>
            )}
            {r.nextSteps.length > 0 && (
              <Part title="Next steps">
                <ol className="list-decimal space-y-1 pl-5">{r.nextSteps.map((s) => <li key={s}>{s}</li>)}</ol>
              </Part>
            )}
            {r.similarIncidents.length > 0 && (
              <Part title="Similar resolved incidents">
                <p className="mb-1.5 text-xs text-muted-foreground">Hints, not evidence.</p>
                <ul className="space-y-1">
                  {r.similarIncidents.map((s) => (
                    <li key={s.id} className="flex flex-wrap items-center gap-x-2 gap-y-1">
                      <Link href={`/incidents/${s.id}`} className="font-medium underline-offset-2 hover:underline">{s.title}</Link>
                      <OriginBadge origin={s.origin} className="h-5 text-[10px]" />
                      {s.resolutionNote && <span className="text-muted-foreground">{s.resolutionNote}</span>}
                    </li>
                  ))}
                </ul>
              </Part>
            )}
            {r.limitations.length > 0 && (
              <Part title="Limitations">
                <ul className="list-disc space-y-1 pl-5 text-muted-foreground">{r.limitations.map((l) => <li key={l}>{l}</li>)}</ul>
              </Part>
            )}
          </div>
        </article>
      )}
      {data && <ReportText key={data.revisionId ?? data.id} incidentId={incidentId} investigationId={investigationId} report={data} onSaved={reload} />}
    </section>
  );
}
