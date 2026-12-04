"use client";

import Link from "next/link";
import { useState } from "react";
import { OriginBadge } from "@/components/badges";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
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

  return (
    <li className="space-y-2 rounded-lg border p-4 text-sm">
      <div className="flex flex-wrap items-center gap-2">
        <span className="font-medium">{actionLabels[approval.actionType] ?? approval.actionType}</span>
        <Badge variant="outline" className={status.style}>{status.label}</Badge>
        <OriginBadge origin={approval.origin} />
      </div>
      {showIncident && (
        <p>Incident: <Link href={`/incidents/${approval.incidentId}`} className="underline-offset-2 hover:underline">{approval.incidentTitle}</Link></p>
      )}
      <p>Destination: {approval.destination}</p>
      <p>Reason: {approval.reason}</p>
      <p className="text-muted-foreground">Risk: {approval.risk}</p>
      <details>
        <summary className="cursor-pointer text-muted-foreground">Exactly what will be sent</summary>
        {/* Rendered as text: it is built from incident and report content, which may contain untrusted log text. */}
        <pre className="mt-2 max-h-64 overflow-auto rounded bg-muted p-3 font-mono text-xs whitespace-pre-wrap break-words">{preview}</pre>
      </details>
      {approval.decidedAt && (
        <p className="text-muted-foreground">
          {approval.status === "Rejected" ? "Rejected" : "Approved"} {new Date(approval.decidedAt).toLocaleString()}
          {approval.decisionNote && <>: {approval.decisionNote}</>}
        </p>
      )}
      {approval.executionResult && (
        <p className={approval.status === "Executed" ? "" : "text-destructive"}>
          Result: {approval.executionResult}
          {approval.externalUrl && <> <a href={approval.externalUrl} target="_blank" rel="noreferrer noopener" className="underline">Open</a></>}
        </p>
      )}
      {approval.status === "Pending" && canDecide && (
        <div className="space-y-2">
          <Label htmlFor={`note-${approval.id}`}>Decision note (required to reject)</Label>
          <Textarea id={`note-${approval.id}`} value={note} onChange={(e) => setNote(e.target.value)} rows={2} />
          <div className="flex flex-wrap gap-2">
            <Button disabled={busy} onClick={() => void decide("approve")}>{busy ? "Working…" : "Approve and send"}</Button>
            <Button variant="outline" disabled={busy} onClick={() => void decide("reject")}>Reject</Button>
          </div>
        </div>
      )}
      {approval.status === "Pending" && !canDecide && <p className="text-muted-foreground">A project owner must approve this action.</p>}
      {error && <Alert variant="destructive" role="alert"><AlertDescription>{error}</AlertDescription></Alert>}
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
          <Button variant="outline" disabled={busy} onClick={() => void propose("jira.create_issue")}>Propose a Jira issue</Button>
          <Button variant="outline" disabled={busy} onClick={() => void propose("slack.notify")}>Propose a Slack message</Button>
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
