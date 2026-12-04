"use client";

import { useState } from "react";
import { ApprovalItem } from "@/components/approvals";
import { EmptyBlock, ErrorBlock, LoadingBlock } from "@/components/states";
import type { Approval, Project } from "@/lib/types";
import { useApi } from "@/lib/use-api";

export default function ApprovalsPage() {
  const [version, setVersion] = useState(0);
  const pending = useApi<Approval[]>("/approvals?status=Pending", version);
  const recent = useApi<Approval[]>("/approvals", version);
  const projects = useApi<Project[]>("/projects");
  const owned = new Set((projects.data ?? []).filter((p) => p.myRole === "Owner").map((p) => p.id));
  const decided = (recent.data ?? []).filter((a) => a.status !== "Pending").slice(0, 20);

  return (
    <div className="space-y-6">
      <h1 className="text-2xl font-semibold tracking-tight">Approvals</h1>
      <section aria-label="Waiting for approval" className="space-y-3">
        <h2 className="text-lg font-medium">Waiting for approval</h2>
        {pending.loading && !pending.data && <LoadingBlock rows={2} />}
        {pending.error && <ErrorBlock message={pending.error} onRetry={pending.reload} />}
        {pending.data && pending.data.length === 0 && (
          <EmptyBlock title="Nothing waiting" description="Actions proposed on incidents appear here until a project owner decides." />
        )}
        {pending.data && pending.data.length > 0 && (
          <ul className="space-y-3">
            {pending.data.map((a) => (
              <ApprovalItem key={a.id} approval={a} canDecide={owned.has(a.projectId)} showIncident onChanged={() => setVersion((v) => v + 1)} />
            ))}
          </ul>
        )}
      </section>
      <section aria-label="Recently decided" className="space-y-3">
        <h2 className="text-lg font-medium">Recently decided</h2>
        {recent.error && <ErrorBlock message={recent.error} onRetry={recent.reload} />}
        {recent.data && decided.length === 0 && <p className="text-sm text-muted-foreground">No decisions yet.</p>}
        {decided.length > 0 && (
          <ul className="space-y-3">
            {decided.map((a) => <ApprovalItem key={a.id} approval={a} canDecide={false} showIncident onChanged={() => setVersion((v) => v + 1)} />)}
          </ul>
        )}
      </section>
    </div>
  );
}
