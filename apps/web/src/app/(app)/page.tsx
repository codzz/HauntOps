"use client";

import {
  AgentActivity,
  Greeting,
  HomeSkeleton,
  IncidentList,
  ManageWidgets,
  NeedsAttention,
  QuickLinks,
  RecentIncidents,
  StartInvestigation,
  Widget,
  WIDGETS,
  type WidgetId,
} from "@/components/home-widgets";
import { EmptyBlock, ErrorBlock } from "@/components/states";
import { Button } from "@/components/ui/button";
import type { Approval, Dashboard, User } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { useHiddenWidgets } from "@/lib/use-hidden-widgets";

export default function OverviewPage() {
  const dashboard = useApi<Dashboard>("/dashboard");
  const me = useApi<User>("/auth/me");
  const approvals = useApi<Approval[]>("/approvals?status=Pending");
  const { hidden, setVisible, showAll } = useHiddenWidgets();

  const data = dashboard.data;
  const firstName = me.data?.displayName.trim().split(/\s+/)[0] ?? null;
  const pending = approvals.data ? approvals.data.length : null;
  const show = (id: WidgetId) => !hidden.has(id);
  const hasProjects = !!data && data.projects > 0;

  return (
    <div className="mx-auto max-w-[760px] space-y-10 pb-12">
      {/* The greeting is not a heading, so the page keeps one named h1 for navigation. */}
      <h1 className="sr-only">Overview</h1>

      <div className="flex h-7 justify-end md:-mb-4">
        {hasProjects && <ManageWidgets hidden={hidden} onToggle={setVisible} onShowAll={showAll} />}
      </div>

      <Greeting name={firstName} />

      {dashboard.loading && !data && <HomeSkeleton />}
      {dashboard.error && <ErrorBlock message={dashboard.error} onRetry={dashboard.reload} />}

      {data && data.projects === 0 && (
        <EmptyBlock
          title="Start with a project"
          description="A project is where incidents, logs and a repository come together. A repository and a manually entered incident are enough to investigate."
          actionHref="/projects/new"
          actionLabel="Create a project"
        />
      )}

      {hasProjects && WIDGETS.every((w) => hidden.has(w.id)) && (
        <div className="rounded-lg border border-dashed px-6 py-10 text-center">
          <p className="font-medium">All widgets are hidden</p>
          <p className="mt-1 text-muted-foreground">Choose what this page shows.</p>
          <Button variant="outline" className="mt-4" onClick={showAll}>
            Show all widgets
          </Button>
        </div>
      )}

      {hasProjects && (
        <>
          {show("start") && (
            <Widget title="Start an investigation">
              <StartInvestigation />
            </Widget>
          )}
          {show("attention") && (
            <Widget title="Needs attention">
              <NeedsAttention open={data.open} investigating={data.investigating} criticalOrHigh={data.criticalOrHigh} pendingApprovals={pending} />
            </Widget>
          )}
          {show("links") && (
            <Widget title="Quick links">
              <QuickLinks projects={data.projects} pendingApprovals={pending} />
            </Widget>
          )}
          {show("recent") && <RecentIncidents incidents={data.recentIncidents} />}
          {show("resolved") && (
            <Widget title="Recently resolved">
              <IncidentList incidents={data.recentlyResolved} empty="No resolved incidents yet." />
            </Widget>
          )}
          {show("activity") && (
            <Widget title="Agent activity">
              <AgentActivity events={data.recentEvents} />
            </Widget>
          )}
        </>
      )}
    </div>
  );
}
