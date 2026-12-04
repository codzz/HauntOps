"use client";

import Link from "next/link";
import { useMemo, useState } from "react";
import { IncidentRow } from "@/components/incident-row";
import { NativeSelect } from "@/components/native-select";
import { EmptyBlock, ErrorBlock, LoadingBlock } from "@/components/states";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import type { IncidentList, Project, Service } from "@/lib/types";
import { useApi } from "@/lib/use-api";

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

  return (
    <div className="space-y-6">
      <div className="flex items-center justify-between">
        <h1 className="text-2xl font-semibold tracking-tight">Incidents</h1>
        <Link href="/incidents/new">
          <Button>Create incident</Button>
        </Link>
      </div>

      <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-5" role="search">
        <Input aria-label="Search incidents" placeholder="Search title or description" value={q} onChange={(e) => setQ(e.target.value)} />
        <NativeSelect aria-label="Filter by project" value={projectId} onChange={(e) => { setProjectId(e.target.value); setServiceId(""); }}>
          <option value="">All projects</option>
          {projects.data?.map((p) => (
            <option key={p.id} value={p.id}>{p.name}</option>
          ))}
        </NativeSelect>
        {projectId && services.data && services.data.length > 0 && (
          <NativeSelect aria-label="Filter by service" value={serviceId} onChange={(e) => setServiceId(e.target.value)}>
            <option value="">All services</option>
            {services.data.map((s) => (
              <option key={s.id} value={s.id}>{s.name}</option>
            ))}
          </NativeSelect>
        )}
        <NativeSelect aria-label="Filter by status" value={status} onChange={(e) => setStatus(e.target.value)}>
          <option value="">Any status</option>
          <option>Open</option>
          <option>Investigating</option>
          <option>Resolved</option>
        </NativeSelect>
        <NativeSelect aria-label="Filter by severity" value={severity} onChange={(e) => setSeverity(e.target.value)}>
          <option value="">Any severity</option>
          <option>Critical</option>
          <option>High</option>
          <option>Medium</option>
          <option>Low</option>
        </NativeSelect>
      </div>

      {loading && <LoadingBlock />}
      {error && <ErrorBlock message={error} onRetry={reload} />}
      {data && data.items.length === 0 && (
        filtered ? (
          <EmptyBlock title="No incidents match these filters" description="Clear a filter or change the search text." />
        ) : (
          <EmptyBlock title="No incidents yet" description="Submit an incident manually to start an investigation." actionHref="/incidents/new" actionLabel="Create incident" />
        )
      )}
      {data && data.items.length > 0 && (
        <>
          <p className="text-sm text-muted-foreground">{data.total} incident{data.total === 1 ? "" : "s"}</p>
          <ul className="divide-y overflow-hidden rounded-lg border">{data.items.map((i) => <IncidentRow key={i.id} incident={i} />)}</ul>
        </>
      )}
    </div>
  );
}
