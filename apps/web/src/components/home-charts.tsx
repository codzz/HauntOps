"use client";

import Link from "next/link";
import { useState } from "react";
import { Bar, BarChart, CartesianGrid, Label, Pie, PieChart, XAxis, YAxis } from "recharts";
import { OriginBadge } from "@/components/badges";
import { Widget } from "@/components/home-widgets";
import { ChartContainer, ChartTooltip, ChartTooltipContent, type ChartConfig } from "@/components/ui/chart";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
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

const RANGES = [7, 14, 30] as const;

const trendConfig = {
  created: { label: "Created", color: "var(--chart-1)" },
  resolved: { label: "Resolved", color: "var(--chart-2)" },
} satisfies ChartConfig;

/** Incidents created and resolved per day. Totals double as the legend. */
export function IncidentTrend({ trends }: { trends: DashboardTrends }) {
  const [range, setRange] = useState<number>(14);
  const reduce = useReducedMotion();
  const data = trends.daily.slice(-Math.min(range, trends.days));
  const created = data.reduce((n, d) => n + d.created, 0);
  const resolved = data.reduce((n, d) => n + d.resolved, 0);

  return (
    <Widget
      title="Incident activity"
      description={`Created and resolved per day, last ${range} days (UTC)`}
      badge={<DemoNote trends={trends} />}
      action={
        <ToggleGroup
          aria-label="Time range"
          variant="outline"
          size="sm"
          spacing={0}
          value={[String(range)]}
          onValueChange={(v: string[]) => v[0] && setRange(Number(v[0]))}
        >
          {RANGES.map((r) => (
            <ToggleGroupItem key={r} value={String(r)} aria-label={`Last ${r} days`} className="px-2.5 tabular-nums">
              {r}d
            </ToggleGroupItem>
          ))}
        </ToggleGroup>
      }
    >
      <dl className="mb-2 flex gap-8">
        {(["created", "resolved"] as const).map((key) => (
          <div key={key} className="space-y-1">
            <dt className="flex items-center gap-1.5 text-xs text-muted-foreground">
              <span aria-hidden className="size-2 rounded-[2px]" style={{ background: trendConfig[key].color }} />
              {trendConfig[key].label}
            </dt>
            <dd className="text-2xl leading-none font-semibold tracking-tight tabular-nums">{key === "created" ? created : resolved}</dd>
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
          className="aspect-auto h-60 w-full"
        >
          <BarChart data={data} margin={{ top: 8, right: 4, left: 0, bottom: 0 }} barGap={2} barCategoryGap="22%">
            <CartesianGrid vertical={false} strokeDasharray="3 4" />
            <XAxis dataKey="date" tickLine={false} axisLine={false} tickMargin={10} minTickGap={28} tickFormatter={shortDay} />
            <YAxis allowDecimals={false} tickLine={false} axisLine={false} width={28} tickMargin={4} />
            <ChartTooltip
              cursor={{ fill: "var(--muted)", opacity: 0.6 }}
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
            <Bar dataKey="created" fill="var(--color-created)" radius={[3, 3, 0, 0]} maxBarSize={14} isAnimationActive={!reduce} />
            <Bar dataKey="resolved" fill="var(--color-resolved)" radius={[3, 3, 0, 0]} maxBarSize={14} isAnimationActive={!reduce} />
          </BarChart>
        </ChartContainer>
      )}
    </Widget>
  );
}

const SEVERITY_ORDER: Severity[] = ["Critical", "High", "Medium", "Low"];

const severityConfig = {
  Critical: { label: "Critical", color: "var(--chart-4)" },
  High: { label: "High", color: "var(--chart-3)" },
  Medium: { label: "Medium", color: "var(--chart-1)" },
  Low: { label: "Low", color: "var(--chart-5)" },
} satisfies ChartConfig;

/** Unresolved incidents split by severity: a donut for shape, a legend with exact counts for reading. */
export function SeverityBreakdown({ trends }: { trends: DashboardTrends }) {
  const reduce = useReducedMotion();
  const counts = new Map(trends.unresolvedBySeverity.map((s) => [s.severity, s.count]));
  const rows = SEVERITY_ORDER.map((s) => ({ severity: s, count: counts.get(s) ?? 0, fill: `var(--color-${s})` }));
  const total = rows.reduce((n, r) => n + r.count, 0);

  return (
    <Widget title="Unresolved by severity" description="Open and investigating incidents" badge={<DemoNote trends={trends} />}>
      {total === 0 ? (
        <ChartEmpty>Nothing is unresolved.</ChartEmpty>
      ) : (
        <div className="flex flex-wrap items-center justify-center gap-x-6 gap-y-3">
          <ChartContainer
            config={severityConfig}
            role="img"
            aria-label={`${total} unresolved: ${rows.map((r) => `${r.count} ${r.severity.toLowerCase()}`).join(", ")}.`}
            className="aspect-square w-36"
          >
            <PieChart>
              <ChartTooltip cursor={false} content={<ChartTooltipContent hideLabel nameKey="severity" />} />
              <Pie
                data={rows.filter((r) => r.count > 0)}
                dataKey="count"
                nameKey="severity"
                innerRadius={46}
                outerRadius={68}
                paddingAngle={2}
                cornerRadius={3}
                strokeWidth={0}
                isAnimationActive={!reduce}
              >
                <Label
                  content={({ viewBox }) => {
                    if (!viewBox || !("cx" in viewBox) || viewBox.cx === undefined || viewBox.cy === undefined) return null;
                    return (
                      <text x={viewBox.cx} y={viewBox.cy} textAnchor="middle" dominantBaseline="middle">
                        <tspan x={viewBox.cx} y={viewBox.cy - 6} className="fill-foreground text-2xl font-semibold tabular-nums">
                          {total}
                        </tspan>
                        <tspan x={viewBox.cx} y={viewBox.cy + 14} className="fill-muted-foreground text-[11px]">
                          unresolved
                        </tspan>
                      </text>
                    );
                  }}
                />
              </Pie>
            </PieChart>
          </ChartContainer>
          <ul className="min-w-40 flex-1 space-y-2">
            {rows.map((r) => (
              <li key={r.severity} className="flex items-center gap-2">
                <span aria-hidden className="size-2.5 shrink-0 rounded-[3px]" style={{ background: severityConfig[r.severity].color }} />
                <span className="flex-1">{r.severity}</span>
                <span className="w-8 text-right font-medium tabular-nums">{r.count}</span>
                <span className="w-9 text-right text-xs text-muted-foreground tabular-nums">{Math.round((r.count / total) * 100)}%</span>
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
    <Widget title="Unresolved by project" description={items.length > 0 ? `Top ${items.length}` : undefined} badge={<DemoNote trends={trends} />}>
      {items.length === 0 ? (
        <ChartEmpty>No project has unresolved incidents.</ChartEmpty>
      ) : (
        <ol className="space-y-2">
          {items.map((p) => (
            <li key={p.projectId}>
              <Link
                href={`/projects/${p.projectId}`}
                className="group -mx-1.5 block space-y-1.5 rounded-md px-1.5 py-1 outline-none transition-colors hover:bg-accent/60 focus-visible:ring-2 focus-visible:ring-ring/50"
              >
                <span className="flex items-baseline justify-between gap-3">
                  <span className="truncate">{p.name}</span>
                  <span className="shrink-0 font-medium tabular-nums">{p.count}</span>
                </span>
                {/* Length encodes the count relative to the busiest project; the number above is the value. */}
                <span aria-hidden className="block h-1.5 rounded-full bg-primary" style={{ width: `${Math.max(2, (p.count / max) * 100)}%` }} />
              </Link>
            </li>
          ))}
        </ol>
      )}
    </Widget>
  );
}