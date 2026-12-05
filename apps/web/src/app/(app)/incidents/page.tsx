"use client";

import Link from "next/link";
import { useMemo, useState } from "react";
import { FunnelX, Plus, Search, Siren } from "lucide-react";
import { IncidentRow } from "@/components/incident-row";
import { SeverityLabel, StatusLabel } from "@/components/badges";
import { Page } from "@/components/page";
import { EmptyBlock, ErrorBlock, LoadingBlock } from "@/components/states";
import { Button, buttonVariants } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import type { IncidentList, IncidentStatus, Project, Service, Severity } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const statusItems: { value: IncidentStatus | null; label: string }[] = [
  { value: null, label: "Any status" },
  ...(["Open", "Investigating", "Resolved"] as const).map((s) => ({ value: s, label: s })),
];
const severityItems: { value: Severity | null; label: string }[] = [
  { value: null, label: "Any severity" },
  ...(["Critical", "High", "Medium", "Low"] as const).map((s) => ({ value: s, label: s })),
];

export default function IncidentsPage() {
  const [q, setQ] = useState("");
  const [status, setStatus] = useState("");
  const [severity, setSeverity] = useState("");
  const [projectId, setProjectId] = useState("");
  const [serviceId, setServiceId] = useState("");
  const services = useApi<Service[]>(projectId ? `/projects/${projectId}/services` : null);

  const projects = useApi<Project[]>("/projects");
  const path = useMemo(() => {
    const params = new URLSearchParams();
    if (q.trim()) params.set("q", q.trim());
    if (status) params.set("status", status);
    if (severity) params.set("severity", severity);
    if (projectId) params.set("projectId", projectId);
    if (projectId && serviceId) params.set("serviceId", serviceId);
    const qs = params.toString();
    return `/incidents${qs ? `?${qs}` : ""}`;
  }, [q, status, severity, projectId, serviceId]);
  const { data, error, loading, reload } = useApi<IncidentList>(path);
  const filtered = q.trim() || status || severity || projectId || serviceId;
  const projectItems = [{ value: null as string | null, label: "All projects" }, ...(projects.data ?? []).map((p) => ({ value: p.id as string | null, label: p.name }))];
  const serviceItems = [{ value: null as string | null, label: "All services" }, ...(services.data ?? []).map((s) => ({ value: s.id as string | null, label: s.name }))];

  function clear() {
    setQ(""); setStatus(""); setSeverity(""); setProjectId(""); setServiceId("");
  }

  return (
    <Page
      crumbs={[{ label: "Incidents", icon: Siren }]}
      extra={data && <span className="ml-1 rounded bg-secondary px-1.5 text-xs font-medium text-muted-foreground tabular-nums">{data.total}</span>}
      actions={
        <Link href="/incidents/new" data-slot="button" className={buttonVariants({ className: "px-3" })}>
          <Plus aria-hidden data-icon="inline-start" strokeWidth={1.75} />
          Create incident
        </Link>
      }
    >
      <div className="space-y-4">
        {/* Filter toolbar: every control is 32px high so the row reads as one line. */}
        <div role="search" className="flex flex-wrap items-center gap-2">
          <label className="relative w-full sm:w-64">
            <span className="sr-only">Search incidents</span>
            <Search aria-hidden className="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-muted-foreground" />
            <Input aria-label="Search incidents" placeholder="Search title or description" value={q} onChange={(e) => setQ(e.target.value)} className="pl-8" />
          </label>
          <Select items={projectItems} value={projectId || null} onValueChange={(v) => { setProjectId(v ?? ""); setServiceId(""); }}>
            <SelectTrigger aria-label="Filter by project" className="w-auto max-w-56">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {projectItems.map((i) => <SelectItem key={i.value ?? "all"} value={i.value}>{i.label}</SelectItem>)}
            </SelectContent>
          </Select>
          {projectId && services.data && services.data.length > 0 && (
            <Select items={serviceItems} value={serviceId || null} onValueChange={(v) => setServiceId(v ?? "")}>
              <SelectTrigger aria-label="Filter by service" className="w-auto">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {serviceItems.map((i) => <SelectItem key={i.value ?? "all"} value={i.value}>{i.label}</SelectItem>)}
              </SelectContent>
            </Select>
          )}
          <Select items={statusItems} value={status || null} onValueChange={(v) => setStatus(v ?? "")}>
            <SelectTrigger aria-label="Filter by status" className="w-auto min-w-32">
              <SelectValue>{(v: IncidentStatus | null) => (v ? <StatusLabel status={v} /> : "Any status")}</SelectValue>
            </SelectTrigger>
            <SelectContent>
              {statusItems.map((i) => (
                <SelectItem key={i.value ?? "any"} value={i.value}>
                  {i.value ? <StatusLabel status={i.value} /> : i.label}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
          <Select items={severityItems} value={severity || null} onValueChange={(v) => setSeverity(v ?? "")}>
            <SelectTrigger aria-label="Filter by severity" className="w-auto min-w-32">
              <SelectValue>{(v: Severity | null) => (v ? <SeverityLabel severity={v} /> : "Any severity")}</SelectValue>
            </SelectTrigger>
            <SelectContent>
              {severityItems.map((i) => (
                <SelectItem key={i.value ?? "any"} value={i.value}>
                  {i.value ? <SeverityLabel severity={i.value} /> : i.label}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
          {filtered && (
            <Button variant="ghost" onClick={clear} className="text-muted-foreground">
              <FunnelX aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              Clear filters
            </Button>
          )}
        </div>

        {loading && !data && <LoadingBlock rows={6} />}
        {error && <ErrorBlock message={error} onRetry={reload} />}
        {data && data.items.length === 0 && (
          filtered ? (
            <EmptyBlock title="No incidents match these filters" description="Clear a filter or change the search text." />
          ) : (
            <EmptyBlock title="No incidents yet" description="Submit an incident manually to start an investigation." actionHref="/incidents/new" actionLabel="Create incident" actionIcon={Plus} />
          )
        )}
        {data && data.items.length > 0 && (
          <div className="overflow-hidden rounded-lg border bg-card">
            <div className="flex h-10 items-center justify-between border-b bg-muted/60 px-4 text-xs font-medium text-muted-foreground">
              <span>{data.total} incident{data.total === 1 ? "" : "s"}{data.items.length < data.total ? `, latest ${data.items.length} shown` : ""}</span>
              <span className="hidden sm:inline">Severity and status</span>
            </div>
            <ul className="divide-y">{data.items.map((i) => <IncidentRow key={i.id} incident={i} />)}</ul>
          </div>
        )}
      </div>
    </Page>
  );
}
