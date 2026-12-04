"use client";

import Link from "next/link";
import { Plus } from "lucide-react";
import {
  AgentActivity,
  Greeting,
  HomeSkeleton,
  IncidentList,
  ManageWidgets,
  NeedsAttention,
  QuickLinks,
  RecentIncidents,
  summarize,
  Widget,
  WIDGETS,
  type WidgetId,
} from "@/components/home-widgets";
import { EmptyBlock, ErrorBlock } from "@/components/states";
import { Button, buttonVariants } from "@/components/ui/button";
import type { Approval, Dashboard, User } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { useHiddenWidgets } from "@/lib/use-hidden-widgets";
import { cn } from "@/lib/utils";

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

  const main = show("recent") || show("resolved");
  const rail = show("activity") || show("links");

  return (
    <div className="mx-auto max-w-6xl space-y-12 pb-16 md:pt-6">
      {/* The visible greeting is not a heading, so the page keeps one named h1 for navigation. */}
      <h1 className="sr-only">Overview</h1>

      <Greeting
        name={firstName}
        summary={hasProjects ? summarize(data.open, data.investigating, pending) : null}
        actions={
          <>
            {hasProjects && <ManageWidgets hidden={hidden} onToggle={setVisible} onShowAll={showAll} />}
            <Link href="/incidents/new" className={buttonVariants({ size: "lg", className: "px-3.5" })}>
              <Plus aria-hidden data-icon="inline-start" />
              Create incident
            </Link>
          </>
        }
      />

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
        <div className="border-y py-12 text-center">
          <p className="font-medium">All widgets are hidden</p>
          <p className="mt-1 text-sm text-muted-foreground">Choose what this page shows.</p>
          <Button variant="outline" className="mt-4" onClick={showAll}>
            Show all widgets
          </Button>
        </div>
      )}

      {hasProjects && (
        <>
          {show("attention") && (
            <NeedsAttention open={data.open} investigating={data.investigating} criticalOrHigh={data.criticalOrHigh} pendingApprovals={pending} />
          )}

          {(main || rail) && (
            <div className="grid grid-cols-1 gap-x-16 gap-y-12 lg:grid-cols-12">
              {main && (
                <div className={cn("space-y-12", rail ? "lg:col-span-8" : "lg:col-span-12")}>
                  {show("recent") && <RecentIncidents incidents={data.recentIncidents} />}
                  {show("resolved") && (
                    <Widget title="Recently resolved">
                      <IncidentList incidents={data.recentlyResolved} empty="No resolved incidents yet." />
                    </Widget>
                  )}
                </div>
              )}
              {rail && (
                <aside aria-label="Activity and shortcuts" className={cn("space-y-12", main ? "lg:col-span-4" : "lg:col-span-12")}>
                  {show("activity") && (
                    <Widget title="Agent activity">
                      <AgentActivity events={data.recentEvents} />
                    </Widget>
                  )}
                  {show("links") && (
                    <Widget title="Quick links">
                      <QuickLinks projects={data.projects} pendingApprovals={pending} />
                    </Widget>
                  )}
                </aside>
              )}
            </div>
          )}
        </>
      )}
    </div>
  );
}
