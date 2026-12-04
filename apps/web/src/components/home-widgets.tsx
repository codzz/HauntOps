"use client";

import Link from "next/link";
import { useId, useState } from "react";
import {
  Activity,
  ChevronDown,
  CircleCheck,
  CircleDashed,
  CircleDot,
  FolderKanban,
  Moon,
  Plug,
  Search,
  ShieldCheck,
  Siren,
  SlidersHorizontal,
  Sun,
  Sunset,
} from "lucide-react";
import { OriginBadge, SeverityBadge } from "@/components/badges";
import { Button, buttonVariants } from "@/components/ui/button";
import { Checkbox } from "@/components/ui/checkbox";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu";
import { Popover, PopoverContent, PopoverDescription, PopoverHeader, PopoverTitle, PopoverTrigger } from "@/components/ui/popover";
import { Separator } from "@/components/ui/separator";
import { Skeleton } from "@/components/ui/skeleton";
import { eventLabel } from "@/lib/event-labels";
import { partOfDay, timeAgo } from "@/lib/format";
import type { Incident, IncidentStatus, RecentEvent } from "@/lib/types";
import { useMinute } from "@/lib/use-clock";
import { cn } from "@/lib/utils";

/** Every widget on the home page. Ids are stored in this browser when a person hides one. */
export const WIDGETS = [
  { id: "start", label: "Start an investigation" },
  { id: "attention", label: "Needs attention" },
  { id: "links", label: "Quick links" },
  { id: "recent", label: "Recent incidents" },
  { id: "resolved", label: "Recently resolved" },
  { id: "activity", label: "Agent activity" },
] as const;
export type WidgetId = (typeof WIDGETS)[number]["id"];

const plural = (n: number, word: string) => `${n} ${word}${n === 1 ? "" : "s"}`;
const rowFocus = "outline-none focus-visible:ring-2 focus-visible:ring-ring/50";

/** The icon follows the local time of day; it is not weather. */
function DayIcon({ hour }: { hour: number }) {
  const Icon = hour >= 6 && hour < 17 ? Sun : hour >= 17 && hour < 20 ? Sunset : Moon;
  return <Icon aria-hidden className="size-4 text-warning" strokeWidth={1.75} />;
}

export function Greeting({ name }: { name: string | null }) {
  const now = useMinute();
  // Before the clock is known (server render, hydration) say nothing time-specific, so nothing mismatches.
  const date = now ? new Date(now) : null;
  const hello = date ? partOfDay(date.getHours()) : "Welcome";
  return (
    <div className="text-center">
      <p className="text-xl leading-6 font-semibold">{name ? `${hello}, ${name}` : hello}</p>
      <p className="mt-1 flex h-5 items-center justify-center gap-1.5 text-sm text-muted-foreground">
        {date && (
          <>
            <DayIcon hour={date.getHours()} />
            <time dateTime={date.toISOString()}>
              {date.toLocaleDateString(undefined, { weekday: "long", month: "short", day: "numeric" })}{" "}
              {date.toLocaleTimeString(undefined, { hour: "2-digit", minute: "2-digit", hour12: false })}
            </time>
          </>
        )}
      </p>
    </div>
  );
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
      <PopoverTrigger render={<Button variant="outline" size="sm" className="gap-1.5" />}>
        <SlidersHorizontal aria-hidden strokeWidth={1.75} />
        Manage widgets
      </PopoverTrigger>
      <PopoverContent align="end" className="w-60">
        <PopoverHeader>
          <PopoverTitle>Widgets</PopoverTitle>
          <PopoverDescription className="text-xs">Saved in this browser only.</PopoverDescription>
        </PopoverHeader>
        <ul className="-mx-1">
          {WIDGETS.map((w) => {
            const labelId = `${baseId}-${w.id}`;
            return (
              <li key={w.id}>
                <label className="flex h-8 cursor-pointer items-center gap-2.5 rounded-md px-1.5 transition-colors hover:bg-accent">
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

/** A titled region: quiet 14px label, optional control on the right, content below. No extra chrome. */
export function Widget({ title, action, children }: { title: string; action?: React.ReactNode; children: React.ReactNode }) {
  return (
    <section aria-label={title} className="space-y-3">
      <div className="flex h-7 items-center justify-between gap-3">
        <h2 className="text-sm font-medium text-muted-foreground">{title}</h2>
        {action}
      </div>
      {children}
    </section>
  );
}

export function HomeSkeleton() {
  return (
    <div role="status" aria-label="Loading" className="space-y-10">
      <Skeleton className="h-28 w-full rounded-lg" />
      <div className="grid grid-cols-2 gap-3 sm:grid-cols-4">
        {Array.from({ length: 4 }).map((_, i) => <Skeleton key={i} className="h-16 rounded-lg" />)}
      </div>
      <div className="space-y-2">
        {Array.from({ length: 5 }).map((_, i) => <Skeleton key={i} className="h-8" />)}
      </div>
    </div>
  );
}

export function StartInvestigation() {
  return (
    <div className="flex flex-col gap-4 rounded-lg border bg-card p-5 sm:flex-row sm:items-center sm:gap-5">
      <span aria-hidden className="grid size-12 shrink-0 place-items-center rounded-lg border bg-secondary">
        <Siren className="size-5 text-primary" strokeWidth={1.75} />
      </span>
      <div className="min-w-0 flex-1 space-y-1">
        <p className="text-base font-semibold">Something broke? Start an investigation.</p>
        <p className="text-muted-foreground">
          Describe what happened. HauntOps gathers evidence from logs, code and tests, and reports what it could not find.
        </p>
      </div>
      <Link href="/incidents/new" className={buttonVariants({ className: "shrink-0 px-3" })}>
        Create incident
      </Link>
    </div>
  );
}

function Tile({ href, label, value, alert }: { href: string; label: string; value: string; alert?: boolean }) {
  return (
    <Link href={href} className={cn("flex flex-col gap-1 rounded-lg border bg-card px-3.5 py-3 transition-colors hover:bg-accent/60", rowFocus)}>
      <span className={cn("text-xl leading-6 font-semibold tabular-nums", alert && "text-destructive")}>{value}</span>
      <span className="text-xs text-muted-foreground">{label}</span>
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
    <div className="grid grid-cols-2 gap-3 sm:grid-cols-4">
      <Tile href="/incidents" label="Open incidents" value={String(open)} />
      <Tile href="/incidents" label="Investigating" value={String(investigating)} />
      <Tile href="/incidents" label="High or critical, unresolved" value={String(criticalOrHigh)} alert={criticalOrHigh > 0} />
      <Tile href="/approvals" label="Actions waiting for approval" value={pendingApprovals === null ? "n/a" : String(pendingApprovals)} />
    </div>
  );
}

export function QuickLinks({ projects, pendingApprovals }: { projects: number; pendingApprovals: number | null }) {
  const links = [
    { href: "/projects", icon: FolderKanban, name: "Projects", note: plural(projects, "project") },
    { href: "/approvals", icon: ShieldCheck, name: "Approvals", note: pendingApprovals === null ? "Proposed actions" : pendingApprovals === 0 ? "Nothing waiting" : `${pendingApprovals} waiting` },
    { href: "/search", icon: Search, name: "Search", note: "Incidents and evidence" },
    { href: "/integrations", icon: Plug, name: "Integrations", note: "GitHub, Jira, Slack" },
  ];
  return (
    <ul className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
      {links.map(({ href, icon: Icon, name, note }) => (
        <li key={href}>
          <Link href={href} className={cn("flex h-14 items-center gap-3 rounded-lg border bg-card px-3 transition-colors hover:bg-accent/60", rowFocus)}>
            <Icon aria-hidden className="size-4 shrink-0 text-muted-foreground" strokeWidth={1.75} />
            <span className="min-w-0">
              <span className="block truncate font-medium">{name}</span>
              <span className="block truncate text-xs text-muted-foreground">{note}</span>
            </span>
          </Link>
        </li>
      ))}
    </ul>
  );
}

const statusIcon: Record<IncidentStatus, { icon: typeof CircleDot; className: string }> = {
  Open: { icon: CircleDashed, className: "text-muted-foreground" },
  Investigating: { icon: CircleDot, className: "text-warning" },
  Resolved: { icon: CircleCheck, className: "text-success" },
};

function IncidentLine({ incident, now }: { incident: Incident; now: number }) {
  const at = incident.resolvedAt ?? incident.createdAt;
  const { icon: StatusIcon, className } = statusIcon[incident.status];
  return (
    <li>
      <Link
        href={`/incidents/${incident.id}`}
        className={cn("flex min-h-9 flex-wrap items-center gap-x-2.5 gap-y-1 rounded-md px-2 py-1.5 transition-colors hover:bg-accent/60", rowFocus)}
      >
        <StatusIcon aria-label={incident.status} className={cn("size-4 shrink-0", className)} strokeWidth={2} />
        <span className="flex min-w-0 flex-1 basis-56 items-baseline gap-2">
          <span className="max-w-[65%] shrink-0 truncate font-medium">{incident.title}</span>
          <span className="min-w-0 truncate text-xs text-muted-foreground">{incident.projectName}</span>
        </span>
        <time dateTime={at} title={new Date(at).toLocaleString()} className="shrink-0 text-xs text-muted-foreground tabular-nums">
          {timeAgo(at, now)}
        </time>
        <span className="flex shrink-0 items-center gap-1.5">
          <OriginBadge origin={incident.origin} />
          <SeverityBadge severity={incident.severity} />
        </span>
      </Link>
    </li>
  );
}

export function IncidentList({ incidents, empty }: { incidents: Incident[]; empty: React.ReactNode }) {
  const now = useMinute();
  if (incidents.length === 0) return <p className="rounded-lg border border-dashed px-4 py-5 text-center text-muted-foreground">{empty}</p>;
  return (
    <ul className="-mx-2">
      {incidents.map((i) => <IncidentLine key={i.id} incident={i} now={now} />)}
    </ul>
  );
}

const FILTERS = ["All", "Open", "Investigating", "Resolved"] as const;
type StatusFilter = (typeof FILTERS)[number];

export function RecentIncidents({ incidents }: { incidents: Incident[] }) {
  const [filter, setFilter] = useState<StatusFilter>("All");
  const shown = filter === "All" ? incidents : incidents.filter((i) => i.status === filter);
  return (
    <Widget
      title="Recent incidents"
      action={
        <DropdownMenu>
          <DropdownMenuTrigger
            aria-label={`Filter recent incidents by status: ${filter}`}
            render={<Button variant="outline" size="sm" className="gap-1" />}
          >
            {filter}
            <ChevronDown aria-hidden className="size-3.5" />
          </DropdownMenuTrigger>
          <DropdownMenuContent align="end" className="w-40">
            <DropdownMenuRadioGroup value={filter} onValueChange={(v) => setFilter(v as StatusFilter)}>
              {FILTERS.map((f) => (
                <DropdownMenuRadioItem key={f} value={f} closeOnClick>
                  {f}
                </DropdownMenuRadioItem>
              ))}
            </DropdownMenuRadioGroup>
          </DropdownMenuContent>
        </DropdownMenu>
      }
    >
      <IncidentList
        incidents={shown}
        empty={
          incidents.length === 0 ? (
            <>
              No incidents yet.{" "}
              <Link href="/incidents/new" className="font-medium text-primary underline-offset-4 hover:underline">
                Create one
              </Link>{" "}
              to see it here.
            </>
          ) : (
            `None of the latest ${incidents.length} incidents are ${filter.toLowerCase()}.`
          )
        }
      />
    </Widget>
  );
}

/** The API returns the ten latest events; the home page shows the newest few, the incident page has the full timeline. */
const ACTIVITY_ROWS = 5;

export function AgentActivity({ events }: { events: RecentEvent[] }) {
  const now = useMinute();
  if (events.length === 0) {
    return (
      <p className="rounded-lg border border-dashed px-4 py-5 text-center text-muted-foreground">
        No investigations have run. Activity appears here only when real investigation events exist.
      </p>
    );
  }
  return (
    <ul className="-mx-2">
      {events.slice(0, ACTIVITY_ROWS).map((e) => (
        <li key={e.id}>
          <Link
            href={`/incidents/${e.incidentId}`}
            className={cn("flex min-h-9 flex-wrap items-center gap-x-2.5 gap-y-1 rounded-md px-2 py-1.5 transition-colors hover:bg-accent/60", rowFocus)}
          >
            <Activity aria-hidden className="size-4 shrink-0 text-muted-foreground" strokeWidth={1.75} />
            <span className="shrink-0 font-medium">{eventLabel({ type: e.type, payload: {} })}</span>
            <span className="min-w-0 flex-1 basis-40 truncate text-muted-foreground">{e.incidentTitle}</span>
            <time dateTime={e.createdAt} title={new Date(e.createdAt).toLocaleString()} className="shrink-0 text-xs text-muted-foreground tabular-nums">
              {timeAgo(e.createdAt, now)}
            </time>
            <OriginBadge origin={e.origin} />
          </Link>
        </li>
      ))}
    </ul>
  );
}
