"use client";

import Link from "next/link";
import { useState, useSyncExternalStore } from "react";
import { IncidentApprovals } from "@/components/approvals";
import { SourceLabel } from "@/components/badges";
import { DetectionEvidence } from "@/components/detection-evidence";
import { EvidenceList } from "@/components/evidence-list";
import { HypothesisList } from "@/components/hypothesis-list";
import { ConfirmButton } from "@/components/confirm-button";
import { IncidentControls } from "@/components/incident-controls";
import { IncidentDetails } from "@/components/incident-details";
import { IncidentComments } from "@/components/incident-comments";
import { IncidentHistory } from "@/components/incident-history";
import { StatusNote, Timeline } from "@/components/investigation-panel";
import { ReportView } from "@/components/report-view";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { TabPanel, Tabs } from "@/components/tabs";
import { CircleAlert, CircleCheck, CircleDashed, CircleStop, LoaderCircle, Play } from "lucide-react";
import { Facts } from "@/components/page";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Card, CardContent } from "@/components/ui/card";
import { api } from "@/lib/api";
import { isDetectedFromLogs, statusFromEvents } from "@/lib/event-labels";
import type { Incident, Investigation } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { useInvestigationEvents } from "@/lib/use-investigation-events";
import { incidentLogsHref } from "@/lib/use-log-search";

const TABS = [
  { id: "summary", label: "Summary" },
  { id: "investigation", label: "Live investigation" },
  { id: "evidence", label: "Evidence" },
  { id: "analysis", label: "Root cause analysis" },
  { id: "report", label: "Report" },
  { id: "actions", label: "Proposed actions" },
] as const;
type TabId = (typeof TABS)[number]["id"];

const isTab = (value: string): value is TabId => TABS.some((t) => t.id === value);

// The selected tab lives in the URL hash (#evidence, #report, ...), so it survives reloads and can be linked to.
// replaceState does not fire hashchange, so tab clicks announce the change themselves.
const HASH_EVENT = "hauntops:hash";
function subscribeHash(onChange: () => void) {
  window.addEventListener("hashchange", onChange);
  window.addEventListener(HASH_EVENT, onChange);
  return () => {
    window.removeEventListener("hashchange", onChange);
    window.removeEventListener(HASH_EVENT, onChange);
  };
}
function setHash(id: string) {
  window.history.replaceState(null, "", `#${id}`);
  window.dispatchEvent(new Event(HASH_EVENT));
}

function InvestigationIcon({ status }: { status: string | null }) {
  if (status === "Completed") return <CircleCheck aria-hidden className="size-4 text-success" />;
  if (status === "Failed") return <CircleAlert aria-hidden className="size-4 text-destructive" />;
  if (status === "Running") return <LoaderCircle aria-hidden className="size-4 text-warning motion-safe:animate-spin" />;
  return <CircleDashed aria-hidden className="size-4 text-muted-foreground" />;
}

/** Everything about one incident and its latest investigation. Keyed by the investigation id by the caller. */
function Workspace({ incident, investigation, canDecide, onIncidentChanged, onStarted }: {
  incident: Incident; investigation: Investigation | null; canDecide: boolean; onIncidentChanged: () => void; onStarted: () => void;
}) {
  const { events, live, error } = useInvestigationEvents(investigation?.id ?? null);
  const hash = useSyncExternalStore(subscribeHash, () => window.location.hash.slice(1), () => "");
  const tab: TabId = isTab(hash) ? hash : investigation ? "investigation" : "summary";
  const [busy, setBusy] = useState(false);
  const [startError, setStartError] = useState<string | null>(null);
  const select = (id: string) => { if (isTab(id)) setHash(id); };

  // Persisted events are newer than the investigation record fetched at page load.
  // A finished record from the server wins (for example right after a cancel, before its event arrives live).
  const finished = investigation?.status === "Completed" || investigation?.status === "Failed";
  const status = investigation ? (finished ? investigation.status : statusFromEvents(events) ?? investigation.status) : null;
  const active = status === "Queued" || status === "Running";
  // Evidence, hypotheses, reports and approvals are written in the same transaction as an event, so each new event refetches.
  const refreshKey = events.length;
  // The history follows incident edits (the incident record) and investigation events.
  const historyKey = [refreshKey, incident.title, incident.description, incident.status, incident.severity, incident.assigneeId, incident.serviceId].join("|");

  async function cancel() {
    setStartError(null);
    try {
      await api(`/investigations/${investigation!.id}/cancel`, { method: "POST" });
      onStarted();
    } catch (e) {
      setStartError(e instanceof Error ? e.message : "Could not cancel the investigation.");
    }
  }

  async function start() {
    setBusy(true);
    setStartError(null);
    try {
      await api<Investigation>(`/incidents/${incident.id}/investigate`, { method: "POST" });
      setHash("investigation");
      onStarted();
    } catch (e) {
      setStartError(e instanceof Error ? e.message : "Could not start the investigation.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="space-y-5">
      {/* One line: what the latest investigation is doing, and the single action that starts the next one. */}
      <div className="flex flex-wrap items-center justify-between gap-4 rounded-card border bg-card px-5 py-3.5 shadow-[0_1px_3px_rgb(0_0_0/0.05)]">
        <div className="flex min-w-0 items-center gap-3">
          <span aria-hidden className="grid size-9 shrink-0 place-items-center rounded-full bg-muted">
            {investigation ? <InvestigationIcon status={status} /> : <Play className="size-4 text-muted-foreground" strokeWidth={1.75} />}
          </span>
          {investigation ? (
            <span className="min-w-0">
              <span className="block font-bold">Latest investigation: {status}</span>
              {/* The configured mode, not a claim about the output: "recorded run" labels appear only on events that replayed one. */}
              <span className="block text-[13px] text-muted-foreground">
                {investigation.modelOrigin === "Recorded" ? "Replay mode" : "Live model mode"}
                {investigation.completedAt && <> · finished {new Date(investigation.completedAt).toLocaleString()}</>}
              </span>
            </span>
          ) : (
            <span className="min-w-0">
              <span className="block font-bold">Not investigated yet</span>
              <span className="block text-[13px] text-muted-foreground">
                {incident.autoInvestigateSkippedAtLimit === null
                  ? "No investigation has run for this incident."
                  : `It did not start automatically: the project already had ${incident.autoInvestigateSkippedAtLimit} automatic investigation${incident.autoInvestigateSkippedAtLimit === 1 ? "" : "s"} queued or running, which is its limit. Start it here when you are ready.`}
              </span>
            </span>
          )}
        </div>
        <div className="flex flex-wrap gap-2">
        {active && investigation && (
          <ConfirmButton size="default" confirmVariant="destructive"
                         title="Cancel this investigation?"
                         description="The investigation stops at its next step. What it found so far stays; nothing more is sent to the model or the sandbox."
                         confirmLabel="Cancel investigation"
                         confirmIcon={<CircleStop aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
                         onConfirm={() => void cancel()}>
            <CircleStop aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            Cancel
          </ConfirmButton>
        )}
        <Button onClick={() => void start()} disabled={busy || active} className="px-3">
          <Play aria-hidden data-icon="inline-start" strokeWidth={1.75} />
          {busy ? "Starting…" : active ? "Investigation in progress" : investigation ? "Investigate again" : "Investigate"}
        </Button>
        </div>
      </div>
      {startError && <Alert variant="destructive" role="alert"><AlertDescription>{startError}</AlertDescription></Alert>}

      <Tabs label="Incident sections" tabs={[...TABS]} selected={tab} onSelect={select} />

      {tab === "summary" && (
        <TabPanel id="summary">
          <div className="space-y-5">
            <div className="grid gap-4 lg:grid-cols-[minmax(0,1fr)_22rem] lg:items-start">
              <Card className="gap-4">
                <CardContent className="space-y-5">
                  <IncidentDetails incident={incident} onChanged={onIncidentChanged} />
                  <div className="border-t pt-4">
                    <Facts
                      items={[
                        { label: "Service", value: incident.serviceName ?? "Not set" },
                        { label: "Started", value: incident.occurredAt ? new Date(incident.occurredAt).toLocaleString() : "Not provided" },
                        { label: "Received", value: new Date(incident.createdAt).toLocaleString() },
                        { label: "Source", value: <SourceLabel source={incident.source} /> },
                        {
                          label: "Logs",
                          value: <Link href={incidentLogsHref(incident)} className="rounded-sm font-medium underline underline-offset-4">Stored logs around the start</Link>,
                        },
                      ]}
                    />
                  </div>
                </CardContent>
              </Card>
              <IncidentControls incident={incident} canDelete={canDecide} onChanged={onIncidentChanged} />
            </div>
            <IncidentComments incidentId={incident.id} />
            <IncidentHistory incidentId={incident.id} refreshKey={historyKey} />
            {/* Only incidents the log detector opened have detection records; others make no request. */}
            {isDetectedFromLogs(incident.source) && <DetectionEvidence incidentId={incident.id} />}
          </div>
        </TabPanel>
      )}
      {tab === "investigation" && (
        <TabPanel id="investigation">
          {investigation ? (
            <div className="space-y-4">
              {status && <StatusNote status={status} investigation={investigation} />}
              {investigation.modelOrigin === "Recorded" && (
                <p className="text-xs text-muted-foreground">
                  Model mode is replay: model output can only come from a recorded run. Without a matching recording, agents say
                  so instead of guessing.
                </p>
              )}
              <Timeline events={events} live={live} error={error} />
            </div>
          ) : (
            <p className="text-sm text-muted-foreground">Start an investigation to see its steps here as they happen.</p>
          )}
        </TabPanel>
      )}
      {tab === "evidence" && (
        <TabPanel id="evidence">
          {investigation ? <EvidenceList incidentId={incident.id} investigationId={investigation.id} refreshKey={refreshKey} />
            : <p className="text-sm text-muted-foreground">No evidence yet: no investigation has run.</p>}
        </TabPanel>
      )}
      {tab === "analysis" && (
        <TabPanel id="analysis">
          {investigation ? <HypothesisList investigationId={investigation.id} refreshKey={refreshKey} />
            : <p className="text-sm text-muted-foreground">No hypotheses yet: no investigation has run.</p>}
        </TabPanel>
      )}
      {tab === "report" && (
        <TabPanel id="report">
          {investigation ? <ReportView incidentId={incident.id} investigationId={investigation.id} refreshKey={refreshKey} />
            : <p className="text-sm text-muted-foreground">No report yet: no investigation has run.</p>}
        </TabPanel>
      )}
      {tab === "actions" && (
        <TabPanel id="actions">
          <IncidentApprovals incidentId={incident.id} canDecide={canDecide} refreshKey={refreshKey} />
        </TabPanel>
      )}
    </div>
  );
}

export function IncidentWorkspace({ incident, canDecide, onIncidentChanged }: { incident: Incident; canDecide: boolean; onIncidentChanged: () => void }) {
  const [version, setVersion] = useState(0);
  // null follows the latest investigation; an id pins an earlier one.
  const [pinned, setPinned] = useState<string | null>(null);
  const investigations = useApi<Investigation[]>(`/incidents/${incident.id}/investigations`, version);
  if (investigations.loading && !investigations.data) return <LoadingBlock rows={2} />;
  if (investigations.error) return <ErrorBlock message={investigations.error} onRetry={investigations.reload} />;
  const all = investigations.data ?? [];
  const latest = all[0] ?? null;
  const shown = all.find((v) => v.id === pinned) ?? latest;
  const items = all.map((v, i) => ({
    value: v.id,
    label: `Run ${all.length - i}${i === 0 ? " (latest)" : ""} · ${v.status} · ${new Date(v.createdAt).toLocaleString()}`,
  }));
  return (
    <div className="space-y-3">
      {/* Earlier runs stay readable: their timeline, evidence, analysis and report are stored per investigation. */}
      {all.length > 1 && (
        <div className="flex flex-wrap items-center gap-2">
          <Label htmlFor="investigation-run" className="text-muted-foreground">Investigation</Label>
          <Select items={items} value={shown?.id ?? null} onValueChange={(v) => setPinned(v && v !== latest?.id ? v : null)}>
            <SelectTrigger id="investigation-run" className="w-96 max-w-full"><SelectValue /></SelectTrigger>
            <SelectContent>{items.map((i) => <SelectItem key={i.value} value={i.value}>{i.label}</SelectItem>)}</SelectContent>
          </Select>
          {shown && shown.id !== latest?.id && (
            <Button variant="ghost" size="sm" onClick={() => setPinned(null)}>Back to the latest</Button>
          )}
        </div>
      )}
      {/* A new investigation gets a fresh workspace, so its timeline never mixes with the previous one. */}
      <Workspace key={shown?.id ?? "none"} incident={incident} investigation={shown} canDecide={canDecide}
                 onIncidentChanged={onIncidentChanged}
                 onStarted={() => { setPinned(null); setVersion((v) => v + 1); onIncidentChanged(); }} />
    </div>
  );
}
