"use client";

import { ChevronRight, MessageSquare, Pencil, Send, Ticket, X, RotateCcw } from "lucide-react";
import Link from "next/link";
import { useState } from "react";
import { ActionTextEditor } from "@/components/action-text-editor";
import { OriginBadge, tone } from "@/components/badges";
import { LoadMoreFooter } from "@/components/list-controls";
import { Facts } from "@/components/page";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from "@/components/ui/collapsible";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { ApiError, api, apiPage } from "@/lib/api";
import type { Approval } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const actionLabels: Record<string, string> = {
  "jira.create_issue": "Create a Jira issue",
  "slack.notify": "Post to Slack",
};

export const actionLabel = (actionType: string) => actionLabels[actionType] ?? actionType;

export const statusText: Record<Approval["status"], { label: string; style: string }> = {
  Pending: { label: "Waiting for approval", style: tone.info },
  Approved: { label: "Approved, running", style: tone.info },
  Rejected: { label: "Rejected", style: tone.muted },
  Executed: { label: "Done", style: tone.success },
  ExecutionFailed: { label: "Failed", style: tone.destructive },
  NotExecuted: { label: "Not executed", style: tone.warning },
};

const previewOf = (payload: Record<string, unknown>) =>
  typeof payload.text === "string" ? payload.text : `${String(payload.summary ?? "")}\n\n${String(payload.description ?? "")}`;

/** Rendered as text: it is built from incident and report content, which may contain untrusted log text. */
function TextPreview({ label, text, defaultOpen }: { label: string; text: string; defaultOpen?: boolean }) {
  return (
    <Collapsible defaultOpen={defaultOpen} className="overflow-hidden rounded-md border">
      <CollapsibleTrigger className="group flex w-full items-center gap-1.5 bg-muted/60 px-3 py-2 text-left font-medium text-muted-foreground outline-none select-none hover:text-foreground focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:ring-inset">
        <ChevronRight aria-hidden strokeWidth={1.75} className="size-4 transition-transform group-data-panel-open:rotate-90 motion-reduce:transition-none" />
        {label}
      </CollapsibleTrigger>
      <CollapsibleContent>
        <pre className="max-h-64 overflow-auto border-t bg-background p-3 font-mono text-xs leading-5 whitespace-pre-wrap break-words">{text}</pre>
      </CollapsibleContent>
    </Collapsible>
  );
}

/** One proposed action: what will be sent where, why, the risk, and the decision controls for owners. */
export function ApprovalItem({ approval, canDecide, showIncident, onChanged }: {
  approval: Approval; canDecide: boolean; showIncident?: boolean; onChanged: () => void;
}) {
  const [note, setNote] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [draftOpen, setDraftOpen] = useState(false);
  const editing = draftOpen && approval.status === "Pending";
  const status = statusText[approval.status];
  const needsTwo = approval.requiredApprovals > 1;
  const given = approval.approvals.length;
  const missing = approval.requiredApprovals - given;

  async function decide(kind: "approve" | "reject" | "retry") {
    setBusy(true);
    setError(null);
    try {
      await api(`/approvals/${approval.id}/${kind}`, { method: "POST", body: kind === "retry" ? undefined : JSON.stringify({ note: note || null, version: approval.version }) });
      onChanged();
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Something went wrong.");
      // Someone else decided it or changed the text: show what is there now.
      if (e instanceof ApiError && e.status === 409) onChanged();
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
    ...(approval.edits.length > 0
      ? [{
          label: "Edited",
          value: (
            <ul aria-label="Edits" className="space-y-0.5">
              {approval.edits.map((e) => <li key={e.version}>{e.name}, {new Date(e.at).toLocaleString()}</li>)}
            </ul>
          ),
        }]
      : []),
    ...(needsTwo
      ? [{
          label: "Approvals",
          value: (
            <>
              {given} of {approval.requiredApprovals}
              {given > 0 && (
                <ul aria-label="Approved by" className="mt-1 space-y-0.5 text-muted-foreground">
                  {approval.approvals.map((v) => <li key={v.userId}>{v.name}, {new Date(v.at).toLocaleString()}{v.note && `: ${v.note}`}</li>)}
                </ul>
              )}
            </>
          ),
        }]
      : []),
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
    <li className="overflow-hidden rounded-card border bg-card">
      <div className="flex flex-wrap items-center gap-2 border-b px-5 py-3">
        <span className="text-base font-bold tracking-[-0.01em]">{actionLabel(approval.actionType)}</span>
        <Badge variant="outline" className={`h-6 rounded-md ${status.style}`}>{status.label}</Badge>
        <OriginBadge origin={approval.origin} />
        <time dateTime={approval.requestedAt} className="ml-auto text-xs text-muted-foreground tabular-nums">
          Requested {new Date(approval.requestedAt).toLocaleString(undefined, { month: "short", day: "numeric", hour: "2-digit", minute: "2-digit" })}
        </time>
      </div>
      <div className="space-y-4 px-5 py-4">
        <Facts items={facts} />
        {editing ? (
          <ActionTextEditor approval={approval} onCancel={() => setDraftOpen(false)} onSaved={() => { setDraftOpen(false); setError(null); onChanged(); }} />
        ) : (
          <>
            {/* Edited text opens by itself, and again after each edit, so nobody approves it unseen. */}
            <TextPreview key={approval.version} label="Exactly what will be sent" text={previewOf(approval.payload)} defaultOpen={approval.version > 1} />
            {approval.originalPayload && <TextPreview label="Original text" text={previewOf(approval.originalPayload)} />}
            {approval.viewerCanEdit && (
              <Button variant="outline" size="sm" disabled={busy} onClick={() => setDraftOpen(true)}>
                <Pencil aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                Edit text
              </Button>
            )}
          </>
        )}
      </div>
      <div className="empty:hidden">
        {approval.status === "Pending" && canDecide && !editing && (
          <div className="space-y-2 border-t bg-muted/50 px-5 py-4">
            {needsTwo && (
              <p className="text-muted-foreground">
                {approval.eligibleApprovers < approval.requiredApprovals
                  ? `This action needs two approvals, but only ${approval.eligibleApprovers === 1 ? "one owner" : "no owner"} can approve it: people who proposed it or changed its text cannot. Add another owner, or reject it.`
                  : approval.viewerBlocked === "proposer" ? "You proposed this action, so two other owners must approve it. You can still reject it."
                  : approval.viewerBlocked === "editor" ? "You changed the text of this action, so two other owners must approve it. You can still reject it."
                    : approval.viewerBlocked === "approved" ? "You approved this action. Another owner must approve it before it is sent. You can still reject it."
                      : missing > 1 ? "Two owners must approve this action. Nothing is sent after the first approval."
                        : "One owner has approved. Your approval sends it."}
              </p>
            )}
            <Label htmlFor={`note-${approval.id}`}>Decision note (required to reject)</Label>
            <Textarea id={`note-${approval.id}`} value={note} onChange={(e) => setNote(e.target.value)} rows={2} />
            <div className="flex flex-wrap gap-2">
              {approval.viewerBlocked === null && (
                <Button disabled={busy} className="px-3" onClick={() => void decide("approve")}>
                  <Send aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                  {busy ? "Working…" : missing > 1 ? "Approve" : "Approve and send"}
                </Button>
              )}
              <Button variant="outline" disabled={busy} onClick={() => void decide("reject")}>
                <X aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                Reject
              </Button>
            </div>
          </div>
        )}
        {approval.status === "Pending" && !canDecide && <p className="border-t bg-muted/50 px-5 py-3 text-muted-foreground">{needsTwo ? "Two project owners must approve this action." : "A project owner must approve this action."}</p>}
        {(approval.status === "ExecutionFailed" || approval.status === "NotExecuted") && canDecide && (
          <div className="flex flex-wrap items-center gap-2 border-t bg-muted/50 px-5 py-3">
            <Button variant="outline" disabled={busy} onClick={() => void decide("retry")}>
              <RotateCcw aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              {busy ? "Trying again…" : "Try again"}
            </Button>
            <span className="text-xs text-muted-foreground">Sends exactly the same payload once more. Check the integration first if it was not set up.</span>
          </div>
        )}
        {error && <div className="px-5 pb-4"><Alert variant="destructive" role="alert"><AlertDescription>{error}</AlertDescription></Alert></div>}
      </div>
    </li>
  );
}

interface MorePages {
  /** The first-page request these pages extend; pages for an older request are ignored. */
  key: string;
  items: Approval[];
  /** Rows fetched after the first page, duplicates included, so the next `skip` always moves forward. */
  fetched: number;
  total: number;
}

/**
 * A load-more list of approvals: the first `pageSize` from `path`, then further pages appended by "Load more",
 * deduplicated by id. Changing `refreshKey` (a decision or a new proposal) starts again from the first page.
 * The total comes from the API's `X-Total-Count` header.
 */
export function useApprovalPages(path: string, pageSize: number, refreshKey: string | number) {
  const sep = path.includes("?") ? "&" : "?";
  const first = useApi<{ total: number; items: Approval[] }>(`${path}${sep}take=${pageSize}`, refreshKey, {
    fetcher: (p) => apiPage<Approval>(p),
  });
  const key = `${path}#${refreshKey}`;
  const [more, setMore] = useState<MorePages | null>(null);
  const [loadingMore, setLoadingMore] = useState(false);
  const [moreError, setMoreError] = useState<{ key: string; message: string } | null>(null);
  const current = more?.key === key ? more : null;

  const firstItems = first.data?.items ?? [];
  const seen = new Set<string>();
  const items = [...firstItems, ...(current?.items ?? [])].filter((a) => !seen.has(a.id) && seen.add(a.id));
  const total = current?.total ?? first.data?.total ?? 0;
  const skip = firstItems.length + (current?.fetched ?? 0);

  async function loadMore() {
    setLoadingMore(true);
    setMoreError(null);
    try {
      const page = await apiPage<Approval>(`${path}${sep}take=${pageSize}&skip=${skip}`);
      setMore((prev) => {
        const base = prev?.key === key ? prev : null;
        return { key, items: [...(base?.items ?? []), ...page.items], fetched: (base?.fetched ?? 0) + page.items.length, total: page.total };
      });
    } catch (e) {
      setMoreError({ key, message: e instanceof Error ? e.message : "Could not load more." });
    } finally {
      setLoadingMore(false);
    }
  }

  return {
    data: first.data ? { items, total } : null,
    error: first.error,
    loading: first.loading,
    reload: first.reload,
    // Stop when the API has nothing further, even if duplicates kept the shown count below the total.
    hasMore: items.length < total && skip < total,
    loadMore: () => void loadMore(),
    loadingMore,
    moreError: moreError?.key === key ? moreError.message : null,
  };
}

/** Rows per request on an incident's Proposed actions tab; the API default. */
const INCIDENT_PAGE_SIZE = 50;

/** Proposed external actions for one incident. Nothing leaves HauntOps until an owner approves it. */
export function IncidentApprovals({ incidentId, canDecide, refreshKey = 0 }: { incidentId: string; canDecide: boolean; refreshKey?: number }) {
  const [version, setVersion] = useState(0);
  const list = useApprovalPages(`/incidents/${incidentId}/approvals`, INCIDENT_PAGE_SIZE, `${refreshKey}:${version}`);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [reason, setReason] = useState("");

  async function propose(actionType: string) {
    setBusy(true);
    setError(null);
    try {
      // The reason is shown to the owner who decides; without one, a neutral default says what the action is for.
      await api(`/incidents/${incidentId}/approvals`, {
        method: "POST", body: JSON.stringify({ actionType, reason: reason.trim() || "Share the investigation result." }),
      });
      setReason("");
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
          HauntOps never changes anything outside itself on its own. Propose an action; the project&apos;s owners see exactly
          what will be sent and approve or reject it. Every step is recorded in the project&apos;s audit trail.
        </p>
        <div className="space-y-1">
          <Label htmlFor={`reason-${incidentId}`}>Why (optional, shown to the owner who decides)</Label>
          <Textarea id={`reason-${incidentId}`} rows={2} maxLength={1000} value={reason} onChange={(e) => setReason(e.target.value)}
                    placeholder="For example: the payments team needs a ticket for the rollback" />
        </div>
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
        {list.data && list.data.items.length === 0 && <p className="text-muted-foreground">No actions proposed for this incident.</p>}
        {list.data && list.data.items.length > 0 && (
          <ul aria-label="Proposed actions" className="space-y-3">
            {list.data.items.map((a) => <ApprovalItem key={a.id} approval={a} canDecide={canDecide} onChanged={() => setVersion((v) => v + 1)} />)}
          </ul>
        )}
        {/* Only when the list ever needed more than one page; after loading everything the count stays. */}
        {list.data && list.data.total > INCIDENT_PAGE_SIZE && (
          <LoadMoreFooter
            countText={`${list.data.items.length} of ${list.data.total}`}
            hasMore={list.hasMore}
            onLoadMore={list.loadMore}
            loading={list.loadingMore}
          />
        )}
        {list.moreError && <ErrorBlock message={list.moreError} onRetry={list.loadMore} />}
      </CardContent>
    </Card>
  );
}
