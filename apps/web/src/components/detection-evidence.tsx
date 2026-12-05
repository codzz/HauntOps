"use client";

import { useState } from "react";
import { ChevronRight, History } from "lucide-react";
import { OriginBadge, tone } from "@/components/badges";
import { LoadMoreFooter } from "@/components/list-controls";
import { Facts } from "@/components/page";
import { CappedNote, EmptyBlock, ErrorBlock, LoadingBlock } from "@/components/states";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { apiPage } from "@/lib/api";
import type { DetectionOutcome, DetectionRecord, MatchingLogRecord } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { cn } from "@/lib/utils";

/** Rows per request of matching log records; the API's default and maximum (R12.2). */
const LOG_PAGE_SIZE = 50;

const dateTime = new Intl.DateTimeFormat(undefined, { dateStyle: "medium", timeStyle: "medium" });
const formatTime = (iso: string) => dateTime.format(new Date(iso));

const OUTCOMES: Record<DetectionOutcome, { label: string; className: string; description: string }> = {
  Opened: { label: "Opened", className: tone.info, description: "This burst opened the incident." },
  LinkedOpen: {
    label: "Linked",
    className: tone.muted,
    description: "The incident was already open, so this burst was linked to it. The incident itself was not changed.",
  },
  LinkedResolved: {
    label: "Linked after resolution",
    className: tone.warning,
    description: "The incident was resolved and this burst came within the cooldown, so it was linked without reopening the incident.",
  },
  NotOpenedLimit: {
    label: "Not opened: limit reached",
    className: tone.muted,
    description: "The detector had already opened its maximum number of incidents in that cycle, so this burst opened none.",
  },
};

function OutcomeBadge({ outcome }: { outcome: DetectionOutcome }) {
  // Unknown values from a newer API are shown as stored, never hidden.
  const o = OUTCOMES[outcome] ?? { label: String(outcome), className: tone.muted, description: "" };
  return (
    <Badge variant="outline" className={cn("h-6 rounded-md px-2 font-medium", o.className)} title={o.description || undefined}>
      {o.label}
    </Badge>
  );
}

const panel = "overflow-x-auto rounded-md border bg-card";

interface MorePages {
  /** The first-page path these pages extend; pages for another path are ignored. */
  key: string;
  items: MatchingLogRecord[];
  /** Rows fetched after the first page, duplicates included, so the next `skip` always moves forward. */
  fetched: number;
  total: number;
}

/**
 * The stored log records that formed one burst: the first 50, then further pages of 50 appended by "Load more",
 * deduplicated by id. The total comes from the API's `X-Total-Count` header.
 */
function useMatchingLogs(incidentId: string, detectionRecordId: string) {
  const path = `/incidents/${incidentId}/detections/logs?detectionRecordId=${encodeURIComponent(detectionRecordId)}&take=${LOG_PAGE_SIZE}`;
  const first = useApi<{ total: number; items: MatchingLogRecord[] }>(path, "", {
    fetcher: (p) => apiPage<MatchingLogRecord>(p),
  });
  const [more, setMore] = useState<MorePages | null>(null);
  const [loadingMore, setLoadingMore] = useState(false);
  const [moreError, setMoreError] = useState<{ key: string; message: string } | null>(null);
  const current = more?.key === path ? more : null;

  const firstItems = first.data?.items ?? [];
  const seen = new Set<string>();
  const items = [...firstItems, ...(current?.items ?? [])].filter((l) => !seen.has(l.id) && seen.add(l.id));
  const total = current?.total ?? first.data?.total ?? 0;
  const skip = firstItems.length + (current?.fetched ?? 0);

  async function loadMore() {
    setLoadingMore(true);
    setMoreError(null);
    try {
      const page = await apiPage<MatchingLogRecord>(`${path}&skip=${skip}`);
      setMore((prev) => {
        const base = prev?.key === path ? prev : null;
        return { key: path, items: [...(base?.items ?? []), ...page.items], fetched: (base?.fetched ?? 0) + page.items.length, total: page.total };
      });
    } catch (e) {
      setMoreError({ key: path, message: e instanceof Error ? e.message : "Could not load more records." });
    } finally {
      setLoadingMore(false);
    }
  }

  return {
    data: first.data ? { items, total } : null,
    error: first.error,
    loading: first.loading,
    reload: first.reload,
    hasMore: items.length < total && skip < total,
    loadMore: () => void loadMore(),
    loadingMore,
    moreError: moreError?.key === path ? moreError.message : null,
  };
}

function MatchingLogs({ incidentId, record }: { incidentId: string; record: DetectionRecord }) {
  const logs = useMatchingLogs(incidentId, record.id);
  const header = (
    <TableHeader>
      <TableRow>
        <TableHead>Time</TableHead>
        <TableHead>Level</TableHead>
        <TableHead className="hidden sm:table-cell">Service</TableHead>
        <TableHead className="w-full">Message</TableHead>
        <TableHead className="hidden md:table-cell">Record id</TableHead>
      </TableRow>
    </TableHeader>
  );

  if (logs.error) return <ErrorBlock message={logs.error} onRetry={logs.reload} />;
  if (!logs.data) {
    return logs.loading ? (
      <div data-slot="table-panel" className={panel}>
        <Table aria-label="Matching log records">{header}</Table>
        <div className="border-t px-3 py-2">
          <LoadingBlock rows={3} rowClassName="h-9 rounded-sm" />
        </div>
      </div>
    ) : null;
  }
  if (logs.data.total === 0) {
    return (
      <p className="text-muted-foreground">
        No matching log records are stored for this burst. They may have been removed after the burst was recorded.
      </p>
    );
  }

  const { items, total } = logs.data;
  return (
    <div className="space-y-2">
      <div data-slot="table-panel" className={panel}>
        <Table aria-label="Matching log records">
          {header}
          <TableBody>
            {items.map((l) => (
              <TableRow key={l.id} className="align-top">
                <TableCell className="py-2 align-top text-muted-foreground tabular-nums">
                  <time dateTime={l.loggedAt}>{formatTime(l.loggedAt)}</time>
                </TableCell>
                <TableCell className="py-2 align-top">{l.level}</TableCell>
                <TableCell className="hidden max-w-48 truncate py-2 align-top sm:table-cell" title={l.service}>{l.service}</TableCell>
                {/* Log text is untrusted: rendered as a plain text child, never as HTML. The API redacts it on read. */}
                <TableCell className="min-w-64 py-2 align-top font-mono text-xs leading-5 whitespace-pre-wrap wrap-anywhere">
                  {l.message}
                  <OriginBadge origin={l.origin} className="ml-2 align-middle font-sans" />
                </TableCell>
                <TableCell className="hidden py-2 align-top font-mono text-xs text-muted-foreground md:table-cell">{l.id}</TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
        <LoadMoreFooter
          countText={`${items.length.toLocaleString()} of ${total.toLocaleString()} matching ${total === 1 ? "record" : "records"}`}
          hasMore={logs.hasMore}
          onLoadMore={logs.loadMore}
          loading={logs.loadingMore}
        />
      </div>
      {logs.moreError && <ErrorBlock message={logs.moreError} onRetry={logs.loadMore} />}
    </div>
  );
}

function Burst({ incidentId, record, open, onToggle }: {
  incidentId: string; record: DetectionRecord; open: boolean; onToggle: () => void;
}) {
  const logsId = `detection-logs-${record.id}`;
  return (
    <li className="space-y-4 rounded-lg border p-4">
      <div className="flex flex-wrap items-center gap-2">
        <OutcomeBadge outcome={record.outcome} />
        <OriginBadge origin={record.origin} />
        <span className="text-muted-foreground tabular-nums">
          {record.recordCount.toLocaleString()} {record.recordCount === 1 ? "record" : "records"} in {record.windowMinutes} min
        </span>
      </div>
      {OUTCOMES[record.outcome] && <p className="text-muted-foreground">{OUTCOMES[record.outcome].description}</p>}
      {record.fromLookBack && (
        <p role="note" className="flex items-start gap-2 rounded-md border bg-muted/40 px-3 py-2">
          <History aria-hidden className="mt-0.5 size-4 shrink-0 text-muted-foreground" strokeWidth={1.75} />
          <span>
            <span className="font-medium">Found in historical logs.</span>{" "}
            This burst was found in logs stored before detection was enabled.
          </span>
        </p>
      )}
      <Facts
        items={[
          { label: "Service", value: record.service },
          // Already redacted and normalised by the detector; still untrusted text, so a plain child.
          { label: "Message pattern", value: <span className="font-mono text-xs leading-5 whitespace-pre-wrap wrap-anywhere">{record.messagePattern}</span> },
          {
            label: "Window",
            value: (
              <span className="tabular-nums">
                <time dateTime={record.windowStart}>{formatTime(record.windowStart)}</time> to{" "}
                <time dateTime={record.windowEnd}>{formatTime(record.windowEnd)}</time> ({record.windowMinutes} min)
              </span>
            ),
          },
          {
            label: "Matching records",
            value: <span className="tabular-nums">{record.recordCount.toLocaleString()} (threshold {record.threshold.toLocaleString()})</span>,
          },
          { label: "Highest level", value: record.highestLevel },
          { label: "First seen", value: <time dateTime={record.firstLoggedAt} className="tabular-nums">{formatTime(record.firstLoggedAt)}</time> },
          { label: "Last seen", value: <time dateTime={record.lastLoggedAt} className="tabular-nums">{formatTime(record.lastLoggedAt)}</time> },
        ]}
      />
      <div className="space-y-3">
        <Button variant="outline" size="sm" aria-expanded={open} aria-controls={logsId} onClick={onToggle}>
          <ChevronRight
            aria-hidden
            data-icon="inline-start"
            strokeWidth={1.75}
            className={cn("transition-transform motion-reduce:transition-none", open && "rotate-90")}
          />
          {open ? "Hide matching log records" : "Show matching log records"}
        </Button>
        <div id={logsId}>{open && <MatchingLogs incidentId={incidentId} record={record} />}</div>
      </div>
    </li>
  );
}

/**
 * What the log detector found for an `auto:logs` incident: each burst (detection record) with its outcome, window and
 * counts, and the stored log records that formed it. Every value comes from the API; nothing is simulated.
 */
export function DetectionEvidence({ incidentId }: { incidentId: string }) {
  const records = useApi<{ total: number; items: DetectionRecord[] }>(`/incidents/${incidentId}/detections`, "", {
    fetcher: (p) => apiPage<DetectionRecord>(p),
  });
  // Bursts the user opened or closed; the newest burst starts open so its records show without a click.
  const [toggled, setToggled] = useState<Record<string, boolean>>({});

  return (
    <Card>
      <CardHeader>
        <CardTitle>Detection evidence</CardTitle>
        <CardDescription>
          Bursts of matching log records the detector found for this incident. Created automatically from stored log
          records; no model was used and no investigation was started.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-3 text-sm">
        {records.loading && !records.data && <LoadingBlock rows={2} rowClassName="h-24 w-full rounded-lg" />}
        {records.error && <ErrorBlock message={records.error} onRetry={records.reload} />}
        {records.data && records.data.items.length === 0 && (
          <EmptyBlock
            title="No detection records"
            description="The detector has stored no burst for this incident, so there are no matching log records to show."
          />
        )}
        {records.data && records.data.items.length > 0 && (
          <>
            <CappedNote shown={records.data.items.length} total={records.data.total} noun="bursts" />
            <ul aria-label="Detection records" className="space-y-3">
              {records.data.items.map((r, i) => {
                const open = toggled[r.id] ?? i === 0;
                return (
                  <Burst key={r.id} incidentId={incidentId} record={r} open={open}
                         onToggle={() => setToggled((t) => ({ ...t, [r.id]: !open }))} />
                );
              })}
            </ul>
          </>
        )}
      </CardContent>
    </Card>
  );
}
