"use client";

import { Hint } from "@/components/ui/tooltip";
import Link from "next/link";
import { useId, useState } from "react";
import {
  ChartColumnBig,
  ChevronDown,
  CircleCheck,
  CircleDashed,
  CircleDot,
  Eye,
  List as ListIcon,
  ListFilter,
  Plus,
  SlidersHorizontal,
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
import { timeAgo } from "@/lib/format";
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

/** One quiet line under the page title: who is looking, and when. */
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

/**
 * A report card: 12px corners and a hairline border, a header with an icon, a bold title and a grey subtitle, a rule,
 * then the content. `flush` lets lists run to the card edges (their rows carry the inset).
 */
export type WidgetKind = "chart" | "list";

function KindIcon({ kind }: { kind: WidgetKind }) {
  const Icon = kind === "list" ? ListIcon : ChartColumnBig;
  return <Icon aria-hidden className="size-4 shrink-0 text-chart-1" strokeWidth={1.75} />;
}

export function Widget({
  title,
  description,
  kind = "chart",
  badge,
  action,
  flush = false,
  children,
  className,
}: {
  title: string;
  description?: string;
  /** What the card shows, drawn as one small type icon the same way on every card, as report cards do. */
  kind?: WidgetKind;
  badge?: React.ReactNode;
  action?: React.ReactNode;
  flush?: boolean;
  children: React.ReactNode;
  className?: string;
}) {
  return (
    <section aria-label={title} className={cn("flex min-w-0 flex-col overflow-hidden rounded-card border bg-card", className)}>
      <div className="flex items-start justify-between gap-3 border-b px-5 pt-3.5 pb-3">
        <div className="min-w-0">
          <h2 className="flex flex-wrap items-center gap-2 text-base leading-6 font-bold tracking-[-0.01em]">
            <KindIcon kind={kind} />
            {title}
            {badge}
          </h2>
          {description && <p className="mt-0.5 text-[13px] text-muted-foreground">{description}</p>}
        </div>
        {action && <div className="shrink-0">{action}</div>}
      </div>
      <div className={cn("flex-1", flush ? "py-1" : "px-5 py-4")}>{children}</div>
    </section>
  );
}

function PanelSkeleton({ className }: { className?: string }) {
  return (
    <div className={cn("space-y-4 rounded-card border p-5", className)}>
      <Skeleton className="h-4 w-36" />
      <Skeleton className="h-full min-h-32 w-full" />
    </div>
  );
}

/** The board grid: three columns on wide screens, a card may span two. Dense flow fills the holes a hidden card leaves. */
const overviewColumns = "grid grid-flow-row-dense items-stretch gap-5 md:grid-cols-2 xl:grid-cols-3";

/** Same shape as the loaded page: four metric cards, then the board. */
export function HomeSkeleton() {
  return (
    <div role="status" aria-label="Loading" className="space-y-8">
      <div className="grid gap-5 sm:grid-cols-2 xl:grid-cols-4">
        {Array.from({ length: 4 }).map((_, i) => <PanelSkeleton key={i} className="h-36" />)}
      </div>
      <div className={overviewColumns}>
        <PanelSkeleton className="h-80 md:col-span-2" />
        <PanelSkeleton className="h-80" />
      </div>
    </div>
  );
}

export { overviewColumns };

function Metric({ href, label, value, note, tone }: {
  href: string;
  label: string;
  value: string;
  note: string;
  /** Set only when the number asks for something: danger to look, action to decide. */
  tone?: "danger" | "action";
}) {
  return (
    <li className="min-w-0">
      <Link
        href={href}
        className={cn(
          "group flex h-full flex-col rounded-card border bg-card px-5 pt-4 pb-4 transition-colors hover:border-input hover:bg-muted/40 motion-reduce:transition-none",
          rowFocus,
        )}
      >
        <span className="text-sm font-semibold underline-offset-4 group-hover:underline">{label}</span>
        <span
          className={cn(
            "mt-3 text-[44px] leading-none font-bold tracking-[-0.04em] tabular-nums",
            tone === "danger" && "text-destructive",
            tone === "action" && "text-primary",
          )}
        >
          {value}
        </span>
        <span className="mt-2 text-[13px] text-muted-foreground">{note}</span>
      </Link>
    </li>
  );
}

/** Four metric cards, each a way into its list. Every number comes from the dashboard API; nothing is estimated. */
export function NeedsAttention({ open, investigating, criticalOrHigh, pendingApprovals, projects }: {
  open: number;
  investigating: number;
  criticalOrHigh: number;
  /** null while loading or when the approvals request failed. */
  pendingApprovals: number | null;
  projects: number;
}) {
  return (
    <section aria-label="Needs attention">
      <h2 className="sr-only">Needs attention</h2>
      <ul className="grid gap-5 sm:grid-cols-2 xl:grid-cols-4">
        <Metric href="/incidents?status=Open" label="Open incidents" value={String(open)}
          note={`Across ${projects} project${projects === 1 ? "" : "s"}`} />
        <Metric href="/incidents?status=Investigating" label="Investigating" value={String(investigating)}
          note="An investigation is running or queued" />
        <Metric href="/incidents" label="High or critical, unresolved" value={String(criticalOrHigh)}
          note="Open or investigating" tone={criticalOrHigh > 0 ? "danger" : undefined} />
        <Metric
          href="/approvals"
          label="Actions waiting for approval"
          value={pendingApprovals === null ? "–" : String(pendingApprovals)}
          note={pendingApprovals === null ? "Could not load approvals" : "Nothing is sent until someone approves"}
          tone={pendingApprovals ? "action" : undefined}
        />
      </ul>
    </section>
  );
}

const statusIcon: Record<IncidentStatus, { icon: typeof CircleDot; className: string }> = {
  Open: { icon: CircleDashed, className: "text-muted-foreground" },
  Investigating: { icon: CircleDot, className: "text-warning" },
  Resolved: { icon: CircleCheck, className: "text-success" },
};

function IncidentLine({ incident, now, compact }: { incident: Incident; now: number; compact: boolean }) {
  const at = incident.resolvedAt ?? incident.createdAt;
  const { icon: StatusIcon, className } = statusIcon[incident.status];
  const time = (
    <Hint label={new Date(at).toLocaleString()}>
      <time dateTime={at} className="shrink-0 text-xs text-muted-foreground tabular-nums">
        {timeAgo(at, now)}
      </time>
    </Hint>
  );
  if (compact) {
    return (
      <li>
        <Link href={`/incidents/${incident.id}`} className={cn("flex items-start gap-2.5 px-5 py-2.5 transition-colors hover:bg-muted/60", rowFocus)}>
          <StatusIcon aria-label={incident.status} className={cn("mt-0.5 size-4 shrink-0", className)} strokeWidth={2} />
          <span className="min-w-0 flex-1">
            <span className="block truncate font-medium">{incident.title}</span>
            <span className="mt-0.5 flex min-w-0 items-center gap-1.5 text-xs text-muted-foreground">
              <span className="min-w-0 truncate">{incident.projectName}</span>
              <span aria-hidden>·</span>
              {time}
            </span>
          </span>
          <SeverityBadge severity={incident.severity} />
        </Link>
      </li>
    );
  }
  return (
    <li>
      <Link
        href={`/incidents/${incident.id}`}
        className={cn("flex min-h-11 flex-wrap items-center gap-x-2.5 gap-y-1 px-5 py-2 transition-colors hover:bg-muted/60", rowFocus)}
      >
        <StatusIcon aria-label={incident.status} className={cn("size-4 shrink-0", className)} strokeWidth={2} />
        <span className="flex min-w-0 flex-1 basis-56 items-baseline gap-2">
          <span className="max-w-[70%] shrink-0 truncate font-medium">{incident.title}</span>
          <span className="min-w-0 truncate text-xs text-muted-foreground">{incident.projectName}</span>
        </span>
        {time}
        <span className="flex shrink-0 items-center gap-1.5">
          <OriginBadge origin={incident.origin} />
          <SeverityBadge severity={incident.severity} />
        </span>
      </Link>
    </li>
  );
}

export function IncidentList({ incidents, empty, compact = false }: { incidents: Incident[]; empty: React.ReactNode; compact?: boolean }) {
  const now = useMinute();
  if (incidents.length === 0) return <p className="grid min-h-24 place-items-center px-5 text-center text-muted-foreground">{empty}</p>;
  return (
    <ul className="divide-y divide-border/70">
      {incidents.map((i) => <IncidentLine key={i.id} incident={i} now={now} compact={compact} />)}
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
      description="The latest incidents in every project"
      kind="list"
      flush
      className="h-full"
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
      <p className="grid min-h-24 place-items-center px-5 text-center text-muted-foreground">
        No investigations have run yet.
      </p>
    );
  }
  return (
    <ol className="divide-y divide-border/70">
      {events.slice(0, ACTIVITY_ROWS).map((e) => (
        <li key={e.id}>
          <Link href={`/incidents/${e.incidentId}`} className={cn("block px-5 py-2.5 transition-colors hover:bg-muted/60", rowFocus)}>
            <span className="flex items-baseline justify-between gap-2">
              <span className="truncate font-medium">{eventLabel({ type: e.type, payload: {} })}</span>
              <Hint label={new Date(e.createdAt).toLocaleString()}>
                <time dateTime={e.createdAt} className="shrink-0 text-xs text-muted-foreground tabular-nums">
                  {timeAgo(e.createdAt, now)}
                </time>
              </Hint>
            </span>
            <span className="flex items-center gap-2">
              <span className="min-w-0 truncate text-xs text-muted-foreground">{e.incidentTitle}</span>
              <OriginBadge origin={e.origin} className="shrink-0" />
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
        <div className="space-y-4">
          <p className="flex items-baseline gap-2">
            <span className="text-[44px] leading-none font-bold tracking-[-0.04em] tabular-nums">{accuracy.topHypothesisConfirmed}</span>
            <span className="text-muted-foreground">of {accuracy.judged} judged investigations had the cause ranked first</span>
          </p>
          <dl className="grid grid-cols-[1fr_auto] gap-x-3 gap-y-1.5 border-t pt-3 text-sm">
            <dt className="text-muted-foreground">Investigations judged</dt>
            <dd className="figures text-right">{accuracy.judged}</dd>
            <dt className="text-muted-foreground">Cause ranked first</dt>
            <dd className="figures text-right">{accuracy.topHypothesisConfirmed}</dd>
            <dt className="text-muted-foreground">Cause in the top three</dt>
            <dd className="figures text-right">{accuracy.confirmedInTopThree}</dd>
            <dt className="text-muted-foreground">No hypothesis was the cause</dt>
            <dd className="figures text-right">{accuracy.noneConfirmed}</dd>
          </dl>
        </div>
      )}
    </Widget>
  );
}
