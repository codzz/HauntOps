"use client";

import { useState } from "react";
import { Eye, Plus } from "lucide-react";
import { FeedbackNote } from "@/components/feedback-note";
import { IncidentTrend, ProjectBreakdown, RANGES, SeverityBreakdown, type Range } from "@/components/home-charts";
import { Page } from "@/components/page";
import { SegmentedControl } from "@/components/segmented";
import {
  AgentActivity,
  CreateIncidentAction,
  HomeSkeleton,
  IncidentList,
  InvestigatorAccuracy,
  ManageWidgets,
  NeedsAttention,
  overviewColumns,
  RecentIncidents,
  Widget,
  WIDGETS,
  type WidgetId,
} from "@/components/home-widgets";
import { EmptyBlock, ErrorBlock } from "@/components/states";
import { Button } from "@/components/ui/button";
import type { Accuracy, Approval, Dashboard } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { useHiddenWidgets } from "@/lib/use-hidden-widgets";

const rangeOptions = RANGES.map((r) => ({ value: String(r) as `${Range}`, label: `${r}D`, ariaLabel: `Last ${r} days` }));

/** A board section: a 20px heading with an optional control, then its cards. Renders nothing when every card is hidden. */
function BoardSection({ title, action, children }: { title: string; action?: React.ReactNode; children: React.ReactNode[] }) {
  const cards = children.filter(Boolean);
  if (cards.length === 0) return null;
  return (
    <section aria-label={title} className="space-y-4">
      <div className="flex flex-wrap items-end justify-between gap-3">
        <h2 className="text-xl leading-7 font-bold tracking-[-0.015em]">{title}</h2>
        {action}
      </div>
      <div className={overviewColumns}>{cards}</div>
    </section>
  );
}

export default function OverviewPage() {
  const dashboard = useApi<Dashboard>("/dashboard");
  const approvals = useApi<Approval[]>("/approvals?status=Pending");
  const accuracy = useApi<Accuracy>("/insights/accuracy");
  const { hidden, setVisible, showAll } = useHiddenWidgets();
  const [range, setRange] = useState<Range>(14);

  const data = dashboard.data;
  const pending = approvals.data ? approvals.data.length : null;
  const show = (id: WidgetId) => !hidden.has(id);
  const hasProjects = !!data && data.projects > 0;
  const trends = data?.trends;
  const allHidden = WIDGETS.every((w) => hidden.has(w.id));

  return (
    <Page
      crumbs={[{ label: "Overview" }]}
      description={hasProjects
        ? `What is open, what the investigator is doing and what waits for a decision, across ${data.projects} project${data.projects === 1 ? "" : "s"}.`
        : undefined}
      actions={hasProjects && (
        <>
          <ManageWidgets hidden={hidden} onToggle={setVisible} onShowAll={showAll} />
          <CreateIncidentAction />
        </>
      )}
      width="wide"
    >
      <div className="space-y-10">
        {dashboard.loading && !data && <HomeSkeleton />}
        {dashboard.error && <ErrorBlock message={dashboard.error} onRetry={dashboard.reload} />}

        {data && data.projects === 0 && (
          <EmptyBlock
            title="Start with a project"
            description="A project is where incidents, logs and a repository come together. A repository and a manually entered incident are enough to investigate."
            actionHref="/projects/new"
            actionLabel="Create a project"
            actionIcon={Plus}
          />
        )}

        {hasProjects && allHidden && (
          <div className="rounded-card border border-dashed py-12 text-center">
            <p className="font-semibold">All widgets are hidden</p>
            <p className="mt-1 text-muted-foreground">Choose what this page shows.</p>
            <Button variant="outline" className="mt-4" onClick={showAll}>
              <Eye aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              Show all widgets
            </Button>
          </div>
        )}

        {hasProjects && trends && (
          <>
            {show("attention") && (
              <NeedsAttention
                open={data.open}
                investigating={data.investigating}
                criticalOrHigh={data.criticalOrHigh}
                pendingApprovals={pending}
                projects={data.projects}
              />
            )}

            <BoardSection
              title="Trends"
              action={show("trend") && (
                <SegmentedControl label="Time range" options={rangeOptions} value={`${range}`} onChange={(v) => setRange(Number(v) as Range)} />
              )}
            >
              {[
                show("trend") && <IncidentTrend key="trend" trends={trends} range={range} />,
                show("severity") && <SeverityBreakdown key="severity" trends={trends} />,
                show("projects") && <ProjectBreakdown key="projects" trends={trends} />,
                show("accuracy") && (
                  <InvestigatorAccuracy
                    key="accuracy"
                    accuracy={accuracy.error ? null : accuracy.data ?? { judged: 0, topHypothesisConfirmed: 0, confirmedInTopThree: 0, noneConfirmed: 0 }}
                  />
                ),
                show("activity") && (
                  <Widget key="activity" title="Agent activity" description="Latest investigation steps" kind="list" flush>
                    <AgentActivity events={data.recentEvents} />
                  </Widget>
                ),
              ]}
            </BoardSection>

            <BoardSection title="Incidents">
              {[
                show("recent") && (
                  <div key="recent" className="min-w-0 md:col-span-2">
                    <RecentIncidents incidents={data.recentIncidents} />
                  </div>
                ),
                show("resolved") && (
                  <Widget key="resolved" title="Recently resolved" description="Closed with a resolution note" kind="list" flush>
                    <IncidentList incidents={data.recentlyResolved} empty="No resolved incidents yet." compact />
                  </Widget>
                ),
              ]}
            </BoardSection>
          </>
        )}

        {/* Last, and only once the page has settled, so it never shows above incidents or moves while they load. */}
        {(data || dashboard.error) && <FeedbackNote />}
      </div>
    </Page>
  );
}
