"use client";

import { useState } from "react";
import { OriginBadge } from "@/components/badges";
import { LoadMoreFooter } from "@/components/list-controls";
import { EmptyBlock, ErrorBlock, LoadingBlock } from "@/components/states";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { ApiError, api } from "@/lib/api";
import type { LogSearchPage } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { logSearchPath, type LogSearch } from "@/lib/use-log-search";
import { cn } from "@/lib/utils";

const dateTime = new Intl.DateTimeFormat(undefined, { dateStyle: "medium", timeStyle: "medium" });
const formatTime = (iso: string) => dateTime.format(new Date(iso));
const levelClass: Record<string, string> = { error: "text-destructive", fatal: "text-destructive font-semibold", warn: "text-warning" };

/** The API names the filter it refused; show its message instead of the general one. */
async function fetchPage(path: string): Promise<LogSearchPage> {
  try {
    return await api<LogSearchPage>(path);
  } catch (e) {
    const detail = e instanceof ApiError ? Object.values(e.fieldErrors)[0]?.[0] : undefined;
    throw detail ? new Error(detail) : e;
  }
}

/** One search's records. The caller keys it by the search, so a new search starts from its first page. */
export function LogResults({ projectId, search }: { projectId: string; search: LogSearch }) {
  const [path] = useState(() => logSearchPath(projectId, search, Date.now()));
  const first = useApi<LogSearchPage>(path, "", { fetcher: fetchPage });
  const [more, setMore] = useState<LogSearchPage[]>([]);
  const [loadingMore, setLoadingMore] = useState(false);
  const [moreError, setMoreError] = useState<string | null>(null);

  if (first.error) return <ErrorBlock message={first.error} onRetry={first.reload} />;
  if (!first.data) return <LoadingBlock rows={6} rowClassName="h-9 rounded-sm" />;

  const pages = [first.data, ...more];
  const items = pages.flatMap((p) => p.items);
  const cursor = pages[pages.length - 1].nextCursor;
  const span = `${formatTime(first.data.from)} to ${formatTime(first.data.to)}`;

  async function loadMore() {
    setLoadingMore(true);
    setMoreError(null);
    try {
      const page = await fetchPage(`${path}&cursor=${encodeURIComponent(cursor!)}`);
      setMore((m) => [...m, page]);
    } catch (e) {
      setMoreError(e instanceof Error ? e.message : "Could not load more records.");
    } finally {
      setLoadingMore(false);
    }
  }

  if (items.length === 0 && !cursor)
    return <EmptyBlock title="No log records match" description={`Searched ${span}. Try a longer time range or fewer filters. Old records are deleted after the retention period.`} />;

  return (
    <div className="space-y-2">
      <div data-slot="table-panel" className="overflow-x-auto">
        <Table aria-label="Log records">
          <TableHeader>
            <TableRow>
              <TableHead>Time</TableHead>
              <TableHead>Level</TableHead>
              <TableHead className="hidden sm:table-cell">Service</TableHead>
              <TableHead className="w-full">Message</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {items.map((l) => (
              <TableRow key={l.id} className="align-top">
                <TableCell className="py-2 align-top text-muted-foreground tabular-nums"><time dateTime={l.loggedAt}>{formatTime(l.loggedAt)}</time></TableCell>
                <TableCell className={cn("py-2 align-top", levelClass[l.level])}>{l.level}</TableCell>
                <TableCell className="hidden max-w-48 truncate py-2 align-top sm:table-cell" title={l.service}>{l.service}</TableCell>
                {/* Log text is untrusted: rendered as a plain text child, never as HTML. The API redacts it on read. */}
                <TableCell className="min-w-64 py-2 align-top font-mono text-xs leading-5 whitespace-pre-wrap wrap-anywhere">
                  {l.message}
                  <OriginBadge origin={l.origin} className="ml-2 align-middle font-sans" />
                  {(l.requestId || l.traceId) && (
                    <span className="block text-muted-foreground">
                      {[l.requestId && `request ${l.requestId}`, l.traceId && `trace ${l.traceId}`].filter(Boolean).join(" · ")}
                    </span>
                  )}
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
        <LoadMoreFooter
          countText={`${items.length.toLocaleString()} ${items.length === 1 ? "record" : "records"}, ${span}`}
          hasMore={cursor !== null}
          onLoadMore={() => void loadMore()}
          loading={loadingMore}
          doneText="No older records in this range"
        />
      </div>
      {moreError && <ErrorBlock message={moreError} onRetry={() => void loadMore()} />}
    </div>
  );
}
