"use client";

import { Hint } from "@/components/ui/tooltip";
import Link from "next/link";
import { Suspense, useState } from "react";
import { RotateCcw } from "lucide-react";
import { EmptyPage, ListPagination, SortableHeader } from "@/components/list-controls";
import { Page } from "@/components/page";
import { EmptyBlock, ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { api } from "@/lib/api";
import type { InvestigationStatus, JobStatus, User } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { useListParams, type ListParams, type ListParamsConfig } from "@/lib/use-list-params";
import { cn } from "@/lib/utils";

interface AdminJob {
  jobId: string;
  investigationId: string;
  incidentId: string;
  incidentTitle: string;
  projectId: string;
  projectName: string;
  status: JobStatus;
  investigationStatus: InvestigationStatus;
  attempts: number;
  maxAttempts: number;
  lastError: string | null;
  createdAt: string;
  updatedAt: string;
}

interface AdminJobs {
  counts: Record<JobStatus, number>;
  /** Jobs in the chosen state (every job for "All"). */
  total: number;
  items: AdminJob[];
}

const statuses: JobStatus[] = ["DeadLettered", "Failed", "Running", "Queued", "Succeeded"];
/** The `status` value that lists every state; the API accepts it as a name, like the job states. */
const ALL = "All";
const DEFAULT_STATUS: JobStatus = "DeadLettered";

type SortKey = "updatedAt" | "createdAt" | "status" | "attempts";

/** Matches the API's allow-list, fallback (`updatedAt` descending) and default page size (100). */
const listConfig: ListParamsConfig<SortKey> = {
  sortKeys: ["updatedAt", "createdAt", "status", "attempts"],
  defaultSort: "updatedAt",
  defaultDir: { updatedAt: "desc", createdAt: "desc", status: "asc", attempts: "desc" },
  pageSizes: [25, 50, 100],
  defaultPageSize: 100,
};

const date = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric", hour: "2-digit", minute: "2-digit" });

/** The chosen state from the URL; an unknown value falls back to the default, as an absent one does. */
function statusOf(params: ListParams<SortKey>): string {
  const raw = params.get("status");
  return raw === ALL || (statuses as string[]).includes(raw) ? raw : DEFAULT_STATUS;
}

/**
 * Built from the URL only. `status` is always sent, as before; `sort`/`dir`, `skip` and `take` only when they differ
 * from the API defaults, so the default request stays `?status=DeadLettered`.
 */
function jobsPath(params: ListParams<SortKey>): string {
  const qs = new URLSearchParams({ status: statusOf(params) });
  if (params.sorted) {
    qs.set("sort", params.sort);
    qs.set("dir", params.dir);
  }
  if (params.skip > 0) qs.set("skip", String(params.skip));
  if (params.pageSize !== listConfig.defaultPageSize) qs.set("take", String(params.pageSize));
  return `/admin/jobs?${qs.toString()}`;
}

function DateCell({ value }: { value: string }) {
  return (
    <TableCell className="hidden text-right text-muted-foreground tabular-nums sm:table-cell">
      <time dateTime={value}>{date.format(new Date(value))}</time>
    </TableCell>
  );
}

const crumbs = [{ label: "Settings", href: "/settings" }, { label: "Operations" }];

function OperationsView() {
  const me = useApi<User>("/auth/me");
  const params = useListParams(listConfig);
  const status = statusOf(params);
  const jobs = useApi<AdminJobs>(me.data?.isAdmin ? jobsPath(params) : null, "", { keepPrevious: true });
  const [message, setMessage] = useState<{ kind: "ok" | "error"; text: string } | null>(null);
  const [busy, setBusy] = useState<string | null>(null);

  async function retry(job: AdminJob) {
    setBusy(job.jobId);
    setMessage(null);
    try {
      await api(`/admin/jobs/${job.jobId}/retry`, { method: "POST" });
      setMessage({ kind: "ok", text: `Retry queued for "${job.incidentTitle}".` });
      jobs.reload();
    } catch (e) {
      setMessage({ kind: "error", text: e instanceof Error ? e.message : "Retry failed." });
    } finally {
      setBusy(null);
    }
  }

  // Same text as the option and the trigger, including the count, for example "DeadLettered (3)".
  // "All states" is a normal item, so the default stays DeadLettered.
  const statusItems = [
    ...statuses.map((s) => ({ value: s as string, label: `${s}${jobs.data ? ` (${jobs.data.counts[s] ?? 0})` : ""}` })),
    { value: ALL, label: "All states" },
  ];

  if (me.loading) return <Page crumbs={crumbs}><LoadingBlock /></Page>;
  if (me.data && !me.data.isAdmin) {
    return <Page crumbs={crumbs}><EmptyBlock title="Administrators only" description="The operations view is available to administrators." /></Page>;
  }

  const header = (
    <TableHeader>
      <TableRow>
        <TableHead className="w-full">Incident</TableHead>
        <TableHead className="hidden sm:table-cell">Project</TableHead>
        <SortableHeader label="State" sortKey="status" params={params} />
        <SortableHeader label="Attempts" sortKey="attempts" params={params} align="right" className="hidden sm:table-cell" />
        <SortableHeader label="Created" sortKey="createdAt" params={params} align="right" className="hidden sm:table-cell" />
        <SortableHeader label="Updated" sortKey="updatedAt" params={params} align="right" className="hidden sm:table-cell" />
        <TableHead className="text-right"><span className="sr-only">Actions</span></TableHead>
      </TableRow>
    </TableHeader>
  );
  const panel = "overflow-x-auto";
  const data = jobs.data;

  return (
    <Page
      crumbs={crumbs}
      description={<>
        Investigation jobs across all projects. A dead-lettered job used all its attempts. Retrying requeues the same job:
        stages that already finished are reused, and the retry is recorded on the incident timeline.
      </>}
    >
      <div className="space-y-4">

        <div className="flex flex-wrap items-center gap-2">
          <Select items={statusItems} value={status} onValueChange={(v) => { if (v) params.update({ status: v === DEFAULT_STATUS ? null : v }); }}>
            <SelectTrigger aria-label="Job status" className="w-48">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {statusItems.map((i) => <SelectItem key={i.value} value={i.value}>{i.label}</SelectItem>)}
            </SelectContent>
          </Select>
        </div>

        {message && (
          <Alert variant={message.kind === "error" ? "destructive" : "default"} role={message.kind === "error" ? "alert" : "status"}>
            <AlertDescription>{message.text}</AlertDescription>
          </Alert>
        )}

        {jobs.error && <ErrorBlock message={jobs.error} onRetry={jobs.reload} />}
        {!jobs.error && !data && jobs.loading && (
          <div data-slot="table-panel" className={panel}>
            <Table aria-label="Jobs">{header}</Table>
            <div className="border-t px-3 py-2">
              <LoadingBlock rows={4} rowClassName="h-10 rounded-sm" />
            </div>
          </div>
        )}
        {!jobs.error && data && data.total === 0 && (
          <EmptyBlock
            title={status === ALL ? "No jobs" : `No ${status} jobs`}
            description={status === ALL ? "No investigation has been queued yet." : "Nothing needs attention in this state."}
          />
        )}
        {!jobs.error && data && data.total > 0 && data.items.length === 0 && <EmptyPage firstPageHref={params.hrefFor({ page: null })} />}
        {!jobs.error && data && data.items.length > 0 && (
          <div data-slot="table-panel" className={panel}>
            <Table aria-label="Jobs">
              {header}
              <TableBody aria-busy={jobs.loading || undefined} className={cn("transition-opacity motion-reduce:transition-none", jobs.loading && "opacity-60")}>
                {data.items.map((j) => (
                  <TableRow key={j.jobId} className="h-10">
                    <TableCell className="max-w-0">
                      <Link
                        href={`/incidents/${j.incidentId}`}
                        className="block truncate rounded-sm font-medium outline-none hover:underline focus-visible:ring-3 focus-visible:ring-ring/50"
                      >
                        {j.incidentTitle}
                      </Link>
                      {j.lastError && (
                        <Hint label={j.lastError} className="font-mono break-all"><p tabIndex={0} className="truncate rounded-sm outline-none focus-visible:ring-2 focus-visible:ring-ring/50 font-mono text-xs text-muted-foreground">{j.lastError}</p></Hint>
                      )}
                    </TableCell>
                    <TableCell className="hidden max-w-48 truncate sm:table-cell">{j.projectName}</TableCell>
                    <TableCell><Badge variant="outline">{j.status}</Badge></TableCell>
                    <TableCell className="hidden text-right text-muted-foreground tabular-nums sm:table-cell">
                      {j.attempts} of {j.maxAttempts}
                    </TableCell>
                    <DateCell value={j.createdAt} />
                    <DateCell value={j.updatedAt} />
                    <TableCell className="text-right">
                      {(j.status === "DeadLettered" || j.status === "Failed") && (
                        <Button variant="ghost" size="sm" disabled={busy === j.jobId} onClick={() => void retry(j)}>
                          <RotateCcw aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                          {busy === j.jobId ? "Retrying…" : "Retry"}
                        </Button>
                      )}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
            <ListPagination total={data.total} params={params} itemCount={data.items.length} />
          </div>
        )}
      </div>
    </Page>
  );
}

export default function OperationsPage() {
  return (
    <Suspense fallback={<Page crumbs={crumbs}><LoadingBlock /></Page>}>
      <OperationsView />
    </Suspense>
  );
}
