"use client";

import { Eye, Plus } from "lucide-react";
import { IncidentTrend, ProjectBreakdown, SeverityBreakdown } from "@/components/home-charts";
import { Page } from "@/components/page";
import {
  AgentActivity,
  CreateIncidentAction,
  Greeting,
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
import type { Accuracy, Approval, Dashboard, User } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { useHiddenWidgets } from "@/lib/use-hidden-widgets";

export default function OverviewPage() {
  const dashboard = useApi<Dashboard>("/dashboard");
  const me = useApi<User>("/auth/me");
  const approvals = useApi<Approval[]>("/approvals?status=Pending");
  const accuracy = useApi<Accuracy>("/insights/accuracy");
  const { hidden, setVisible, showAll } = useHiddenWidgets();

  const data = dashboard.data;
  const firstName = me.data?.displayName.trim().split(/\s+/)[0] ?? null;
  const pending = approvals.data ? approvals.data.length : null;
  const show = (id: WidgetId) => !hidden.has(id);
  const hasProjects = !!data && data.projects > 0;
  const trends = data?.trends;
  const unresolved = trends ? trends.unresolvedBySeverity.reduce((n, s) => n + s.count, 0) : 0;
  const createdLastWeek = trends ? trends.daily.slice(-7).reduce((n, d) => n + d.created, 0) : 0;

  const wide = hasProjects && trends && [
    show("attention") && (
      <NeedsAttention
        key="attention"
        open={data.open}
        investigating={data.investigating}
        criticalOrHigh={data.criticalOrHigh}
        unresolved={unresolved}
        createdLastWeek={createdLastWeek}
        pendingApprovals={pending}
      />
    ),
    show("trend") && <IncidentTrend key="trend" trends={trends} />,
    show("recent") && <RecentIncidents key="recent" incidents={data.recentIncidents} />,
    show("resolved") && (
      <Widget key="resolved" title="Recently resolved">
        <IncidentList incidents={data.recentlyResolved} empty="No resolved incidents yet." />
      </Widget>
    ),
  ].filter(Boolean);
  const narrow = hasProjects && trends && [
    show("severity") && <SeverityBreakdown key="severity" trends={trends} />,
    show("projects") && <ProjectBreakdown key="projects" trends={trends} />,
    show("activity") && (
      <Widget key="activity" title="Agent activity" description="Latest persisted investigation events">
        <AgentActivity events={data.recentEvents} />
      </Widget>
    ),
    show("accuracy") && <InvestigatorAccuracy key="accuracy" accuracy={accuracy.error ? null : accuracy.data ?? { judged: 0, topHypothesisConfirmed: 0, confirmedInTopThree: 0, noneConfirmed: 0 }} />,
  ].filter(Boolean);

  return (
    <Page
      crumbs={[{ label: "Overview" }]}
      actions={hasProjects && (
        <>
          <ManageWidgets hidden={hidden} onToggle={setVisible} onShowAll={showAll} />
          <CreateIncidentAction />
        </>
      )}
      width="wide"
    >
      <div className="space-y-4">
        <div className="-mt-3 pb-1">
          <Greeting name={firstName} />
        </div>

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

        {hasProjects && WIDGETS.every((w) => hidden.has(w.id)) && (
          <div className="panel px-6 py-10 text-center">
            <p className="font-medium">All widgets are hidden</p>
            <p className="mt-1 text-muted-foreground">Choose what this page shows.</p>
            <Button variant="outline" className="mt-4" onClick={showAll}>
              <Eye aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              Show all widgets
            </Button>
          </div>
        )}

        {/* Two independent columns, so hiding a widget never leaves a hole in a grid row. */}
        {wide && narrow && (wide.length > 0 || narrow.length > 0) && (
          <div className={wide.length > 0 && narrow.length > 0 ? overviewColumns : undefined}>
            {wide.length > 0 && <div className="min-w-0 space-y-4">{wide}</div>}
            {narrow.length > 0 && (
              <div className={wide.length > 0 ? "grid min-w-0 gap-4 md:grid-cols-2 xl:grid-cols-1" : "grid min-w-0 gap-4 md:grid-cols-2 xl:grid-cols-3"}>
                {narrow}
              </div>
            )}
          </div>
        )}
      </div>
    </Page>
  );
}
