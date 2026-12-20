"use client";

import Link from "next/link";
import { Suspense, useState } from "react";

import { ApprovalItem, actionLabel, statusText, useApprovalPages } from "@/components/approvals";
import { OriginBadge } from "@/components/badges";
import { EmptyPage, ListPagination, LoadMoreFooter, SortableHeader } from "@/components/list-controls";
import { Page, Section } from "@/components/page";
import { EmptyBlock, ErrorBlock, LoadingBlock } from "@/components/states";
import { Badge } from "@/components/ui/badge";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { apiPage } from "@/lib/api";
import type { Approval, Project } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { useListParams, type ListParams, type ListParamsConfig } from "@/lib/use-list-params";
import { cn } from "@/lib/utils";

/** Waiting approvals load 25 at a time. */
const WAITING_PAGE_SIZE = 25;

type SortKey = "requestedAt" | "decidedAt" | "status";

/** Matches the API's allow-list and fallback (`requestedAt` descending). */
const listConfig: ListParamsConfig<SortKey> = {
  sortKeys: ["requestedAt", "decidedAt", "status"],
  defaultSort: "requestedAt",
  defaultDir: { requestedAt: "desc", decidedAt: "desc", status: "asc" },
  pageSizes: [25, 50, 100],
  defaultPageSize: 25,
};

const date = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric", hour: "2-digit", minute: "2-digit" });

/** Built from the URL only. `take` is always sent because the API default (100) is not the page size. */
function decidedPath(params: ListParams<SortKey>): string {
  const qs = new URLSearchParams({ decided: "true" });
  if (params.sorted) {
    qs.set("sort", params.sort);
    qs.set("dir", params.dir);
  }
  if (params.skip > 0) qs.set("skip", String(params.skip));
  qs.set("take", String(params.pageSize));
  return `/approvals?${qs.toString()}`;
}

function DateCell({ value }: { value: string | null }) {
  return (
    <TableCell className="hidden text-right text-muted-foreground tabular-nums sm:table-cell">
      {value ? <time dateTime={value}>{date.format(new Date(value))}</time> : <span aria-label="Not decided">-</span>}
    </TableCell>
  );
}

function DecidedTable({ version }: { version: number }) {
  const params = useListParams(listConfig);
  const { data, error, loading, reload } = useApi<{ total: number; items: Approval[] }>(decidedPath(params), version, {
    fetcher: (p) => apiPage<Approval>(p),
    keepPrevious: true,
  });

  const header = (
    <TableHeader>
      <TableRow>
        <TableHead className="w-full sm:w-auto">Action</TableHead>
        <TableHead className="hidden sm:table-cell">Incident</TableHead>
        <SortableHeader label="Status" sortKey="status" params={params} />
        <TableHead>Origin</TableHead>
        <SortableHeader label="Requested" sortKey="requestedAt" params={params} align="right" className="hidden sm:table-cell" />
        <SortableHeader label="Decided" sortKey="decidedAt" params={params} align="right" className="hidden sm:table-cell" />
        <TableHead className="hidden sm:table-cell">Result</TableHead>
      </TableRow>
    </TableHeader>
  );
  const panel = "overflow-x-auto";

  if (error) return <ErrorBlock message={error} onRetry={reload} />;
  if (!data) {
    return loading ? (
      <div data-slot="table-panel" className={panel}>
        <Table aria-label="Decided actions">{header}</Table>
        <div className="border-t px-5 py-3">
          <LoadingBlock rows={4} rowClassName="h-9 rounded-sm" />
        </div>
      </div>
    ) : null;
  }
  if (data.total === 0) return <p className="text-muted-foreground">No decisions yet.</p>;
  if (data.items.length === 0) return <EmptyPage firstPageHref={params.hrefFor({ page: null })} />;

  return (
    <div data-slot="table-panel" className={panel}>
      <Table aria-label="Decided actions">
        {header}
        <TableBody aria-busy={loading || undefined} className={cn("transition-opacity motion-reduce:transition-none", loading && "opacity-60")}>
          {data.items.map((a) => {
            const status = statusText[a.status];
            return (
              <TableRow key={a.id} className="hover:bg-muted/50">
                <TableCell className="max-w-0 sm:max-w-none">
                  {/* Below sm the Incident column hides, so the action text links to the incident instead. */}
                  <Link
                    href={`/incidents/${a.incidentId}`}
                    className="block truncate rounded-sm font-medium outline-none hover:underline focus-visible:ring-3 focus-visible:ring-ring/50 sm:hidden"
                  >
                    {actionLabel(a.actionType)}
                  </Link>
                  <span className="hidden whitespace-nowrap font-medium sm:inline">{actionLabel(a.actionType)}</span>
                </TableCell>
                <TableCell className="hidden max-w-64 sm:table-cell">
                  <Link
                    href={`/incidents/${a.incidentId}`}
                    className="block truncate rounded-sm outline-none hover:underline focus-visible:ring-3 focus-visible:ring-ring/50"
                  >
                    {a.incidentTitle}
                  </Link>
                </TableCell>
                <TableCell>
                  <Badge variant="outline" className={`h-6 rounded-md ${status.style}`}>{status.label}</Badge>
                </TableCell>
                <TableCell><OriginBadge origin={a.origin} /></TableCell>
                <DateCell value={a.requestedAt} />
                <DateCell value={a.decidedAt} />
                <TableCell className="hidden max-w-56 sm:table-cell">
                  <div className="flex min-w-0 items-center gap-1.5">
                    <span className={cn("truncate", a.status !== "Executed" && a.executionResult && "text-destructive")}>
                      {a.executionResult ?? ""}
                    </span>
                    {a.externalUrl && (
                      <a href={a.externalUrl} target="_blank" rel="noreferrer noopener" className="shrink-0 font-medium underline">Open</a>
                    )}
                  </div>
                </TableCell>
              </TableRow>
            );
          })}
        </TableBody>
      </Table>
      <ListPagination total={data.total} params={params} itemCount={data.items.length} />
    </div>
  );
}

const crumbs = [{ label: "Approvals" }];

function ApprovalsView() {
  const [version, setVersion] = useState(0);
  const pending = useApprovalPages("/approvals?status=Pending", WAITING_PAGE_SIZE, version);
  const projects = useApi<Project[]>("/projects");
  const owned = new Set((projects.data ?? []).filter((p) => p.myRole === "Owner").map((p) => p.id));
  const changed = () => setVersion((v) => v + 1);

  return (
    <Page crumbs={crumbs} description="Actions the investigator proposed: messages, issues and pull requests. Nothing leaves HauntOps until a project owner approves the exact text.">
      <div className="space-y-10">
        <Section
          className="max-w-5xl"
          aria-label="Waiting for approval"
          title={`Waiting for approval${pending.data ? ` (${pending.data.total})` : ""}`}
          description="Check the destination and the exact text, then approve or reject with a note."
        >
          {pending.loading && !pending.data && <LoadingBlock rows={2} />}
          {pending.error && <ErrorBlock message={pending.error} onRetry={pending.reload} />}
          {pending.data && pending.data.items.length === 0 && (
            <EmptyBlock title="Nothing waiting" description="Actions proposed on incidents appear here until a project owner decides." />
          )}
          {pending.data && pending.data.items.length > 0 && (
            <>
              <ul className="space-y-4">
                {pending.data.items.map((a) => (
                  <ApprovalItem key={a.id} approval={a} canDecide={owned.has(a.projectId)} showIncident onChanged={changed} />
                ))}
              </ul>
              <LoadMoreFooter
                countText={`${pending.data.items.length} of ${pending.data.total}`}
                hasMore={pending.hasMore}
                onLoadMore={pending.loadMore}
                loading={pending.loadingMore}
              />
              {pending.moreError && <ErrorBlock message={pending.moreError} onRetry={pending.loadMore} />}
            </>
          )}
        </Section>
        <Section aria-label="Recently decided" title="Recently decided">
          <DecidedTable version={version} />
        </Section>
      </div>
    </Page>
  );
}

export default function ApprovalsPage() {
  return (
    <Suspense
      fallback={
        <Page crumbs={crumbs}>
          <LoadingBlock rows={3} />
        </Page>
      }
    >
      <ApprovalsView />
    </Suspense>
  );
}
