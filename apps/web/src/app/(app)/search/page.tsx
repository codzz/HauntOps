"use client";

import Link from "next/link";
import { useRouter, useSearchParams } from "next/navigation";
import { Suspense, useState } from "react";
import { OriginBadge } from "@/components/badges";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import type { DataOrigin } from "@/lib/types";
import { useApi } from "@/lib/use-api";

interface IncidentHit {
  id: string;
  projectName: string;
  title: string;
  status: string;
  severity: string;
  origin: DataOrigin;
  createdAt: string;
  snippet: string;
}

interface EvidenceHit {
  id: string;
  incidentId: string;
  incidentTitle: string;
  type: string;
  title: string;
  origin: DataOrigin;
  collectedAt: string;
  snippet: string;
}

interface SearchResponse {
  query: string;
  incidents: IncidentHit[];
  evidence: EvidenceHit[];
}

const MARK_START = "\u27E6";
const MARK_END = "\u27E7";

/** Snippets are untrusted text. Matched terms are wrapped in <mark> by splitting on markers, never by injecting HTML. */
function Snippet({ text }: { text: string }) {
  const parts: React.ReactNode[] = [];
  let rest = text;
  let key = 0;
  while (rest.length > 0) {
    const start = rest.indexOf(MARK_START);
    if (start < 0) {
      parts.push(rest);
      break;
    }
    const end = rest.indexOf(MARK_END, start + 1);
    if (end < 0) {
      parts.push(rest.replace(MARK_START, ""));
      break;
    }
    parts.push(rest.slice(0, start));
    parts.push(<mark key={key++} className="rounded bg-amber-200 px-0.5">{rest.slice(start + 1, end)}</mark>);
    rest = rest.slice(end + 1);
  }
  return <p className="text-sm text-muted-foreground">{parts}</p>;
}

function Results({ q }: { q: string }) {
  const { data, error, loading, reload } = useApi<SearchResponse>(`/search?q=${encodeURIComponent(q)}`);
  if (loading && !data) return <LoadingBlock rows={2} />;
  if (error) return <ErrorBlock message={error} onRetry={reload} />;
  if (!data) return null;
  if (data.incidents.length === 0 && data.evidence.length === 0) {
    return <p className="text-sm text-muted-foreground">Nothing in your projects matches &ldquo;{data.query}&rdquo;.</p>;
  }
  return (
    <div className="space-y-6">
      <section aria-label="Matching incidents" className="space-y-2">
        <h2 className="text-lg font-medium">Incidents ({data.incidents.length})</h2>
        {data.incidents.length === 0 && <p className="text-sm text-muted-foreground">No incidents match.</p>}
        <ul className="space-y-2">
          {data.incidents.map((i) => (
            <li key={i.id} className="rounded-lg border p-3">
              <div className="flex flex-wrap items-center gap-2">
                <Link href={`/incidents/${i.id}`} className="font-medium underline-offset-2 hover:underline">{i.title}</Link>
                <Badge variant="outline">{i.status}</Badge>
                <OriginBadge origin={i.origin} />
              </div>
              <p className="text-xs text-muted-foreground">{i.projectName} · {new Date(i.createdAt).toLocaleString()}</p>
              <Snippet text={i.snippet} />
            </li>
          ))}
        </ul>
      </section>
      <section aria-label="Matching evidence" className="space-y-2">
        <h2 className="text-lg font-medium">Evidence ({data.evidence.length})</h2>
        {data.evidence.length === 0 && <p className="text-sm text-muted-foreground">No evidence matches.</p>}
        <ul className="space-y-2">
          {data.evidence.map((e) => (
            <li key={e.id} className="rounded-lg border p-3">
              <div className="flex flex-wrap items-center gap-2">
                <span className="font-medium">{e.title}</span>
                <Badge variant="outline">{e.type}</Badge>
                <OriginBadge origin={e.origin} />
              </div>
              <p className="text-xs text-muted-foreground">
                In <Link href={`/incidents/${e.incidentId}`} className="underline-offset-2 hover:underline">{e.incidentTitle}</Link>
                {" · "}{new Date(e.collectedAt).toLocaleString()}
              </p>
              <Snippet text={e.snippet} />
            </li>
          ))}
        </ul>
      </section>
    </div>
  );
}

function SearchPageInner() {
  const params = useSearchParams();
  const router = useRouter();
  const q = params.get("q")?.trim() ?? "";
  const [text, setText] = useState(q);

  return (
    <div className="space-y-6">
      <h1 className="text-2xl font-semibold tracking-tight">Search</h1>
      <form
        className="flex flex-wrap items-end gap-3"
        onSubmit={(e) => {
          e.preventDefault();
          router.push(`/search?q=${encodeURIComponent(text.trim())}`);
        }}
      >
        <div className="min-w-64 flex-1 space-y-2">
          <Label htmlFor="search-text">Search incidents and evidence</Label>
          <Input id="search-text" value={text} onChange={(e) => setText(e.target.value)} placeholder="for example: timeout payment" />
        </div>
        <Button type="submit" disabled={text.trim().length < 2}>Search</Button>
      </form>
      <p className="text-xs text-muted-foreground">
        Full-text search over incident titles, descriptions and resolution notes, and evidence titles, summaries and
        excerpts, in the projects you belong to. Word forms match (&ldquo;timeout&rdquo; finds &ldquo;timeouts&rdquo;); use quotes
        for a phrase and a minus sign to exclude a word.
      </p>
      {q.length >= 2 ? <Results key={q} q={q} /> : <p className="text-sm text-muted-foreground">Enter at least two characters.</p>}
    </div>
  );
}

export default function SearchPage() {
  return (
    <Suspense fallback={<LoadingBlock rows={1} />}>
      <SearchPageInner />
    </Suspense>
  );
}
