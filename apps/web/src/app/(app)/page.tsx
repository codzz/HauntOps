"use client";

import Link from "next/link";
import { OriginBadge } from "@/components/badges";
import { IncidentRow } from "@/components/incident-row";
import { EmptyBlock, ErrorBlock, LoadingBlock } from "@/components/states";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { eventLabel } from "@/lib/event-labels";
import type { Dashboard } from "@/lib/types";
import { useApi } from "@/lib/use-api";

function Stat({ label, value }: { label: string; value: number }) {
  return (
    <Card>
      <CardHeader>
        <CardTitle className="text-sm font-medium text-muted-foreground">{label}</CardTitle>
      </CardHeader>
      <CardContent>
        <p className="text-3xl font-semibold">{value}</p>
      </CardContent>
    </Card>
  );
}

export default function OverviewPage() {
  const { data, error, loading, reload } = useApi<Dashboard>("/dashboard");

  return (
    <div className="space-y-8">
      <div className="flex items-center justify-between">
        <h1 className="text-2xl font-semibold tracking-tight">Overview</h1>
        <Link href="/incidents/new">
          <Button>Create incident</Button>
        </Link>
      </div>

      {loading && <LoadingBlock />}
      {error && <ErrorBlock message={error} onRetry={reload} />}

      {data && data.projects === 0 && (
        <EmptyBlock
          title="Welcome to HauntOps"
          description="Create your first project, then submit an incident. A repository and a manually entered incident are enough to start."
          actionHref="/projects/new"
          actionLabel="Create a project"
        />
      )}

      {data && data.projects > 0 && (
        <>
          <section aria-label="Incident counts" className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
            <Stat label="Open incidents" value={data.open} />
            <Stat label="Investigating" value={data.investigating} />
            <Stat label="High or critical (unresolved)" value={data.criticalOrHigh} />
            <Stat label="Projects" value={data.projects} />
          </section>

          <section className="space-y-3">
            <h2 className="text-lg font-medium">Recent incidents</h2>
            {data.recentIncidents.length === 0 ? (
              <EmptyBlock title="No incidents yet" description="Submit an incident to see it here." actionHref="/incidents/new" actionLabel="Create incident" />
            ) : (
              <ul className="space-y-2">{data.recentIncidents.map((i) => <IncidentRow key={i.id} incident={i} />)}</ul>
            )}
          </section>

          <section aria-label="Recently resolved" className="space-y-3">
            <h2 className="text-lg font-medium">Recently resolved</h2>
            {data.recentlyResolved.length === 0 ? (
              <p className="text-sm text-muted-foreground">No resolved incidents yet.</p>
            ) : (
              <ul className="space-y-2">{data.recentlyResolved.map((i) => <IncidentRow key={i.id} incident={i} />)}</ul>
            )}
          </section>

          <section className="space-y-3">
            <h2 className="text-lg font-medium">Agent activity</h2>
            {data.recentEvents.length === 0 ? (
              <p className="rounded-lg border border-dashed p-4 text-sm text-muted-foreground">
                No investigations have run. Agent activity appears here only when real investigation events exist.
              </p>
            ) : (
              <ul className="divide-y rounded-lg border">
                {data.recentEvents.map((e) => (
                  <li key={e.id}>
                    <Link href={`/incidents/${e.incidentId}`} className="flex flex-wrap items-center justify-between gap-2 p-3 text-sm hover:bg-muted/50">
                      <span>
                        <span className="font-medium">{eventLabel({ type: e.type, payload: {} })}</span>
                        <span className="text-muted-foreground"> · {e.incidentTitle}</span>
                      </span>
                      <span className="flex items-center gap-2 text-xs text-muted-foreground">
                        <OriginBadge origin={e.origin} />
                        {new Date(e.createdAt).toLocaleString()}
                      </span>
                    </Link>
                  </li>
                ))}
              </ul>
            )}
          </section>
        </>
      )}
    </div>
  );
}
