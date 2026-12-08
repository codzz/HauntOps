"use client";

import Link from "next/link";
import { useId, useState } from "react";
import {
  Activity,
  ArrowUpRight,
  ChevronDown,
  CircleCheck,
  CircleDashed,
  CircleDot,
  Eye,
  ListFilter,
  Moon,
  Plus,
  ShieldCheck,
  Siren,
  SlidersHorizontal,
  Sun,
  Sunset,
  TriangleAlert,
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
import type { Accuracy, Incident, IncidentStatus, RecentEvent } from "@/lib/types";
import { useMinute } from "@/lib/use-clock";
import { cn } from "@/lib/utils";

/** Every widget on the home page. Ids are stored in this browser when a person hides one. */
export const WIDGETS = [
  { id: "attention", label: "Needs attention" },
  { id: "trend", label: "Incident activity" },
  { id: "severity", label: "Unresolved by severity" },
  { id: "projects", label: "Unresolved by project" },
  { id: "recent", label: "Recent incidents" },
  { id: "activity", label: "Agent activity" },
  { id: "resolved", label: "Recently resolved" },
  { id: "accuracy", label: "Investigator accuracy" },
] as const;
export type WidgetId = (typeof WIDGETS)[number]["id"];

const rowFocus = "outline-none focus-visible:ring-2 focus-visible:ring-ring/50";

/** The icon follows the local time of day; it is not weather. */
function DayIcon({ hour }: { hour: number }) {
  const Icon = hour >= 6 && hour < 17 ? Sun : hour >= 17 && hour < 20 ? Sunset : Moon;
  return <Icon aria-hidden className="size-3.5 text-warning" strokeWidth={1.75} />;
}

/** One quiet line under the page title: who is looking, and when. */
export function Greeting({ name }: { name: string | null }) {
  const now = useMinute();
  // Before the clock is known (server render, hydration) say nothing time-specific, so nothing mismatches.
  const date = now ? new Date(now) : null;
  const hello = date ? partOfDay(date.getHours()) : "Welcome";
  return (
    <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-[15px] leading-6">
      <p className="font-medium">{name ? `${hello}, ${name}` : hello}</p>
      <p className="flex h-6 items-center gap-1.5 text-muted-foreground">
        {date && (
          <>
            <DayIcon hour={date.getHours()} />
            <time dateTime={date.toISOString()}>
              {date.toLocaleDateString(undefined, { weekday: "long", month: "long", day: "numeric" })}
            </time>
          </>
        )}
      </p>
    </div>
  );
}

/** The page's one primary action. */
export function CreateIncidentAction() {
  return (
    <Link href="/incidents/new" data-slot="button" className={buttonVariants({ className: "px-3" })}>
      <Plus aria-hidden data-icon="inline-start" strokeWidth={1.75} />
      Create incident
    </Link>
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
  const anyHidden = WIDGETS.some((w) => hidden.has(w.id));
  return (
    <Popover>
      <PopoverTrigger render={<Button variant="outline" />}>
        <SlidersHorizontal aria-hidden data-icon="inline-start" strokeWidth={1.75} />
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
        <Button variant="ghost" size="sm" className="self-start" onClick={onShowAll} disabled={!anyHidden}>
          <Eye aria-hidden data-icon="inline-start" strokeWidth={1.75} />
          Show all
        </Button>
      </PopoverContent>
    </Popover>
  );
}

/** A titled panel: 15px title with an optional note and label, a control on the right, content below. */
export function Widget({
  title,
  description,
  badge,
  action,
  children,
  className,
}: {
  title: string;
  description?: string;
  badge?: React.ReactNode;
  action?: React.ReactNode;
  children: React.ReactNode;
  className?: string;
}) {
  return (
    <section aria-label={title} className={cn("flex min-w-0 flex-col panel", className)}>
      <div className="flex items-start justify-between gap-3 px-5 pt-4 pb-3">
        <div className="min-w-0 space-y-0.5">
          <h2 className="flex flex-wrap items-center gap-2 text-[15px] leading-6 font-semibold tracking-[-0.006em]">
            {title}
            {badge}
          </h2>
          {description && <p className="text-xs text-muted-foreground">{description}</p>}
        </div>
        {action && <div className="shrink-0">{action}</div>}
      </div>
      <div className="flex-1 px-5 pb-5">{children}</div>
    </section>
  );
}

function PanelSkeleton({ className }: { className?: string }) {
  return (
    <div className={cn("panel space-y-4 p-5", className)}>
      <Skeleton className="h-4 w-36" />
      <Skeleton className="h-full min-h-32 w-full" />
    </div>
  );
}

const overviewColumns = "grid items-start gap-4 xl:grid-cols-[minmax(0,1fr)_20rem] 2xl:grid-cols-[minmax(0,1fr)_24rem]";
const kpiGrid = "grid grid-cols-2 gap-3 md:grid-cols-4";

/** Same shape as the loaded page: the four counts over the wide column, the narrow column beside them. */
export function HomeSkeleton() {
  return (
    <div role="status" aria-label="Loading" className={overviewColumns}>
      <div className="space-y-4">
        <div className={kpiGrid}>
          {Array.from({ length: 4 }).map((_, i) => (
            <div key={i} className="panel space-y-4 p-4">
              <Skeleton className="size-9" />
              <Skeleton className="h-3.5 w-24" />
              <Skeleton className="h-8 w-12" />
            </div>
          ))}
        </div>
        <PanelSkeleton className="h-80" />
      </div>
      <PanelSkeleton className="h-80" />
    </div>
  );
}

export { overviewColumns };

const kpiTone = {
  neutral: "bg-secondary text-foreground",
  alert: "bg-destructive/10 text-destructive",
  warning: "bg-warning/15 text-foreground",
} as const;

function Kpi({
  href,
  icon: Icon,
  label,
  value,
  note,
  tone = "neutral",
  filled = false,
}: {
  href: string;
  icon: typeof Siren;
  label: string;
  value: string;
  note: string;
  tone?: keyof typeof kpiTone;
  /** The one solid tile on the page: something is waiting for a person. */
  filled?: boolean;
}) {
  const quiet = filled ? "text-primary-foreground" : "text-muted-foreground";
  return (
    <Link
      href={href}
      className={cn(
        "group panel flex min-w-0 flex-col p-4 transition-colors motion-reduce:transition-none",
        filled ? "bg-primary text-primary-foreground hover:bg-primary/90" : "hover:border-input",
        rowFocus,
      )}
    >
      <span className="flex items-start justify-between gap-2">
        <span aria-hidden className={cn("grid size-9 place-items-center rounded-lg", filled ? "bg-primary-foreground/15" : kpiTone[tone])}>
          <Icon className="size-[18px]" strokeWidth={1.75} />
        </span>
        <span aria-hidden className={cn("grid size-7 place-items-center rounded-lg", filled ? "bg-primary-foreground/15" : "bg-muted text-muted-foreground group-hover:text-foreground")}>
          <ArrowUpRight className="size-3.5 transition-transform group-hover:translate-x-px group-hover:-translate-y-px motion-reduce:transition-none" />
        </span>
      </span>
      <span className="mt-3 min-h-10 text-sm leading-5 font-medium text-balance">{label}</span>
      <span className="mt-3 text-4xl leading-10 font-medium tracking-[-0.03em] tabular-nums">{value}</span>
      <span className={cn("text-xs leading-4", quiet)}>{note}</span>
    </Link>
  );
}

/** Four counts, each a way into its list. Every number comes from the dashboard API; nothing is estimated. */
export function NeedsAttention({
  open,
  investigating,
  criticalOrHigh,
  unresolved,
  createdLastWeek,
  pendingApprovals,
}: {
  open: number;
  investigating: number;
  criticalOrHigh: number;
  unresolved: number;
  createdLastWeek: number;
  /** null while loading or when the approvals request failed. */
  pendingApprovals: number | null;
}) {
  return (
    <section aria-label="Needs attention">
      <h2 className="sr-only">Needs attention</h2>
      <div className={kpiGrid}>
        <Kpi href="/incidents" icon={CircleDashed} label="Open incidents" value={String(open)} note={`${createdLastWeek} created in the last 7 days`} />
        <Kpi href="/incidents" icon={CircleDot} label="Investigating" value={String(investigating)} note="Being investigated now" tone={investigating > 0 ? "warning" : "neutral"} />
        <Kpi
          href="/incidents"
          icon={TriangleAlert}
          label="High or critical, unresolved"
          value={String(criticalOrHigh)}
          note={`Of ${unresolved} unresolved`}
          tone={criticalOrHigh > 0 ? "alert" : "neutral"}
        />
        <Kpi
          href="/approvals"
          icon={ShieldCheck}
          label="Actions waiting for approval"
          value={pendingApprovals === null ? "n/a" : String(pendingApprovals)}
          note={pendingApprovals === null ? "Could not load approvals" : pendingApprovals === 0 ? "Nothing to review" : "Nothing runs until approved"}
          filled={!!pendingApprovals}
        />
      </div>
    </section>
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
  if (incidents.length === 0) return <p className="grid min-h-24 place-items-center px-4 text-center text-muted-foreground">{empty}</p>;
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
            render={<Button variant="outline" size="sm" />}
          >
            {filter}
            <ChevronDown aria-hidden className="size-3.5" strokeWidth={1.75} />
          </DropdownMenuTrigger>
          <DropdownMenuContent align="end" className="w-40">
            <DropdownMenuRadioGroup value={filter} onValueChange={(v) => setFilter(v as StatusFilter)}>
              {FILTERS.map((f) => {
                const { icon: Icon, className } = f === "All" ? { icon: ListFilter, className: "text-muted-foreground" } : statusIcon[f];
                return (
                  <DropdownMenuRadioItem key={f} value={f} closeOnClick>
                    <Icon aria-hidden className={className} strokeWidth={1.75} />
                    {f}
                  </DropdownMenuRadioItem>
                );
              })}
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
      <p className="grid min-h-24 place-items-center px-4 text-center text-muted-foreground">
        No investigations have run. Activity appears here only when real investigation events exist.
      </p>
    );
  }
  return (
    <ol className="-mx-2">
      {events.slice(0, ACTIVITY_ROWS).map((e, i, shown) => (
        <li key={e.id} className="relative">
          {/* A thin rail joins consecutive events, like the incident timeline. */}
          {i < shown.length - 1 && <span aria-hidden className="absolute top-8 bottom-0 left-[17px] w-px bg-border" />}
          <Link
            href={`/incidents/${e.incidentId}`}
            className={cn("flex gap-2.5 rounded-md px-2 py-2 transition-colors hover:bg-accent/60", rowFocus)}
          >
            <span aria-hidden className="mt-0.5 grid size-5 shrink-0 place-items-center rounded-full border bg-card">
              <Activity className="size-3 text-muted-foreground" strokeWidth={2} />
            </span>
            <span className="min-w-0 flex-1 space-y-0.5">
              <span className="flex items-baseline justify-between gap-2">
                <span className="truncate font-medium">{eventLabel({ type: e.type, payload: {} })}</span>
                <time dateTime={e.createdAt} title={new Date(e.createdAt).toLocaleString()} className="shrink-0 text-xs text-muted-foreground tabular-nums">
                  {timeAgo(e.createdAt, now)}
                </time>
              </span>
              <span className="flex items-center gap-2">
                <span className="min-w-0 truncate text-xs text-muted-foreground">{e.incidentTitle}</span>
                <OriginBadge origin={e.origin} className="shrink-0" />
              </span>
            </span>
          </Link>
        </li>
      ))}
    </ol>
  );
}

/**
 * How often the investigator's first-ranked hypothesis was the real cause, from people's verdicts on hypotheses. Shown
 * as plain counts: a percentage of three judged investigations would suggest more certainty than there is.
 */
export function InvestigatorAccuracy({ accuracy }: { accuracy: Accuracy | null }) {
  return (
    <Widget title="Investigator accuracy" description="From your verdicts on hypotheses">
      {!accuracy ? (
        <p className="text-muted-foreground">Could not load.</p>
      ) : accuracy.judged === 0 ? (
        <p className="text-muted-foreground">
          No verdicts yet. On an investigation&apos;s Root cause analysis tab, mark whether a hypothesis was the cause.
        </p>
      ) : (
        <dl className="grid grid-cols-[1fr_auto] gap-x-3 gap-y-1.5 text-sm" aria-label="Investigator accuracy">
          <dt className="text-muted-foreground">Investigations judged</dt>
          <dd className="text-right font-semibold tabular-nums">{accuracy.judged}</dd>
          <dt className="text-muted-foreground">Cause ranked first</dt>
          <dd className="text-right font-semibold tabular-nums">{accuracy.topHypothesisConfirmed}</dd>
          <dt className="text-muted-foreground">Cause in the top three</dt>
          <dd className="text-right font-semibold tabular-nums">{accuracy.confirmedInTopThree}</dd>
          <dt className="text-muted-foreground">No hypothesis was the cause</dt>
          <dd className="text-right font-semibold tabular-nums">{accuracy.noneConfirmed}</dd>
        </dl>
      )}
    </Widget>
  );
}
