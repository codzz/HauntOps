"use client";

import { useState } from "react";
import { ShieldCheck } from "lucide-react";
import { ApprovalItem } from "@/components/approvals";
import { Page, Section } from "@/components/page";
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
    <Page crumbs={[{ label: "Approvals", icon: ShieldCheck }]} width="default">
      <div className="space-y-10">
        <Section
          aria-label="Waiting for approval"
          title={`Waiting for approval${pending.data ? ` (${pending.data.length})` : ""}`}
          description="Nothing leaves HauntOps until a project owner approves the exact text shown here."
        >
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
        </Section>
        <Section aria-label="Recently decided" title="Recently decided">
          {recent.error && <ErrorBlock message={recent.error} onRetry={recent.reload} />}
          {recent.data && decided.length === 0 && <p className="text-muted-foreground">No decisions yet.</p>}
          {decided.length > 0 && (
            <ul className="space-y-3">
              {decided.map((a) => <ApprovalItem key={a.id} approval={a} canDecide={false} showIncident onChanged={() => setVersion((v) => v + 1)} />)}
            </ul>
          )}
        </Section>
      </div>
    </Page>
  );
}
