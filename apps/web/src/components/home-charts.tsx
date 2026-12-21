"use client";

import Link from "next/link";
import { Bar, BarChart, CartesianGrid, XAxis, YAxis } from "recharts";
import { OriginBadge } from "@/components/badges";
import { Widget } from "@/components/home-widgets";
import { ChartContainer, ChartTooltip, ChartTooltipContent, type ChartConfig } from "@/components/ui/chart";
import type { DashboardTrends, Severity } from "@/lib/types";
import { useReducedMotion } from "@/lib/use-reduced-motion";

// The API buckets by UTC calendar day, so dates are parsed and printed in UTC to keep each point on its own day.
const utcDay = (iso: string) => new Date(`${iso}T00:00:00Z`);
const shortDay = (iso: string) => utcDay(iso).toLocaleDateString(undefined, { month: "short", day: "numeric", timeZone: "UTC" });
const longDay = (iso: string) =>
  utcDay(iso).toLocaleDateString(undefined, { weekday: "short", month: "short", day: "numeric", timeZone: "UTC" });
const plural = (n: number, word: string) => `${n} ${word}${n === 1 ? "" : "s"}`;

/** Shown next to a chart title when demo or recorded incidents are part of the aggregate. */
function DemoNote({ trends }: { trends: DashboardTrends }) {
  return trends.includesDemo ? <OriginBadge origin="Demo" /> : null;
}

function ChartEmpty({ children }: { children: React.ReactNode }) {
  return <p className="grid min-h-40 place-items-center px-4 text-center text-muted-foreground">{children}</p>;
}

/** The ranges the overview's date control offers, in days. */
export const RANGES = [7, 14, 30] as const;
export type Range = (typeof RANGES)[number];

const trendConfig = {
  created: { label: "Created", color: "var(--chart-1)" },
  resolved: { label: "Resolved", color: "var(--chart-2)" },
} satisfies ChartConfig;

/** Axis labels small and grey, as on a report. */
const axisTick = { fill: "var(--chart-ink)", fontSize: 11.5, fontWeight: 500 };

/** Incidents created and resolved per day over the board's range. Totals double as the legend. */
export function IncidentTrend({ trends, range }: { trends: DashboardTrends; range: Range }) {
  const reduce = useReducedMotion();
  const data = trends.daily.slice(-Math.min(range, trends.days));
  const created = data.reduce((n, d) => n + d.created, 0);
  const resolved = data.reduce((n, d) => n + d.resolved, 0);

  return (
    <Widget
      title="Incident activity"
      description={`Created and resolved per day, last ${range} days (UTC)`}
      badge={<DemoNote trends={trends} />}
      className="md:col-span-2"
    >
      <dl className="mb-3 flex flex-wrap gap-x-8 gap-y-2">
        {(["created", "resolved"] as const).map((key) => (
          <div key={key} className="space-y-0.5">
            <dt className="flex items-center gap-1.5 text-[13px] text-muted-foreground">
              <span aria-hidden className="size-2.5 rounded-[3px]" style={{ background: trendConfig[key].color }} />
              {trendConfig[key].label}
            </dt>
            <dd className="text-2xl leading-7 font-bold tracking-[-0.02em] tabular-nums">{key === "created" ? created : resolved}</dd>
          </div>
        ))}
      </dl>
      {created === 0 && resolved === 0 ? (
        <ChartEmpty>No incidents were created or resolved in the last {range} days.</ChartEmpty>
      ) : (
        <ChartContainer
          config={trendConfig}
          role="img"
          aria-label={`${plural(created, "incident")} created and ${resolved} resolved in the last ${range} days.`}
          className="aspect-auto h-64 w-full"
        >
          <BarChart data={data} margin={{ top: 8, right: 0, left: 0, bottom: 0 }} barGap={2} barCategoryGap="24%">
            <CartesianGrid vertical={false} stroke="var(--border)" />
            <XAxis dataKey="date" tickLine={false} axisLine={false} tickMargin={10} minTickGap={28} tickFormatter={shortDay} tick={axisTick} />
            <YAxis allowDecimals={false} tickLine={false} axisLine={false} width={28} tickMargin={6} tick={axisTick} />
            <ChartTooltip
              cursor={{ fill: "var(--muted)", opacity: 0.8 }}
              content={
                <ChartTooltipContent
                  indicator="dot"
                  labelFormatter={(_, payload) => {
                    const date = (payload?.[0]?.payload as { date?: string } | undefined)?.date;
                    return date ? longDay(date) : null;
                  }}
                />
              }
            />
            <Bar dataKey="created" fill="var(--color-created)" radius={[3, 3, 0, 0]} maxBarSize={18} isAnimationActive={!reduce} />
            <Bar dataKey="resolved" fill="var(--color-resolved)" radius={[3, 3, 0, 0]} maxBarSize={18} isAnimationActive={!reduce} />
          </BarChart>
        </ChartContainer>
      )}
    </Widget>
  );
}

const SEVERITY_ORDER: Severity[] = ["Critical", "High", "Medium", "Low"];

const severityConfig = {
  // The same scale as the severity labels in lists: red for critical down to green for low.
  Critical: { label: "Critical", color: "var(--destructive)" },
  High: { label: "High", color: "color-mix(in oklch, var(--destructive), var(--warning))" },
  Medium: { label: "Medium", color: "var(--warning)" },
  Low: { label: "Low", color: "var(--primary)" },
} satisfies ChartConfig;

/** Unresolved incidents split by severity: one bar for the proportion, a list with the exact counts for reading. */
export function SeverityBreakdown({ trends }: { trends: DashboardTrends }) {
  const counts = new Map(trends.unresolvedBySeverity.map((s) => [s.severity, s.count]));
  const rows = SEVERITY_ORDER.map((s) => ({ severity: s, count: counts.get(s) ?? 0 }));
  const total = rows.reduce((n, r) => n + r.count, 0);

  return (
    <Widget title="Unresolved by severity" description="Open and investigating incidents" badge={<DemoNote trends={trends} />}>
      {total === 0 ? (
        <ChartEmpty>Nothing is unresolved.</ChartEmpty>
      ) : (
        <div className="flex h-full flex-col gap-4">
          <p className="flex items-baseline gap-2">
            <span className="text-[44px] leading-none font-bold tracking-[-0.04em] tabular-nums">{total}</span>
            <span className="text-muted-foreground">unresolved</span>
          </p>
          <div
            role="img"
            aria-label={`${total} unresolved: ${rows.map((r) => `${r.count} ${r.severity.toLowerCase()}`).join(", ")}.`}
            className="flex h-2.5 gap-0.5 overflow-hidden rounded-full"
          >
            {rows.filter((r) => r.count > 0).map((r) => (
              <span key={r.severity} style={{ flexGrow: r.count, background: severityConfig[r.severity].color }} />
            ))}
          </div>
          <ul className="mt-1 divide-y divide-border/70">
            {rows.map((r) => (
              <li key={r.severity} className="flex h-10 items-center gap-2.5">
                <span aria-hidden className="size-2.5 shrink-0 rounded-[3px]" style={{ background: severityConfig[r.severity].color }} />
                <span className="flex-1">{r.severity}</span>
                <span className="figures w-8 text-right font-medium">{r.count}</span>
                <span className="figures w-10 text-right text-muted-foreground">{Math.round((r.count / total) * 100)}%</span>
              </li>
            ))}
          </ul>
        </div>
      )}
    </Widget>
  );
}

/** Projects with the most unresolved incidents, as a ranked bar list. Each row opens the project. */
export function ProjectBreakdown({ trends }: { trends: DashboardTrends }) {
  const items = trends.unresolvedByProject;
  const max = Math.max(1, ...items.map((p) => p.count));

  return (
    <Widget title="Unresolved by project" description="Projects with the most open work" badge={<DemoNote trends={trends} />}>
      {items.length === 0 ? (
        <ChartEmpty>No project has unresolved incidents.</ChartEmpty>
      ) : (
        <ol className="-my-1 space-y-1.5">
          {items.map((p) => (
            <li key={p.projectId}>
              <Link
                href={`/projects/${p.projectId}`}
                className="group -mx-1.5 block space-y-1.5 rounded-md px-1.5 py-1 outline-none transition-colors hover:bg-accent/60 focus-visible:ring-2 focus-visible:ring-ring/50"
              >
                <span className="flex items-baseline justify-between gap-3">
                  <span className="truncate">{p.name}</span>
                  <span className="figures shrink-0 font-medium">{p.count}</span>
                </span>
                {/* Length encodes the count relative to the busiest project; the number above is the value. */}
                <span aria-hidden className="block h-1.5 rounded-full bg-chart-1" style={{ width: `${Math.max(2, (p.count / max) * 100)}%` }} />
              </Link>
            </li>
          ))}
        </ol>
      )}
    </Widget>
  );
}