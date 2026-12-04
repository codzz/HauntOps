"use client";

import Link from "next/link";
import { useEffect, useId, useRef, useState } from "react";
import { Activity, FolderKanban, Plug, Search, ShieldCheck, Siren, SlidersHorizontal } from "lucide-react";
import { OriginBadge, SeverityBadge, StatusBadge } from "@/components/badges";
import { NativeSelect } from "@/components/native-select";
import { Button, buttonVariants } from "@/components/ui/button";
import { Skeleton } from "@/components/ui/skeleton";
import { eventLabel } from "@/lib/event-labels";
import { partOfDay, timeAgo } from "@/lib/format";
import type { Incident, IncidentStatus, RecentEvent } from "@/lib/types";
import { useMinute } from "@/lib/use-clock";
import { cn } from "@/lib/utils";

/** Every widget on the home page. The ids are stored in this browser when a person hides one. */
export const WIDGETS = [
  { id: "start", label: "Start an investigation" },
  { id: "attention", label: "Needs attention" },
  { id: "links", label: "Quick links" },
  { id: "recent", label: "Recent incidents" },
  { id: "resolved", label: "Recently resolved" },
  { id: "activity", label: "Agent activity" },
] as const;
export type WidgetId = (typeof WIDGETS)[number]["id"];

export function Greeting({ name }: { name: string | null }) {
  const now = useMinute();
  // Before the clock is known (server render, hydration) say nothing time-specific.
  const date = now ? new Date(now) : null;
  const hello = date ? partOfDay(date.getHours()) : "Welcome";
  return (
    <div className="text-center">
      <p className="text-2xl font-semibold tracking-tight">{name ? `${hello}, ${name}` : hello}</p>
      <p className="mt-1 h-5 text-sm text-muted-foreground">
        {date && (
          <time dateTime={date.toISOString()}>
            {date.toLocaleDateString(undefined, { weekday: "long", month: "short", day: "numeric" })}{" "}
            {date.toLocaleTimeString(undefined, { hour: "2-digit", minute: "2-digit" })}
          </time>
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
  const [open, setOpen] = useState(false);
  const panelId = useId();
  const root = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && setOpen(false);
    const onPointer = (e: PointerEvent) => {
      if (root.current && !root.current.contains(e.target as Node)) setOpen(false);
    };
    document.addEventListener("keydown", onKey);
    document.addEventListener("pointerdown", onPointer);
    return () => {
      document.removeEventListener("keydown", onKey);
      document.removeEventListener("pointerdown", onPointer);
    };
  }, [open]);

  return (
    <div ref={root} className="relative">
      <Button variant="outline" size="sm" aria-expanded={open} aria-controls={panelId} onClick={() => setOpen((v) => !v)}>
        <SlidersHorizontal aria-hidden data-icon="inline-start" />
        Manage widgets
      </Button>
      {open && (
        <div id={panelId} role="group" aria-label="Widgets on this page" className="absolute right-0 top-full z-20 mt-2 w-64 rounded-lg border bg-popover p-3 text-popover-foreground shadow-md">
          <ul className="space-y-1">
            {WIDGETS.map((w) => (
              <li key={w.id}>
                <label className="flex cursor-pointer items-center gap-2 rounded-md px-2 py-1.5 text-sm hover:bg-muted">
                  <input
                    type="checkbox"
                    className="size-4 accent-primary"
                    checked={!hidden.has(w.id)}
                    onChange={(e) => onToggle(w.id, e.target.checked)}
                  />
                  {w.label}
                </label>
              </li>
            ))}
          </ul>
          <p className="mt-2 px-2 text-xs text-muted-foreground">Saved in this browser only.</p>
          <Button variant="ghost" size="sm" className="mt-1" onClick={onShowAll} disabled={hidden.size === 0}>
            Show all
          </Button>
        </div>
      )}
    </div>
  );
}

export function Widget({ title, action, children }: { title: string; action?: React.ReactNode; children: React.ReactNode }) {
  return (
    <section aria-label={title} className="space-y-3">
      <div className="flex min-h-7 items-center justify-between gap-3">
        <h2 className="text-sm font-medium text-muted-foreground">{title}</h2>
        {action}
      </div>
      {children}
    </section>
  );
}

export function HomeSkeleton() {
  return (
    <div role="status" aria-label="Loading" className="space-y-8">
      <Skeleton className="h-28 w-full" />
      <Skeleton className="h-20 w-full" />
      <div className="space-y-2">
        {Array.from({ length: 4 }).map((_, i) => (
          <Skeleton key={i} className="h-12 w-full" />
        ))}
      </div>
    </div>
  );
}

export function StartInvestigation() {
  return (
    <div className="flex flex-col gap-4 rounded-lg border p-5 sm:flex-row sm:items-center">
      <span aria-hidden className="grid size-11 shrink-0 place-items-center rounded-lg bg-muted">
        <Siren className="size-5" />
      </span>
      <div className="min-w-0 flex-1">
        <p className="font-medium">Something broke? Describe it.</p>
        <p className="mt-1 text-sm text-muted-foreground">
          HauntOps gathers evidence from logs, code and tests, and says what it could not find.
        </p>
      </div>
      <Link href="/incidents/new" className={buttonVariants({ size: "lg", className: "px-4" })}>
        Create incident
      </Link>
    </div>
  );
}

function Figure({ href, label, value, alert }: { href: string; label: string; value: string; alert?: boolean }) {
  return (
    <Link href={href} className="flex flex-col gap-1 px-4 py-3 transition-colors hover:bg-muted/50 focus-visible:z-10 focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-ring">
      <span className={cn("text-2xl font-semibold tabular-nums", alert && "text-destructive")}>{value}</span>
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
    <div className="grid grid-cols-2 divide-x divide-y overflow-hidden rounded-lg border sm:grid-cols-4 sm:divide-y-0">
      <Figure href="/incidents" label="Open incidents" value={String(open)} />
      <Figure href="/incidents" label="Investigating" value={String(investigating)} />
      <Figure href="/incidents" label="High or critical, unresolved" value={String(criticalOrHigh)} alert={criticalOrHigh > 0} />
      <Figure href="/approvals" label="Actions waiting for approval" value={pendingApprovals === null ? "n/a" : String(pendingApprovals)} />
    </div>
  );
}

function LinkTile({ href, icon: Icon, name, note }: { href: string; icon: typeof Search; name: string; note: string }) {
  return (
    <Link href={href} className="flex items-start gap-3 rounded-lg border p-3 transition-colors hover:bg-muted/50 focus-visible:outline-2 focus-visible:outline-ring">
      <span aria-hidden className="grid size-8 shrink-0 place-items-center rounded-md bg-muted">
        <Icon className="size-4" />
      </span>
      <span className="min-w-0">
        <span className="block truncate text-sm font-medium">{name}</span>
        <span className="block truncate text-xs text-muted-foreground">{note}</span>
      </span>
    </Link>
  );
}

export function QuickLinks({ projects, pendingApprovals }: { projects: number; pendingApprovals: number | null }) {
  const approvalsNote = pendingApprovals === null ? "Review proposed actions" : pendingApprovals === 0 ? "Nothing waiting" : `${pendingApprovals} waiting`;
  return (
    <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
      <LinkTile href="/projects" icon={FolderKanban} name="Projects" note={`${projects} ${projects === 1 ? "project" : "projects"}`} />
      <LinkTile href="/approvals" icon={ShieldCheck} name="Approvals" note={approvalsNote} />
      <LinkTile href="/search" icon={Search} name="Search" note="Incidents and evidence" />
      <LinkTile href="/integrations" icon={Plug} name="Integrations" note="GitHub, Jira, Slack" />
    </div>
  );
}

function IncidentLine({ incident, now }: { incident: Incident; now: number }) {
  const at = incident.resolvedAt ?? incident.createdAt;
  return (
    <li>
      <Link
        href={`/incidents/${incident.id}`}
        className="flex flex-col gap-1.5 px-2 py-2.5 transition-colors hover:bg-muted/50 focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-ring sm:flex-row sm:items-center sm:justify-between sm:gap-3"
      >
        <span className="min-w-0">
          <span className="block truncate text-sm font-medium">{incident.title}</span>
          <span className="block truncate text-xs text-muted-foreground">
            {incident.projectName}, <time dateTime={at} title={new Date(at).toLocaleString()}>{timeAgo(at, now)}</time>
          </span>
        </span>
        <span className="flex shrink-0 flex-wrap items-center gap-1.5">
          <OriginBadge origin={incident.origin} />
          <SeverityBadge severity={incident.severity} />
          <StatusBadge status={incident.status} />
        </span>
      </Link>
    </li>
  );
}

export function IncidentList({ incidents, empty }: { incidents: Incident[]; empty: string }) {
  const now = useMinute();
  if (incidents.length === 0) return <p className="rounded-lg border border-dashed p-4 text-sm text-muted-foreground">{empty}</p>;
  return (
    <ul className="-mx-2 divide-y">
      {incidents.map((i) => (
        <IncidentLine key={i.id} incident={i} now={now} />
      ))}
    </ul>
  );
}

type StatusFilter = "All" | IncidentStatus;

export function RecentIncidents({ incidents }: { incidents: Incident[] }) {
  const [filter, setFilter] = useState<StatusFilter>("All");
  const shown = filter === "All" ? incidents : incidents.filter((i) => i.status === filter);
  return (
    <Widget
      title="Recent incidents"
      action={
        <NativeSelect
          aria-label="Filter recent incidents by status"
          className="h-7 w-auto min-w-28 text-xs"
          value={filter}
          onChange={(e) => setFilter(e.target.value as StatusFilter)}
        >
          <option value="All">All</option>
          <option value="Open">Open</option>
          <option value="Investigating">Investigating</option>
          <option value="Resolved">Resolved</option>
        </NativeSelect>
      }
    >
      <IncidentList
        incidents={shown}
        empty={incidents.length === 0 ? "No incidents yet. Create one to see it here." : `None of the latest ${incidents.length} incidents are ${filter.toLowerCase()}.`}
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
      <p className="rounded-lg border border-dashed p-4 text-sm text-muted-foreground">
        No investigations have run. Activity appears here only when real investigation events exist.
      </p>
    );
  }
  return (
    <ul className="-mx-2 divide-y">
      {events.slice(0, ACTIVITY_ROWS).map((e) => (
        <li key={e.id}>
          <Link
            href={`/incidents/${e.incidentId}`}
            className="flex items-center gap-3 px-2 py-2.5 text-sm transition-colors hover:bg-muted/50 focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-ring"
          >
            <Activity aria-hidden className="size-4 shrink-0 text-muted-foreground" />
            <span className="min-w-0 flex-1">
              <span className="block truncate font-medium">{eventLabel({ type: e.type, payload: {} })}</span>
              <span className="block truncate text-xs text-muted-foreground">{e.incidentTitle}</span>
            </span>
            <span className="flex shrink-0 flex-wrap items-center justify-end gap-1.5 text-xs text-muted-foreground">
              <OriginBadge origin={e.origin} />
              <time dateTime={e.createdAt} title={new Date(e.createdAt).toLocaleString()}>{timeAgo(e.createdAt, now)}</time>
            </span>
          </Link>
        </li>
      ))}
    </ul>
  );
}
