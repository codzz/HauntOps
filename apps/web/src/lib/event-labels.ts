import type { IncidentEvent, InvestigationStatus } from "@/lib/types";

const agentNames: Record<string, string> = {
  triage: "Triage",
  log_investigator: "Log investigator",
  metrics_investigator: "Metrics investigator",
  deployment_investigator: "Deployment investigator",
  code_investigator: "Code investigator",
  test_runner: "Test runner",
  analyst_critic: "Analyst and critic",
  report: "Report",
};

// Agents that call a model. For the others, "unavailable" means their data source is missing.
const modelAgents = new Set(["triage"]);

function agentName(e: IncidentEvent): string {
  const agent = typeof e.payload.agent === "string" ? e.payload.agent : "Agent";
  return agentNames[agent] ?? agent;
}

/** Readable name for an event. Unknown types are shown as their raw type name, never hidden. */
export function eventLabel(e: Pick<IncidentEvent, "type" | "payload">): string {
  const ev = e as IncidentEvent;
  switch (e.type) {
    case "investigation.queued":
      return "Investigation queued";
    case "investigation.started":
      return `Investigation started (attempt ${String(e.payload.attempt ?? "?")} of ${String(e.payload.maxAttempts ?? "?")})`;
    case "investigation.completed":
      return "Investigation completed";
    case "investigation.retry_scheduled":
      return `Attempt failed; retry scheduled in ${String(e.payload.retryInSeconds ?? "?")} s`;
    case "investigation.failed":
      return "Investigation failed";
    case "investigation.retry_requested":
      return "Retry requested by an administrator";
    case "investigation.cancelled":
      return "Investigation cancelled";
    case "incident.created":
      return "Incident reported";
    case "incident.auto_investigate_skipped":
      return `Not investigated automatically: the project's limit of ${String(e.payload.limit ?? "?")} was reached`;
    case "incident.updated":
      return `Incident edited (${Array.isArray(e.payload.changed) ? (e.payload.changed as string[]).join(", ") : "details"})`;
    case "incident.resolved":
      return "Incident resolved";
    case "incident.reopened":
      return "Incident reopened";
    case "incident.assigned":
      if (typeof e.payload.assignedToName === "string") return `Assigned to ${e.payload.assignedToName}`;
      return e.payload.reason === "member_removed" ? "Unassigned: the assignee left the project" : "Unassigned";
    case "report.generated":
      return "Report generated";
    case "approval.requested":
      return "Action proposed; waiting for approval";
    case "approval.edited":
      return "Action text changed";
    case "approval.first_approved":
      return "First approval given; a second is needed";
    case "approval.approved":
      return "Action approved";
    case "approval.rejected":
      return "Action rejected";
    case "action.executed":
      return "Action completed";
    case "action.failed":
      return "Action failed";
    case "action.not_executed":
      return "Action not executed";
    case "agent.started":
      return `${agentName(ev)} started`;
    case "agent.completed":
      return `${agentName(ev)} completed`;
    case "agent.unavailable":
      return modelAgents.has(String(e.payload.agent))
        ? `${agentName(ev)} could not use a model`
        : `${agentName(ev)} had no data to work with`;
    case "agent.failed":
      return `${agentName(ev)} failed`;
    default:
      return e.type;
  }
}

/** Incident source written by the log detector. */
export const DETECTED_FROM_LOGS_SOURCE = "auto:logs";

export function isDetectedFromLogs(source: string): boolean {
  return source === DETECTED_FROM_LOGS_SOURCE;
}

/** Readable incident source. Only `auto:logs` is renamed; other sources are shown as stored. */
export function sourceLabel(source: string): string {
  return isDetectedFromLogs(source) ? "Detected from logs" : source;
}

/** The investigation state implied by its persisted events, newest first. Null when no event says. */
export function statusFromEvents(events: IncidentEvent[]): InvestigationStatus | null {
  for (let i = events.length - 1; i >= 0; i--) {
    switch (events[i].type) {
      case "investigation.completed":
        return "Completed";
      case "investigation.failed":
      case "investigation.cancelled":
        return "Failed";
      case "investigation.retry_scheduled":
      case "investigation.retry_requested":
        return "Queued";
      case "investigation.started":
      case "agent.started":
      case "agent.completed":
      case "agent.unavailable":
      case "agent.failed":
        return "Running";
      case "investigation.queued":
        return "Queued";
    }
  }
  return null;
}
