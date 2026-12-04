"use client";

import Link from "next/link";
import { useId, useState } from "react";
import { ArrowUpRight, FolderKanban, Plug, Search, ShieldCheck, SlidersHorizontal } from "lucide-react";
import { OriginBadge } from "@/components/badges";
import { Button } from "@/components/ui/button";
import { Checkbox } from "@/components/ui/checkbox";
import { Popover, PopoverContent, PopoverDescription, PopoverHeader, PopoverTitle, PopoverTrigger } from "@/components/ui/popover";
import { Separator } from "@/components/ui/separator";
import { Skeleton } from "@/components/ui/skeleton";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { eventLabel } from "@/lib/event-labels";
import { partOfDay, timeAgo } from "@/lib/format";
import type { Incident, IncidentStatus, RecentEvent, Severity } from "@/lib/types";
import { useMinute } from "@/lib/use-clock";
import { cn } from "@/lib/utils";

/** Every widget on the home page. Ids are stored in this browser when a person hides one. */
export const WIDGETS = [
  { id: "attention", label: "Needs attention" },
  { id: "recent", label: "Recent incidents" },
  { id: "resolved", label: "Recently resolved" },
  { id: "activity", label: "Agent activity" },
  { id: "links", label: "Quick links" },
] as const;
export type WidgetId = (typeof WIDGETS)[number]["id"];

const plural = (n: number, word: string) => `${n} ${word}${n === 1 ? "" : "s"}`;

/** Entry motion: a short rise and fade, skipped entirely when the person prefers reduced motion. */
const enter = "motion-safe:animate-in motion-safe:fade-in-0 motion-safe:slide-in-from-bottom-1 motion-safe:duration-500 motion-safe:fill-mode-both";

export function Greeting({
  name,
  summary,
  actions,
}: {
  name: string | null;
  /** Built from real counts; null while they load. */
  summary: string | null;
  actions: React.ReactNode;
}) {
  const now = useMinute();
  // Before the clock is known (server render, hydration) say nothing time-specific, so nothing mismatches.
  const date = now ? new Date(now) : null;
  const hello = date ? partOfDay(date.getHours()) : "Welcome";
  return (
    <header className={cn("flex flex-col gap-6 md:flex-row md:items-end md:justify-between", enter)}>
      <div className="min-w-0 space-y-3">
        <p className="h-4 font-mono text-xs text-muted-foreground tabular-nums">
          {date && (
            <time dateTime={date.toISOString()}>
              {date.toLocaleDateString(undefined, { weekday: "long", month: "long", day: "numeric" })},{" "}
              {date.toLocaleTimeString(undefined, { hour: "2-digit", minute: "2-digit" })}
            </time>
          )}
        </p>
        <p className="text-4xl leading-[1.1] font-semibold tracking-tight text-balance md:text-5xl">
          {hello}
          {name && <span className="text-muted-foreground">, {name}</span>}
        </p>
        <p className="h-6 max-w-[60ch] text-base text-muted-foreground">{summary}</p>
      </div>
      <div className="flex shrink-0 items-center gap-2">{actions}</div>
    </header>
  );
}

/** One plain sentence from the counts. Nothing is estimated or inferred. */
export function summarize(open: number, investigating: number, pending: number | null): string {
  const work = open + investigating === 0
    ? "Nothing is open or under investigation."
    : `${plural(open, "incident")} open, ${investigating} under investigation.`;
  return pending ? `${work} ${plural(pending, "action")} waiting for approval.` : work;
}

export function ManageWidgets({
  hidden,
  onToggle,
  onShowAll,
}: {
  hidden: ReadonlySet<string>;
  onToggle: (id: WidgetId, visible: boolean) => void;
  onShowAll: () => void;
}) {
  const baseId = useId();
  return (
    <Popover>
      <PopoverTrigger render={<Button variant="ghost" size="lg" className="px-3 text-muted-foreground" />}>
        <SlidersHorizontal aria-hidden data-icon="inline-start" />
        Manage widgets
      </PopoverTrigger>
      <PopoverContent align="end" className="w-64">
        <PopoverHeader>
          <PopoverTitle>Widgets</PopoverTitle>
          <PopoverDescription className="text-xs">Saved in this browser only.</PopoverDescription>
        </PopoverHeader>
        <ul className="-mx-1">
          {WIDGETS.map((w) => {
            const labelId = `${baseId}-${w.id}`;
            return (
              <li key={w.id}>
                <label className="flex cursor-pointer items-center gap-2.5 rounded-md px-1.5 py-1.5 transition-colors hover:bg-muted">
                  <Checkbox aria-labelledby={labelId} checked={!hidden.has(w.id)} onCheckedChange={(checked) => onToggle(w.id, checked)} />
                  <span id={labelId}>{w.label}</span>
                </label>
              </li>
            );
          })}
        </ul>
        <Separator />
        <Button variant="ghost" size="sm" className="self-start" onClick={onShowAll} disabled={hidden.size === 0}>
          Show all
        </Button>
      </PopoverContent>
    </Popover>
  );
}

/** A titled region. No card chrome: hierarchy comes from type and space. */
export function Widget({ title, action, children, className }: { title: string; action?: React.ReactNode; children: React.ReactNode; className?: string }) {
  return (
    <section aria-label={title} className={cn("space-y-4", enter, className)}>
      <div className="flex min-h-8 items-center justify-between gap-3">
        <h2 className="text-sm font-medium">{title}</h2>
        {action}
      </div>
      {children}
    </section>
  );
}

export function HomeSkeleton() {
  return (
    <div role="status" aria-label="Loading" className="space-y-12">
      <div className="grid grid-cols-2 gap-6 md:grid-cols-4">
        {Array.from({ length: 4 }).map((_, i) => <Skeleton key={i} className="h-20" />)}
      </div>
      <div className="grid gap-12 lg:grid-cols-12">
        <div className="space-y-3 lg:col-span-8">
          {Array.from({ length: 5 }).map((_, i) => <Skeleton key={i} className="h-14" />)}
        </div>
        <div className="space-y-3 lg:col-span-4">
          {Array.from({ length: 4 }).map((_, i) => <Skeleton key={i} className="h-10" />)}
        </div>
      </div>
    </div>
  );
}

function Figure({ href, label, value, alert }: { href: string; label: string; value: string; alert?: boolean }) {
  return (
    <Link
      href={href}
      className="group relative flex flex-col gap-2 rounded-md py-1 pr-4 outline-none focus-visible:ring-3 focus-visible:ring-ring/50"
    >
      <span className={cn("text-5xl leading-none font-medium tracking-tighter tabular-nums", alert && "text-destructive")}>{value}</span>
      <span className="flex items-center gap-1 text-sm text-muted-foreground transition-colors group-hover:text-foreground">
        {label}
        <ArrowUpRight
          aria-hidden
          className="size-3.5 opacity-0 transition-all duration-200 motion-safe:-translate-x-1 motion-safe:translate-y-1 group-hover:translate-0 group-hover:opacity-100 group-focus-visible:translate-0 group-focus-visible:opacity-100"
        />
      </span>
    </Link>
  );
}

export function NeedsAttention({
  open,
  investigating,
  criticalOrHigh,
  pendingApprovals,
}: {
  open: number;
  investigating: number;
  criticalOrHigh: number;
  /** null while loading or when the approvals request failed. */
  pendingApprovals: number | null;
}) {
  return (
    <section aria-label="Needs attention" className={cn("border-y py-8", enter)}>
      <h2 className="sr-only">Needs attention</h2>
      <div className="grid grid-cols-2 gap-x-6 gap-y-8 md:grid-cols-4 md:divide-x md:[&>*:not(:first-child)]:pl-6">
        <Figure href="/incidents" label="Open incidents" value={String(open)} />
        <Figure href="/incidents" label="Investigating" value={String(investigating)} />
        <Figure href="/incidents" label="High or critical, unresolved" value={String(criticalOrHigh)} alert={criticalOrHigh > 0} />
        <Figure href="/approvals" label="Actions waiting for approval" value={pendingApprovals === null ? "n/a" : String(pendingApprovals)} />
      </div>
    </section>
  );
}

const severityBar: Record<Severity, string> = {
  Critical: "bg-red-600",
  High: "bg-orange-500",
  Medium: "bg-amber-400",
  Low: "bg-slate-300 dark:bg-slate-600",
};

const statusText: Record<IncidentStatus, string> = {
  Open: "text-sky-700 dark:text-sky-300",
  Investigating: "text-violet-700 dark:text-violet-300",
  Resolved: "text-emerald-700 dark:text-emerald-300",
};

function IncidentLine({ incident, now }: { incident: Incident; now: number }) {
  const at = incident.resolvedAt ?? incident.createdAt;
  return (
    <li>
      <Link
        href={`/incidents/${incident.id}`}
        className="group grid grid-cols-[3px_1fr] gap-x-4 rounded-md py-3 pr-2 outline-none transition-colors hover:bg-muted/60 focus-visible:ring-3 focus-visible:ring-ring/50 sm:grid-cols-[3px_1fr_auto]"
      >
        <span aria-hidden className={cn("row-span-2 h-full min-h-9 rounded-full sm:row-span-1", severityBar[incident.severity])} />
        <span className="min-w-0">
          <span className="block truncate font-medium text-foreground">{incident.title}</span>
          <span className="mt-0.5 block truncate text-sm text-muted-foreground">
            {incident.projectName}
            <span aria-hidden> · </span>
            <time dateTime={at} title={new Date(at).toLocaleString()} className="font-mono text-xs tabular-nums">{timeAgo(at, now)}</time>
          </span>
        </span>
        <span className="col-start-2 mt-2 flex flex-wrap items-center gap-x-3 gap-y-1 text-xs sm:col-start-3 sm:mt-0 sm:justify-end">
          <OriginBadge origin={incident.origin} />
          <span className="text-muted-foreground">{incident.severity}</span>
          <span className={cn("font-medium", statusText[incident.status])}>{incident.status}</span>
        </span>
      </Link>
    </li>
  );
}

export function IncidentList({ incidents, empty }: { incidents: Incident[]; empty: React.ReactNode }) {
  const now = useMinute();
  if (incidents.length === 0) return <div className="border-t py-6 text-sm text-muted-foreground">{empty}</div>;
  return (
    <ul className="-mx-2 border-t pt-1 [&>li+li]:border-t [&>li+li]:border-border/60">
      {incidents.map((i) => <IncidentLine key={i.id} incident={i} now={now} />)}
    </ul>
  );
}

const FILTERS = ["All", "Open", "Investigating", "Resolved"] as const;
type StatusFilter = (typeof FILTERS)[number];

export function RecentIncidents({ incidents, className }: { incidents: Incident[]; className?: string }) {
  const [filter, setFilter] = useState<StatusFilter>("All");
  const shown = filter === "All" ? incidents : incidents.filter((i) => i.status === filter);
  return (
    <Widget
      title="Recent incidents"
      className={className}
      action={
        <ToggleGroup
          aria-label="Filter recent incidents by status"
          size="sm"
          spacing={0}
          variant="outline"
          value={[filter]}
          // A segmented control always has one choice; pressing the active one again keeps it.
          onValueChange={(next) => next.length > 0 && setFilter(next[next.length - 1] as StatusFilter)}
        >
          {FILTERS.map((f) => (
            <ToggleGroupItem key={f} value={f} className="px-2.5 text-xs">
              {f}
            </ToggleGroupItem>
          ))}
        </ToggleGroup>
      }
    >
      <IncidentList
        incidents={shown}
        empty={
          incidents.length === 0 ? (
            <>No incidents yet. <Link href="/incidents/new" className="font-medium text-foreground underline-offset-4 hover:underline">Create one</Link> to see it here.</>
          ) : (
            `None of the latest ${incidents.length} incidents are ${filter.toLowerCase()}.`
          )
        }
      />
    </Widget>
  );
}

/** The API returns the ten latest events; the rail shows the newest few, the incident page has the full timeline. */
const ACTIVITY_ROWS = 6;

export function AgentActivity({ events }: { events: RecentEvent[] }) {
  const now = useMinute();
  if (events.length === 0) {
    return <p className="text-sm text-muted-foreground">No investigations have run. Activity appears here only when real investigation events exist.</p>;
  }
  return (
    <div className="relative">
    <span aria-hidden className="absolute top-2 bottom-2 left-[3px] w-px bg-foreground/15" />
    <ol className="space-y-5">
      {events.slice(0, ACTIVITY_ROWS).map((e) => (
        <li key={e.id} className="relative pl-6">
          {/* Marks each persisted event on the timeline. */}
          <span aria-hidden className="absolute top-1.5 left-0 size-[7px] rounded-full bg-foreground/70 ring-4 ring-background" />
          <Link href={`/incidents/${e.incidentId}`} className="group block rounded-sm outline-none focus-visible:ring-3 focus-visible:ring-ring/50">
            <span className="block text-sm font-medium group-hover:underline group-hover:underline-offset-4">{eventLabel({ type: e.type, payload: {} })}</span>
            <span className="mt-0.5 block truncate text-sm text-muted-foreground">{e.incidentTitle}</span>
            <span className="mt-1 flex flex-wrap items-center gap-2">
              <time dateTime={e.createdAt} title={new Date(e.createdAt).toLocaleString()} className="font-mono text-xs text-muted-foreground tabular-nums">
                {timeAgo(e.createdAt, now)}
              </time>
              <OriginBadge origin={e.origin} />
            </span>
          </Link>
        </li>
      ))}
    </ol>
    </div>
  );
}

export function QuickLinks({ projects, pendingApprovals }: { projects: number; pendingApprovals: number | null }) {
  const links = [
    { href: "/projects", icon: FolderKanban, name: "Projects", note: plural(projects, "project") },
    { href: "/approvals", icon: ShieldCheck, name: "Approvals", note: pendingApprovals === null ? "Review proposed actions" : pendingApprovals === 0 ? "Nothing waiting" : `${pendingApprovals} waiting` },
    { href: "/search", icon: Search, name: "Search", note: "Incidents and evidence" },
    { href: "/integrations", icon: Plug, name: "Integrations", note: "GitHub, Jira, Slack" },
  ];
  return (
    <ul className="-mx-2">
      {links.map(({ href, icon: Icon, name, note }) => (
        <li key={href}>
          <Link href={href} className="group flex items-center gap-3 rounded-md px-2 py-2 outline-none transition-colors hover:bg-muted/60 focus-visible:ring-3 focus-visible:ring-ring/50">
            <Icon aria-hidden className="size-4 shrink-0 text-muted-foreground" strokeWidth={1.75} />
            <span className="min-w-0 flex-1">
              <span className="block text-sm font-medium">{name}</span>
              <span className="block truncate text-xs text-muted-foreground">{note}</span>
            </span>
            <ArrowUpRight aria-hidden className="size-3.5 text-muted-foreground opacity-0 transition-opacity group-hover:opacity-100 group-focus-visible:opacity-100" />
          </Link>
        </li>
      ))}
    </ul>
  );
}
