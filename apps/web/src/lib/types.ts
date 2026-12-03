export type DataOrigin = "Live" | "Demo" | "Recorded";
export type Severity = "Low" | "Medium" | "High" | "Critical";
export type IncidentStatus = "Open" | "Investigating" | "Resolved";

export interface User {
  id: string;
  email: string;
  displayName: string;
  origin: DataOrigin;
}

export interface AppConfig {
  profile: string;
  demoMode: boolean;
}

export interface Project {
  id: string;
  name: string;
  description: string | null;
  repositoryUrl: string | null;
  defaultBranch: string;
  origin: DataOrigin;
  lastDiscoveryAt: string | null;
  createdAt: string;
  openIncidents: number;
}

export interface Incident {
  id: string;
  projectId: string;
  projectName: string;
  title: string;
  description: string;
  severity: Severity;
  status: IncidentStatus;
  source: string;
  origin: DataOrigin;
  occurredAt: string | null;
  createdAt: string;
}

export interface IncidentList {
  total: number;
  items: Incident[];
}

export interface Dashboard {
  projects: number;
  open: number;
  investigating: number;
  criticalOrHigh: number;
  recentIncidents: Incident[];
  recentlyResolved: Incident[];
}
