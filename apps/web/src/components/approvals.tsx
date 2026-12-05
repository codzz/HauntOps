"use client";

import { ChevronRight, MessageSquare, Send, Ticket, X } from "lucide-react";
import Link from "next/link";
import { useState } from "react";
import { OriginBadge } from "@/components/badges";
import { Facts } from "@/components/page";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from "@/components/ui/collapsible";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { ApiError, api } from "@/lib/api";
import type { Approval } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const actionLabels: Record<string, string> = {
  "jira.create_issue": "Create a Jira issue",
  "slack.notify": "Post to Slack",
};

const statusText: Record<Approval["status"], { label: string; style: string }> = {
  Pending: { label: "Waiting for approval", style: "border-sky-400 bg-sky-50 text-sky-900" },
  Approved: { label: "Approved, running", style: "border-sky-400 bg-sky-50 text-sky-900" },
  Rejected: { label: "Rejected", style: "border-slate-400 bg-slate-100 text-slate-700" },
  Executed: { label: "Done", style: "border-emerald-500 bg-emerald-50 text-emerald-900" },
  ExecutionFailed: { label: "Failed", style: "border-red-500 bg-red-50 text-red-900" },
  NotExecuted: { label: "Not executed", style: "border-amber-500 bg-amber-50 text-amber-900" },
};

/** One proposed action: what will be sent where, why, the risk, and the decision controls for owners. */
export function ApprovalItem({ approval, canDecide, showIncident, onChanged }: {
  approval: Approval; canDecide: boolean; showIncident?: boolean; onChanged: () => void;
}) {
  const [note, setNote] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const payload = approval.payload;
  const preview = typeof payload.text === "string" ? payload.text
    : `${String(payload.summary ?? "")}\n\n${String(payload.description ?? "")}`;
  const status = statusText[approval.status];

  async function decide(kind: "approve" | "reject") {
    setBusy(true);
    setError(null);
    try {
      await api(`/approvals/${approval.id}/${kind}`, { method: "POST", body: JSON.stringify({ note: note || null }) });
      onChanged();
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Something went wrong.");
    } finally {
      setBusy(false);
    }
  }

  const facts = [
    ...(showIncident
      ? [{ label: "Incident", value: <Link href={`/incidents/${approval.incidentId}`} className="font-medium underline-offset-2 hover:underline">{approval.incidentTitle}</Link> }]
      : []),
    { label: "Destination", value: approval.destination },
    { label: "Reason", value: approval.reason },
    { label: "Risk", value: <span className="text-muted-foreground">{approval.risk}</span> },
    ...(approval.decidedAt
      ? [{
          label: approval.status === "Rejected" ? "Rejected" : "Approved",
          value: <>{new Date(approval.decidedAt).toLocaleString()}{approval.decisionNote && <span className="text-muted-foreground">: {approval.decisionNote}</span>}</>,
        }]
      : []),
    ...(approval.executionResult
      ? [{
          label: "Result",
          value: (
            <span className={approval.status === "Executed" ? "" : "text-destructive"}>
              {approval.executionResult}
              {approval.externalUrl && <> <a href={approval.externalUrl} target="_blank" rel="noreferrer noopener" className="font-medium underline">Open</a></>}
            </span>
          ),
        }]
      : []),
  ];

  return (
    <li className="overflow-hidden rounded-lg border bg-card">
      <div className="flex flex-wrap items-center gap-2 border-b bg-muted/50 px-4 py-2.5">
        <span className="font-semibold">{actionLabels[approval.actionType] ?? approval.actionType}</span>
        <Badge variant="outline" className={`h-6 rounded-md ${status.style}`}>{status.label}</Badge>
        <OriginBadge origin={approval.origin} />
      </div>
      <div className="space-y-4 p-4">
        <Facts items={facts} />
        <Collapsible className="rounded-md border">
          <CollapsibleTrigger className="group flex w-full items-center gap-1.5 rounded-md px-3 py-2 text-left font-medium text-muted-foreground outline-none select-none hover:text-foreground focus-visible:ring-3 focus-visible:ring-ring/50">
            <ChevronRight aria-hidden strokeWidth={1.75} className="size-4 transition-transform group-data-panel-open:rotate-90 motion-reduce:transition-none" />
            Exactly what will be sent
          </CollapsibleTrigger>
          <CollapsibleContent>
            {/* Rendered as text: it is built from incident and report content, which may contain untrusted log text. */}
            <pre className="max-h-64 overflow-auto border-t bg-muted/50 p-3 font-mono text-xs whitespace-pre-wrap break-words">{preview}</pre>
          </CollapsibleContent>
        </Collapsible>
        {approval.status === "Pending" && canDecide && (
          <div className="space-y-2">
            <Label htmlFor={`note-${approval.id}`}>Decision note (required to reject)</Label>
            <Textarea id={`note-${approval.id}`} value={note} onChange={(e) => setNote(e.target.value)} rows={2} />
            <div className="flex flex-wrap gap-2">
              <Button disabled={busy} className="px-3" onClick={() => void decide("approve")}>
                <Send aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                {busy ? "Working…" : "Approve and send"}
              </Button>
              <Button variant="outline" disabled={busy} onClick={() => void decide("reject")}>
                <X aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                Reject
              </Button>
            </div>
          </div>
        )}
        {approval.status === "Pending" && !canDecide && <p className="text-muted-foreground">A project owner must approve this action.</p>}
        {error && <Alert variant="destructive" role="alert"><AlertDescription>{error}</AlertDescription></Alert>}
      </div>
    </li>
  );
}

/** Proposed external actions for one incident. Nothing leaves HauntOps until an owner approves it. */
export function IncidentApprovals({ incidentId, canDecide, refreshKey = 0 }: { incidentId: string; canDecide: boolean; refreshKey?: number }) {
  const [version, setVersion] = useState(0);
  const list = useApi<Approval[]>(`/incidents/${incidentId}/approvals`, `${refreshKey}:${version}`);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function propose(actionType: string) {
    setBusy(true);
    setError(null);
    try {
      await api(`/incidents/${incidentId}/approvals`, { method: "POST", body: JSON.stringify({ actionType, reason: "Share the investigation result." }) });
      setVersion((v) => v + 1);
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Could not propose the action.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card>
      <CardHeader><CardTitle>Actions</CardTitle></CardHeader>
      <CardContent className="space-y-3 text-sm">
        <p className="text-muted-foreground">
          HauntOps never changes anything outside itself on its own. Propose an action; a project owner sees exactly what
          will be sent and approves or rejects it. Every step is recorded in the project&apos;s audit trail.
        </p>
        <div className="flex flex-wrap gap-2">
          <Button variant="outline" disabled={busy} onClick={() => void propose("jira.create_issue")}>
            <Ticket aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            Propose a Jira issue
          </Button>
          <Button variant="outline" disabled={busy} onClick={() => void propose("slack.notify")}>
            <MessageSquare aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            Propose a Slack message
          </Button>
        </div>
        {error && <Alert variant="destructive" role="alert"><AlertDescription>{error}</AlertDescription></Alert>}
        {list.loading && !list.data && <LoadingBlock rows={1} />}
        {list.error && <ErrorBlock message={list.error} onRetry={list.reload} />}
        {list.data && list.data.length === 0 && <p className="text-muted-foreground">No actions proposed for this incident.</p>}
        {list.data && list.data.length > 0 && (
          <ul aria-label="Proposed actions" className="space-y-3">
            {list.data.map((a) => <ApprovalItem key={a.id} approval={a} canDecide={canDecide} onChanged={() => setVersion((v) => v + 1)} />)}
          </ul>
        )}
      </CardContent>
    </Card>
  );
}
