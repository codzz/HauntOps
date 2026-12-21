"use client";

import Link from "next/link";
import { Suspense, useEffect, useRef, useState } from "react";
import { FunnelX, Plus, Search } from "lucide-react";
import { OriginBadge, SeverityBadge, SeverityLabel, SourceLabel, StatusBadge, StatusLabel } from "@/components/badges";
import { ExportLinks } from "@/components/export-links";
import { EmptyPage, ListPagination, SortableHeader } from "@/components/list-controls";
import { CountPill, Page } from "@/components/page";
import { SegmentedControl } from "@/components/segmented";
import { EmptyBlock, ErrorBlock, LoadingBlock } from "@/components/states";
import { Button, buttonVariants } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Table, TableBody, TableCell, TableHeader, TableRow } from "@/components/ui/table";
import type { IncidentList, IncidentStatus, Project, Service, Severity } from "@/lib/types";
import { isDetectedFromLogs } from "@/lib/event-labels";
import { useApi } from "@/lib/use-api";
import { useDebouncedValue } from "@/lib/use-debounced-value";
import { useListParams, type ListParams, type ListParamsConfig } from "@/lib/use-list-params";
import { cn } from "@/lib/utils";

const statusItems: { value: IncidentStatus | null; label: string }[] = [
  { value: null, label: "Any status" },
  ...(["Open", "Investigating", "Resolved"] as const).map((s) => ({ value: s, label: s })),
];
const severityItems: { value: Severity | null; label: string }[] = [
  { value: null, label: "Any severity" },
  ...(["Critical", "High", "Medium", "Low"] as const).map((s) => ({ value: s, label: s })),
];

type SortKey = "title" | "project" | "severity" | "status" | "createdAt";

/** Matches the API's allow-list and fallback (`createdAt` descending). Severity starts with Critical first. */
const listConfig: ListParamsConfig<SortKey> = {
  sortKeys: ["title", "project", "severity", "status", "createdAt"],
  defaultSort: "createdAt",
  defaultDir: { title: "asc", project: "asc", severity: "desc", status: "asc", createdAt: "desc" },
  pageSizes: [25, 50, 100],
  defaultPageSize: 50,
};
const API_DEFAULT_TAKE = 50;

const STATUSES: readonly string[] = ["Open", "Investigating", "Resolved"];
const SEVERITIES: readonly string[] = ["Critical", "High", "Medium", "Low"];
/** A status or severity from the URL is used only when it is one the app knows; anything else counts as unset. */
function known(name: string, value: string): string {
  if (name === "status") return STATUSES.includes(value) ? value : "";
  if (name === "severity") return SEVERITIES.includes(value) ? value : "";
  return value;
}
const FILTERS = ["status", "severity", "projectId", "serviceId", "source", "assignee"] as const;

/** Quick views above the filters: the status filter as one click. */
const views = [
  { value: "", label: "All" },
  { value: "Open", label: "Open" },
  { value: "Investigating", label: "Investigating" },
  { value: "Resolved", label: "Resolved" },
] as const;

const sourceItems: { value: string | null; label: string }[] = [
  { value: null, label: "Any source" },
  { value: "manual", label: "Reported by a person" },
  { value: "alerts", label: "Alerts and webhooks" },
  { value: "detected", label: "Detected from logs" },
  { value: "demo", label: "Demo data" },
];
const assigneeItems: { value: string | null; label: string }[] = [
  { value: null, label: "Anyone" },
  { value: "me", label: "Assigned to me" },
  { value: "none", label: "Unassigned" },
];
const CREATED_HOURS: Record<string, number> = { "24h": 24, "7d": 24 * 7, "30d": 24 * 30 };
const createdItems: { value: string | null; label: string }[] = [
  { value: null, label: "Any time" },
  { value: "24h", label: "Last 24 hours" },
  { value: "7d", label: "Last 7 days" },
  { value: "30d", label: "Last 30 days" },
];

/** The start of a "last N" range, rounded down to the hour so the request stays the same while the page is open. */
function createdFrom(range: string): string | null {
  const hours = CREATED_HOURS[range];
  if (!hours) return null;
  const start = new Date(Date.now() - hours * 3_600_000);
  start.setMinutes(0, 0, 0);
  return start.toISOString();
}

const date = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric", hour: "2-digit", minute: "2-digit" });

/** The API path is built from the URL only, so one request goes out per settled state. */
function apiPath(params: ListParams<SortKey>): string {
  const qs = new URLSearchParams();
  const q = params.get("q").trim();
  if (q) qs.set("q", q);
  for (const name of FILTERS) {
    if (name === "serviceId" && !params.get("projectId")) continue;
    const value = known(name, params.get(name));
    if (value) qs.set(name, value);
  }
  const from = createdFrom(params.get("created"));
  if (from) qs.set("createdFrom", from);
  if (params.sorted) {
    qs.set("sort", params.sort);
    qs.set("dir", params.dir);
  }
  if (params.skip > 0) qs.set("skip", String(params.skip));
  if (params.pageSize !== API_DEFAULT_TAKE) qs.set("take", String(params.pageSize));
  const s = qs.toString();
  return `/incidents${s ? `?${s}` : ""}`;
}

/** The export download for the current filters (not the sort or page: an export is every matching incident, newest first). */
function exportPath(params: ListParams<SortKey>, format: "csv" | "json"): string {
  const qs = new URLSearchParams({ format });
  const q = params.get("q").trim();
  if (q) qs.set("q", q);
  for (const name of FILTERS) {
    if (name === "serviceId" && !params.get("projectId")) continue;
    const value = known(name, params.get(name));
    if (value) qs.set(name, value);
  }
  const from = createdFrom(params.get("created"));
  if (from) qs.set("createdFrom", from);
  return `/api/v1/incidents/export?${qs.toString()}`;
}

function CreateIncidentLink() {
  return (
    <Link href="/incidents/new" data-slot="button" className={buttonVariants({ className: "px-3" })}>
      <Plus aria-hidden data-icon="inline-start" strokeWidth={1.75} />
      Create incident
    </Link>
  );
}

const crumbs = [{ label: "Incidents" }];

function IncidentsView() {
  const params = useListParams(listConfig);
  const { update } = params;
  const q = params.get("q");
  const projectId = params.get("projectId");
  const serviceId = params.get("serviceId");
  const rawStatus = params.get("status");
  const rawSeverity = params.get("severity");
  const status = known("status", rawStatus);
  const severity = known("severity", rawSeverity);
  // A hand-edited or stale link with an unknown value is cleaned from the URL instead of breaking the filters.
  useEffect(() => {
    if (rawStatus !== status || rawSeverity !== severity) update({ status, severity });
  }, [rawStatus, rawSeverity, status, severity, update]);
  const source = params.get("source");
  const assignee = params.get("assignee");
  const created = params.get("created");

  // The search box keeps its own text and writes `q` to the URL once typing pauses for 300 ms.
  const [text, setText] = useState(q);
  const debounced = useDebouncedValue(text, 300);
  // When the URL changes from outside the box (Back, a shared link, Clear filters), show its value. A `q` equal to
  // the debounced text is the box's own write, so text typed since then is kept.
  const [seenQ, setSeenQ] = useState(q);
  if (q !== seenQ) {
    setSeenQ(q);
    if (q !== debounced.trim() && q !== text.trim()) setText(q);
  }
  const lastDebounced = useRef(debounced);
  useEffect(() => {
    if (debounced === lastDebounced.current) return;
    lastDebounced.current = debounced;
    const next = debounced.trim();
    if (next !== q) update({ q: next });
  }, [debounced, q, update]);

  const projects = useApi<Project[]>("/projects");
  const services = useApi<Service[]>(projectId ? `/projects/${projectId}/services` : null);
  const { data, error, loading, reload } = useApi<IncidentList>(apiPath(params), "", { keepPrevious: true });

  const filtered = Boolean(text.trim() || q || status || severity || projectId || serviceId || source || assignee || created);
  const projectItems = [{ value: null as string | null, label: "All projects" }, ...(projects.data ?? []).map((p) => ({ value: p.id as string | null, label: p.name }))];
  const serviceItems = [{ value: null as string | null, label: "All services" }, ...(services.data ?? []).map((s) => ({ value: s.id as string | null, label: s.name }))];

  function clear() {
    // Sort and page size stay; filters, search text and page go.
    setText("");
    update({ q: "", status: "", severity: "", projectId: "", serviceId: "", source: "", assignee: "", created: "" });
  }

  const header = (
    <TableHeader>
      <TableRow>
        <SortableHeader label="Title" sortKey="title" params={params} className="w-full" />
        <SortableHeader label="Project" sortKey="project" params={params} className="hidden w-48 @xl:table-cell @5xl:w-60" />
        <SortableHeader label="Severity" sortKey="severity" params={params} />
        <SortableHeader label="Status" sortKey="status" params={params} />
        <SortableHeader label="Created" sortKey="createdAt" params={params} align="right" className="hidden @3xl:table-cell" />
      </TableRow>
    </TableHeader>
  );
  // Columns follow the panel's own width, so the title keeps its room beside a wide sidebar too.
  const panel = "@container overflow-x-auto";
  // In a narrow table severity and status show as icons, so the title keeps its room; the words stay for screen readers.
  const narrowLabel = "sr-only @md:not-sr-only";

  return (
    <Page
      crumbs={crumbs}
      extra={data && <CountPill>{data.total}</CountPill>}
      actions={<span className="flex items-center gap-2"><ExportLinks what="incidents" href={(f) => exportPath(params, f)} /><CreateIncidentLink /></span>}
    >
      <div className="space-y-4">
        <SegmentedControl
          label="View"
          variant="pills"
          options={views}
          value={(status || "") as (typeof views)[number]["value"]}
          onChange={(v) => update({ status: v })}
          className="-ml-1"
        />
        {/* Filter toolbar: every control is 32px high so the row reads as one line. */}
        {/* On a phone the filters line up two to a row at equal widths instead of wrapping ragged. */}
        <div
          role="search"
          aria-label="Filter incidents"
          className="grid grid-cols-2 items-center gap-2 max-sm:*:data-[slot=select-trigger]:w-full max-sm:*:data-[slot=select-trigger]:max-w-none sm:flex sm:flex-wrap"
        >
          <label className="relative col-span-2 w-full sm:w-auto sm:min-w-56 sm:flex-1">
            <span className="sr-only">Search incidents</span>
            <Search aria-hidden className="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-muted-foreground" />
            <Input aria-label="Search incidents" placeholder="Search title or description" value={text} onChange={(e) => setText(e.target.value)} className="pl-8" />
          </label>
          <Select items={projectItems} value={projectId || null} onValueChange={(v) => update({ projectId: v ?? "", serviceId: "" })}>
            <SelectTrigger aria-label="Filter by project" className="w-auto max-w-56">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {projectItems.map((i) => <SelectItem key={i.value ?? "all"} value={i.value}>{i.label}</SelectItem>)}
            </SelectContent>
          </Select>
          {projectId && services.data && services.data.length > 0 && (
            <Select items={serviceItems} value={serviceId || null} onValueChange={(v) => update({ serviceId: v ?? "" })}>
              <SelectTrigger aria-label="Filter by service" className="w-auto">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {serviceItems.map((i) => <SelectItem key={i.value ?? "all"} value={i.value}>{i.label}</SelectItem>)}
              </SelectContent>
            </Select>
          )}
          <Select items={statusItems} value={status || null} onValueChange={(v) => update({ status: v ?? "" })}>
            <SelectTrigger aria-label="Filter by status" className="w-auto min-w-32">
              <SelectValue>{(v: IncidentStatus | null) => (v ? <StatusLabel status={v} /> : "Any status")}</SelectValue>
            </SelectTrigger>
            <SelectContent>
              {statusItems.map((i) => (
                <SelectItem key={i.value ?? "any"} value={i.value}>
                  {i.value ? <StatusLabel status={i.value} /> : i.label}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
          <Select items={severityItems} value={severity || null} onValueChange={(v) => update({ severity: v ?? "" })}>
            <SelectTrigger aria-label="Filter by severity" className="w-auto min-w-32">
              <SelectValue>{(v: Severity | null) => (v ? <SeverityLabel severity={v} /> : "Any severity")}</SelectValue>
            </SelectTrigger>
            <SelectContent>
              {severityItems.map((i) => (
                <SelectItem key={i.value ?? "any"} value={i.value}>
                  {i.value ? <SeverityLabel severity={i.value} /> : i.label}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
          {([["source", "Filter by source", sourceItems, source], ["assignee", "Filter by assignee", assigneeItems, assignee],
             ["created", "Filter by creation date", createdItems, created]] as const).map(([name, label, items, value]) => (
            <Select key={name} items={[...items]} value={value || null} onValueChange={(v) => update({ [name]: v ?? "" })}>
              <SelectTrigger aria-label={label} className="w-auto min-w-32">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {items.map((i) => <SelectItem key={i.value ?? "any"} value={i.value}>{i.label}</SelectItem>)}
              </SelectContent>
            </Select>
          ))}
          {filtered && (
            <Button variant="ghost" onClick={clear} className="text-muted-foreground">
              <FunnelX aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              Clear filters
            </Button>
          )}
        </div>

        {error ? (
          <ErrorBlock message={error} onRetry={reload} />
        ) : !data ? (
          loading && (
            <div data-slot="table-panel" className={panel}>
              <Table aria-label="Incidents">{header}</Table>
              <div className="px-5 py-3">
                <LoadingBlock rows={6} rowClassName="h-10 rounded-sm" />
              </div>
            </div>
          )
        ) : data.total === 0 ? (
          filtered ? (
            <EmptyBlock title="No incidents match these filters" description="Clear a filter or change the search text." />
          ) : (
            <EmptyBlock title="No incidents yet" description="Submit an incident manually to start an investigation." actionHref="/incidents/new" actionLabel="Create incident" actionIcon={Plus} />
          )
        ) : data.items.length === 0 ? (
          <EmptyPage firstPageHref={params.hrefFor({ page: null })} />
        ) : (
          <div data-slot="table-panel" className={panel}>
            <Table aria-label="Incidents">
              {header}
              <TableBody aria-busy={loading || undefined} className={cn("transition-opacity motion-reduce:transition-none", loading && "opacity-60")}>
                {data.items.map((i) => (
                  <TableRow key={i.id} className="h-10 hover:bg-muted/50">
                    <TableCell className="max-w-0">
                      <div className="flex min-w-0 items-center gap-2">
                        <Link
                          href={`/incidents/${i.id}`}
                          className="min-w-0 truncate rounded-sm font-medium outline-none hover:underline focus-visible:ring-3 focus-visible:ring-ring/50"
                        >
                          {i.title}
                        </Link>
                        <OriginBadge origin={i.origin} className="shrink-0" />
                      </div>
                      {isDetectedFromLogs(i.source) && <SourceLabel source={i.source} className="flex text-xs text-muted-foreground" />}
                    </TableCell>
                    <TableCell className="hidden w-48 max-w-48 @xl:table-cell @5xl:w-60 @5xl:max-w-60">
                      <p className="truncate">{i.projectName}</p>
                      {i.serviceName && <p className="truncate text-xs text-muted-foreground">{i.serviceName}</p>}
                    </TableCell>
                    <TableCell><SeverityBadge severity={i.severity} labelClassName={narrowLabel} /></TableCell>
                    <TableCell><StatusBadge status={i.status} labelClassName={narrowLabel} /></TableCell>
                    <TableCell className="hidden text-right text-muted-foreground tabular-nums @3xl:table-cell">
                      <time dateTime={i.createdAt}>{date.format(new Date(i.createdAt))}</time>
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

export default function IncidentsPage() {
  return (
    <Suspense
      fallback={
        <Page crumbs={crumbs} actions={<CreateIncidentLink />}>
          <LoadingBlock rows={6} rowClassName="h-10 rounded-sm" />
        </Page>
      }
    >
      <IncidentsView />
    </Suspense>
  );
}
