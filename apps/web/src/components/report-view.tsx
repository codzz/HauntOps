"use client";

import Link from "next/link";
import { OriginBadge } from "@/components/badges";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Button } from "@/components/ui/button";
import type { DataOrigin } from "@/lib/types";
import { useApi } from "@/lib/use-api";

/** Mirrors contracts/incident-report.schema.json (the parts shown here). */
interface ReportContent {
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

interface Report {
  id: string;
  origin: DataOrigin;
  createdAt: string;
  content: ReportContent;
}

export function ReportView({ incidentId, investigationId, refreshKey }: { incidentId: string; investigationId: string; refreshKey: number }) {
  const query = `investigationId=${investigationId}`;
  const { data, error, loading, reload } = useApi<Report | null>(`/incidents/${incidentId}/report?${query}`, refreshKey);
  const r = data?.content;
  return (
    <section aria-label="Report" className="space-y-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h3 className="flex items-center gap-2 text-base font-medium">Report {data && <OriginBadge origin={data.origin} />}</h3>
        {data && (
          // A plain link: the API serves the Markdown as a download, so it is never rendered as HTML.
          <a href={`/api/v1/incidents/${incidentId}/report.md?${query}`} download>
            <Button variant="outline" size="sm">Download Markdown</Button>
          </a>
        )}
      </div>
      {loading && !data && <LoadingBlock rows={1} />}
      {error && <ErrorBlock message={error} onRetry={reload} />}
      {!loading && !error && !data && (
        <p className="text-sm text-muted-foreground">No report yet. It is written when every stage of the investigation has finished.</p>
      )}
      {r && (
        <div className="space-y-3 rounded-lg border p-4 text-sm">
          <p className="font-medium">{r.headline}</p>
          <p className="text-xs text-muted-foreground">
            Generated {new Date(r.generatedAt).toLocaleString()} from stored records. No model wrote this report; references
            such as E1 point to the evidence list in the downloaded report.
          </p>
          <div>
            <p className="text-xs font-medium uppercase tracking-wide text-muted-foreground">What is known</p>
            {r.knownFacts.length === 0 ? (
              <p className="text-muted-foreground">Nothing is established by evidence.</p>
            ) : (
              <ul className="list-disc pl-5">{r.knownFacts.map((f) => <li key={f.text}>{f.text} <span className="text-muted-foreground">({f.evidenceRefs.join(", ")})</span></li>)}</ul>
            )}
          </div>
          {r.unknowns.length > 0 && (
            <div>
              <p className="text-xs font-medium uppercase tracking-wide text-muted-foreground">What remains unknown</p>
              <ul className="list-disc pl-5 text-muted-foreground">{r.unknowns.map((u) => <li key={u}>{u}</li>)}</ul>
            </div>
          )}
          {r.timeline.length > 0 && (
            <div>
              <p className="text-xs font-medium uppercase tracking-wide text-muted-foreground">Timeline</p>
              <ol aria-label="Report timeline" className="space-y-0.5">
                {r.timeline.map((t) => (
                  <li key={`${t.at}-${t.label}`}>
                    <span className="font-mono text-xs">{new Date(t.at).toLocaleString()}</span> {t.label}
                    {t.evidenceRefs.length > 0 && <span className="text-muted-foreground"> ({t.evidenceRefs.join(", ")})</span>}
                  </li>
                ))}
              </ol>
            </div>
          )}
          {r.nextSteps.length > 0 && (
            <div>
              <p className="text-xs font-medium uppercase tracking-wide text-muted-foreground">Next steps</p>
              <ol className="list-decimal pl-5">{r.nextSteps.map((s) => <li key={s}>{s}</li>)}</ol>
            </div>
          )}
          {r.similarIncidents.length > 0 && (
            <div>
              <p className="text-xs font-medium uppercase tracking-wide text-muted-foreground">Similar resolved incidents (hints, not evidence)</p>
              <ul className="list-disc pl-5">
                {r.similarIncidents.map((s) => (
                  <li key={s.id}>
                    <Link href={`/incidents/${s.id}`} className="underline-offset-2 hover:underline">{s.title}</Link>{" "}
                    <OriginBadge origin={s.origin} />
                    {s.resolutionNote && <span className="text-muted-foreground">: {s.resolutionNote}</span>}
                  </li>
                ))}
              </ul>
            </div>
          )}
        </div>
      )}
    </section>
  );
}
