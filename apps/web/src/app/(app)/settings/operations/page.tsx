"use client";

import Link from "next/link";
import { useState } from "react";
import { RotateCcw, Settings } from "lucide-react";
import { Page } from "@/components/page";
import { EmptyBlock, ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { api } from "@/lib/api";
import type { InvestigationStatus, JobStatus, User } from "@/lib/types";
import { useApi } from "@/lib/use-api";

interface AdminJob {
  jobId: string;
  investigationId: string;
  incidentId: string;
  incidentTitle: string;
  projectId: string;
  projectName: string;
  status: JobStatus;
  investigationStatus: InvestigationStatus;
  attempts: number;
  maxAttempts: number;
  lastError: string | null;
  createdAt: string;
  updatedAt: string;
}

interface AdminJobs {
  counts: Record<JobStatus, number>;
  items: AdminJob[];
}

const statuses: JobStatus[] = ["DeadLettered", "Failed", "Running", "Queued", "Succeeded"];

export default function OperationsPage() {
  const me = useApi<User>("/auth/me");
  const [status, setStatus] = useState<JobStatus>("DeadLettered");
  const jobs = useApi<AdminJobs>(me.data?.isAdmin ? `/admin/jobs?status=${status}` : null);
  const [message, setMessage] = useState<{ kind: "ok" | "error"; text: string } | null>(null);
  const [busy, setBusy] = useState<string | null>(null);

  async function retry(job: AdminJob) {
    setBusy(job.jobId);
    setMessage(null);
    try {
      await api(`/admin/jobs/${job.jobId}/retry`, { method: "POST" });
      setMessage({ kind: "ok", text: `Retry queued for "${job.incidentTitle}".` });
      jobs.reload();
    } catch (e) {
      setMessage({ kind: "error", text: e instanceof Error ? e.message : "Retry failed." });
    } finally {
      setBusy(null);
    }
  }

  // Same text as the option and the trigger, including the count, for example "DeadLettered (3)".
  const statusItems = statuses.map((s) => ({ value: s, label: `${s}${jobs.data ? ` (${jobs.data.counts[s] ?? 0})` : ""}` }));

  const crumbs = [{ label: "Settings", href: "/settings", icon: Settings }, { label: "Operations" }];
  if (me.loading) return <Page crumbs={crumbs}><LoadingBlock /></Page>;
  if (me.data && !me.data.isAdmin) {
    return <Page crumbs={crumbs}><EmptyBlock title="Administrators only" description="The operations view is available to administrators." /></Page>;
  }

  return (
    <Page
      crumbs={crumbs}
      actions={
        <Select items={statusItems} value={status} onValueChange={(v) => { if (v) setStatus(v); }}>
          <SelectTrigger aria-label="Job status" className="w-48">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {statusItems.map((i) => <SelectItem key={i.value} value={i.value}>{i.label}</SelectItem>)}
          </SelectContent>
        </Select>
      }
    >
    <div className="space-y-6">
      <p className="max-w-[70ch] text-muted-foreground">
        Investigation jobs across all projects. A dead-lettered job used all its attempts. Retrying requeues the same job:
        stages that already finished are reused, and the retry is recorded on the incident timeline.
      </p>

      {message && (
        <Alert variant={message.kind === "error" ? "destructive" : "default"} role={message.kind === "error" ? "alert" : "status"}>
          <AlertDescription>{message.text}</AlertDescription>
        </Alert>
      )}
      {jobs.loading && !jobs.data && <LoadingBlock />}
      {jobs.error && <ErrorBlock message={jobs.error} onRetry={jobs.reload} />}
      {jobs.data && jobs.data.items.length === 0 && (
        <EmptyBlock title={`No ${status} jobs`} description="Nothing needs attention in this state." />
      )}
      {jobs.data && jobs.data.items.length > 0 && (
        <ul aria-label="Jobs" className="divide-y overflow-hidden rounded-lg border bg-card">
          {jobs.data.items.map((j) => (
            <li key={j.jobId} className="space-y-2 px-4 py-3">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <Link href={`/incidents/${j.incidentId}`} className="font-medium hover:underline">{j.incidentTitle}</Link>
                <span className="flex items-center gap-2">
                  <Badge variant="outline">{j.status}</Badge>
                  <span className="text-muted-foreground">attempts {j.attempts} of {j.maxAttempts}</span>
                </span>
              </div>
              <p className="text-muted-foreground">{j.projectName} · updated {new Date(j.updatedAt).toLocaleString()}</p>
              {j.lastError && <pre className="whitespace-pre-wrap break-words rounded bg-muted p-2 font-mono text-xs">{j.lastError}</pre>}
              {(j.status === "DeadLettered" || j.status === "Failed") && (
                <Button size="sm" disabled={busy === j.jobId} onClick={() => void retry(j)}>
                  <RotateCcw aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                  {busy === j.jobId ? "Retrying…" : "Retry"}
                </Button>
              )}
            </li>
          ))}
        </ul>
      )}
    </div>
    </Page>
  );
}
