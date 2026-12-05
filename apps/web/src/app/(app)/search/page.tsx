"use client";

import Link from "next/link";
import { useRouter, useSearchParams } from "next/navigation";
import { Suspense, useState } from "react";
import { FileText, Search, Siren, TextSearch } from "lucide-react";
import { OriginBadge } from "@/components/badges";
import { LoadMoreFooter } from "@/components/list-controls";
import { Page, Section } from "@/components/page";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { api } from "@/lib/api";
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
  /** Every match in the caller's projects; the hit lists hold one page. */
  incidentTotal: number;
  evidenceTotal: number;
}

type Kind = "incidents" | "evidence";

interface MoreHits<T> {
  items: T[];
  /** Hits the API returned for this kind after the first page, duplicates included; the next `skip` adds it. */
  fetched: number;
  total: number;
}

/**
 * One search section as a load-more list: the first page from the main response, then pages of `kind` appended
 * by "Load more", deduplicated by id. `Results` is keyed by the query, so a new query starts from scratch.
 */
function useMoreHits<T extends { id: string }>(
  q: string,
  kind: Kind,
  first: SearchResponse | null,
  pick: (r: SearchResponse) => { hits: T[]; total: number },
) {
  const [more, setMore] = useState<MoreHits<T> | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const firstPage = first ? pick(first) : { hits: [], total: 0 };
  const seen = new Set<string>();
  const items = [...firstPage.hits, ...(more?.items ?? [])].filter((h) => !seen.has(h.id) && seen.add(h.id));
  const total = more?.total ?? firstPage.total;
  const skip = firstPage.hits.length + (more?.fetched ?? 0);

  async function loadMore() {
    setLoading(true);
    setError(null);
    try {
      const page = pick(await api<SearchResponse>(`/search?q=${encodeURIComponent(q)}&kind=${kind}&skip=${skip}`));
      setMore((prev) => ({ items: [...(prev?.items ?? []), ...page.hits], fetched: (prev?.fetched ?? 0) + page.hits.length, total: page.total }));
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not load more.");
    } finally {
      setLoading(false);
    }
  }

  return {
    items,
    total,
    // Stop when the API has nothing further, even if duplicates kept the shown count below the total.
    hasMore: items.length < total && skip < total,
    loadMore: () => void loadMore(),
    loading,
    error,
  };
}

const MARK_START = "\u27E6";
const MARK_END = "\u27E7";
const date = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric", hour: "2-digit", minute: "2-digit" });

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
    parts.push(<mark key={key++} className="rounded-sm bg-amber-100 px-0.5 font-medium text-foreground dark:bg-amber-500/30">{rest.slice(start + 1, end)}</mark>);
    rest = rest.slice(end + 1);
  }
  return <p className="line-clamp-2 text-muted-foreground">{parts}</p>;
}

const pickIncidents = (r: SearchResponse) => ({ hits: r.incidents, total: r.incidentTotal });
const pickEvidence = (r: SearchResponse) => ({ hits: r.evidence, total: r.evidenceTotal });

/** Hits in one panel, ending in the footer strip: "20 of 57" and a text-only "Load more …" while more exist. */
function HitPanel({ more, label, children }: {
  more: ReturnType<typeof useMoreHits>;
  label: string;
  children: React.ReactNode;
}) {
  return (
    <>
      <div className="overflow-hidden rounded-lg border bg-card">
        <ul className="divide-y">{children}</ul>
        <LoadMoreFooter
          countText={`${more.items.length} of ${more.total}`}
          hasMore={more.hasMore}
          onLoadMore={more.loadMore}
          loading={more.loading}
          label={label}
        />
      </div>
      {more.error && <ErrorBlock message={more.error} onRetry={more.loadMore} />}
    </>
  );
}

function Results({ q }: { q: string }) {
  const { data, error, loading, reload } = useApi<SearchResponse>(`/search?q=${encodeURIComponent(q)}`);
  const incidents = useMoreHits(q, "incidents", data, pickIncidents);
  const evidence = useMoreHits(q, "evidence", data, pickEvidence);
  if (loading && !data) return <LoadingBlock rows={4} />;
  if (error) return <ErrorBlock message={error} onRetry={reload} />;
  if (!data) return null;
  if (incidents.total === 0 && evidence.total === 0) {
    return (
      <div className="rounded-lg border border-dashed px-6 py-10 text-center">
        <p className="text-sm font-semibold">No matches</p>
        <p className="mt-1 text-muted-foreground">Nothing in your projects matches &ldquo;{data.query}&rdquo;. Try another word form or fewer words.</p>
      </div>
    );
  }
  return (
    <div className="space-y-8">
      <Section aria-label="Matching incidents" title={`Incidents (${incidents.items.length} of ${incidents.total})`}>
        {incidents.items.length === 0 ? (
          <p className="text-muted-foreground">No incidents match.</p>
        ) : (
          <HitPanel more={incidents} label="Load more incidents">
            {incidents.items.map((i) => (
              <li key={i.id} className="flex gap-3 px-4 py-3">
                <Siren aria-hidden className="mt-0.5 size-4 shrink-0 text-muted-foreground" strokeWidth={1.75} />
                <div className="min-w-0 flex-1 space-y-1">
                  <div className="flex flex-wrap items-center gap-2">
                    <Link href={`/incidents/${i.id}`} className="font-medium underline-offset-2 hover:underline">{i.title}</Link>
                    <Badge variant="outline" className="h-5 rounded-md">{i.status}</Badge>
                    <OriginBadge origin={i.origin} className="h-5 text-[10px]" />
                  </div>
                  <p className="text-xs text-muted-foreground">{i.projectName} · {date.format(new Date(i.createdAt))}</p>
                  <Snippet text={i.snippet} />
                </div>
              </li>
            ))}
          </HitPanel>
        )}
      </Section>
      <Section aria-label="Matching evidence" title={`Evidence (${evidence.items.length} of ${evidence.total})`}>
        {evidence.items.length === 0 ? (
          <p className="text-muted-foreground">No evidence matches.</p>
        ) : (
          <HitPanel more={evidence} label="Load more evidence">
            {evidence.items.map((e) => (
              <li key={e.id} className="flex gap-3 px-4 py-3">
                <FileText aria-hidden className="mt-0.5 size-4 shrink-0 text-muted-foreground" strokeWidth={1.75} />
                <div className="min-w-0 flex-1 space-y-1">
                  <div className="flex flex-wrap items-center gap-2">
                    <span className="font-medium">{e.title}</span>
                    <Badge variant="outline" className="h-5 rounded-md">{e.type}</Badge>
                    <OriginBadge origin={e.origin} className="h-5 text-[10px]" />
                  </div>
                  <p className="text-xs text-muted-foreground">
                    In <Link href={`/incidents/${e.incidentId}`} className="font-medium text-foreground underline-offset-2 hover:underline">{e.incidentTitle}</Link>
                    {" · "}{date.format(new Date(e.collectedAt))}
                  </p>
                  <Snippet text={e.snippet} />
                </div>
              </li>
            ))}
          </HitPanel>
        )}
      </Section>
    </div>
  );
}

function SearchPageInner() {
  const params = useSearchParams();
  const router = useRouter();
  const q = params.get("q")?.trim() ?? "";
  const [text, setText] = useState(q);

  return (
    <div className="space-y-8">
      <div className="space-y-2">
        <form
          className="flex gap-2"
          onSubmit={(e) => {
            e.preventDefault();
            router.push(`/search?q=${encodeURIComponent(text.trim())}`);
          }}
        >
          <label className="relative min-w-0 flex-1">
            <span className="sr-only">Search incidents and evidence</span>
            <Search aria-hidden className="pointer-events-none absolute top-1/2 left-3 size-4 -translate-y-1/2 text-muted-foreground" />
            <Input
              aria-label="Search incidents and evidence"
              value={text}
              onChange={(e) => setText(e.target.value)}
              placeholder="For example: timeout payment"
              className="h-10 pl-9 text-sm"
              autoFocus={!q}
            />
          </label>
          <Button type="submit" size="lg" className="h-10 px-4" disabled={text.trim().length < 2}>
            <Search aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            Search
          </Button>
        </form>
        <p className="text-xs text-muted-foreground">
          Searches incident titles, descriptions and resolution notes, and evidence, in your projects. Word forms match
          (&ldquo;timeout&rdquo; finds &ldquo;timeouts&rdquo;). Use quotes for a phrase and a minus sign to exclude a word.
        </p>
      </div>
      {q.length >= 2 ? <Results key={q} q={q} /> : <p className="text-muted-foreground">Enter at least two characters.</p>}
    </div>
  );
}

export default function SearchPage() {
  return (
    <Page crumbs={[{ label: "Search", icon: TextSearch }]} width="default">
      <Suspense fallback={<LoadingBlock rows={1} />}>
        <SearchPageInner />
      </Suspense>
    </Page>
  );
}
