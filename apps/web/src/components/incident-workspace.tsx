"use client";

import { useState, useSyncExternalStore } from "react";
import { IncidentApprovals } from "@/components/approvals";
import { EvidenceList } from "@/components/evidence-list";
import { HypothesisList } from "@/components/hypothesis-list";
import { IncidentControls } from "@/components/incident-controls";
import { StatusNote, Timeline } from "@/components/investigation-panel";
import { ReportView } from "@/components/report-view";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { TabPanel, Tabs } from "@/components/tabs";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { api } from "@/lib/api";
import { statusFromEvents } from "@/lib/event-labels";
import type { Incident, Investigation } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { useInvestigationEvents } from "@/lib/use-investigation-events";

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
  const status = investigation ? statusFromEvents(events) ?? investigation.status : null;
  const active = status === "Queued" || status === "Running";
  // Evidence, hypotheses, reports and approvals are written in the same transaction as an event, so each new event refetches.
  const refreshKey = events.length;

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
    <div className="space-y-4">
      <Card>
        <CardContent className="flex flex-wrap items-center justify-between gap-3 py-4 text-sm">
          <div className="flex flex-wrap items-center gap-2">
            {investigation ? (
              <>
                <span>Latest investigation:</span>
                <Badge variant="outline">{status}</Badge>
                {/* The configured mode, not a claim about the output: "recorded run" labels appear only on events that replayed one. */}
                <Badge variant="outline" title="Model mode the investigation was queued with">
                  {investigation.modelOrigin === "Recorded" ? "Replay mode" : "Live model mode"}
                </Badge>
              </>
            ) : (
              <span className="text-muted-foreground">No investigation has run for this incident.</span>
            )}
          </div>
          <Button onClick={() => void start()} disabled={busy || active}>
            {busy ? "Starting…" : active ? "Investigation in progress" : investigation ? "Investigate again" : "Investigate"}
          </Button>
        </CardContent>
      </Card>
      {startError && <Alert variant="destructive" role="alert"><AlertDescription>{startError}</AlertDescription></Alert>}

      <Tabs label="Incident sections" tabs={[...TABS]} selected={tab} onSelect={select} />

      {tab === "summary" && (
        <TabPanel id="summary">
          <div className="space-y-4">
            <Card>
              <CardContent className="space-y-3 py-4 text-sm">
                <p className="whitespace-pre-wrap">{incident.description}</p>
                <dl className="grid gap-1 text-muted-foreground sm:grid-cols-2">
                  <div>Source: {incident.source}</div>
                  <div>Received: {new Date(incident.createdAt).toLocaleString()}</div>
                  <div>Occurred: {incident.occurredAt ? new Date(incident.occurredAt).toLocaleString() : "not provided"}</div>
                  <div>Service: {incident.serviceName ?? "not set"}</div>
                </dl>
              </CardContent>
            </Card>
            <IncidentControls incident={incident} onChanged={onIncidentChanged} />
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
  const investigations = useApi<Investigation[]>(`/incidents/${incident.id}/investigations`, version);
  if (investigations.loading && !investigations.data) return <LoadingBlock rows={2} />;
  if (investigations.error) return <ErrorBlock message={investigations.error} onRetry={investigations.reload} />;
  const latest = investigations.data?.[0] ?? null;
  return (
    // A new investigation gets a fresh workspace, so its timeline never mixes with the previous one.
    <Workspace key={latest?.id ?? "none"} incident={incident} investigation={latest} canDecide={canDecide}
               onIncidentChanged={onIncidentChanged}
               onStarted={() => { setVersion((v) => v + 1); onIncidentChanged(); }} />
  );
}
