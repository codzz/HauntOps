export type DataOrigin = "Live" | "Demo" | "Recorded";
export type Severity = "Low" | "Medium" | "High" | "Critical";
export type IncidentStatus = "Open" | "Investigating" | "Resolved";

export interface User {
  id: string;
  email: string;
  displayName: string;
  origin: DataOrigin;
  isAdmin: boolean;
  /** An administrator chose the current password; the app asks for a new one before anything else. */
  mustChangePassword: boolean;
  /** Two-step sign-in with an authenticator app is on. */
  mfaEnabled: boolean;
  /** False for accounts that only sign in with single sign-on. */
  hasPassword: boolean;
}

export type ProjectRole = "Owner" | "Member";

export interface Invitation {
  id: string;
  email: string;
  isAdmin: boolean;
  projectId: string | null;
  projectName: string | null;
  role: ProjectRole | null;
  expiresAt: string;
  createdAt: string;
  /** Only in the answer to creating it: the link to pass on (null when HAUNTOPS_PUBLIC_URL is not set). */
  link: string | null;
  emailed: boolean;
}

export interface ResetLink {
  link: string | null;
  expiresAt: string;
  emailed: boolean;
}

export interface AdminProject {
  id: string;
  name: string;
  origin: DataOrigin;
  owners: { id: string; displayName: string }[];
  memberCount: number;
  incidentCount: number;
  createdAt: string;
}

export interface Member {
  userId: string;
  email: string;
  displayName: string;
  role: ProjectRole;
  origin: DataOrigin;
}

export interface AdminUser {
  id: string;
  email: string;
  displayName: string;
  isAdmin: boolean;
  origin: DataOrigin;
  createdAt: string;
  isDisabled: boolean;
  mustChangePassword: boolean;
  mfaEnabled: boolean;
  hasPassword: boolean;
}

export interface SetupStatus {
  status: "open" | "complete" | "disabled";
}

export interface AppConfig {
  profile: string;
  demoMode: boolean;
  modelMode: "replay" | "live";
  version: string;
  /** SMTP is configured: reset, invitation and email-change links are emailed. */
  emailEnabled: boolean;
  oidc: { enabled: boolean; displayName: string | null };
}

export type IntegrationKind = "GitHub" | "Jira" | "Slack" | "GitLab" | "AzureDevOps" | "Prometheus" | "Loki" | "Elastic" | "AzureMonitor"
  | "GitHubActions" | "GitLabCi" | "AzurePipelines" | "Jenkins";

export interface IntegrationItem {
  kind: IntegrationKind;
  configured: boolean;
  config: Record<string, string | null>;
  secretHint: string | null;
  status: "NotTested" | "Connected" | "Failed" | null;
  lastCheckedAt: string | null;
  lastCheckResult: string | null;
  updatedAt: string | null;
}

export interface IntegrationList {
  credentialStorageAvailable: boolean;
  credentialStorageProblem: string | null;
  items: IntegrationItem[];
}

export interface Project {
  id: string;
  name: string;
  description: string | null;
  repositoryUrl: string | null;
  repositoryKind: RepositoryKind;
  defaultBranch: string;
  origin: DataOrigin;
  lastDiscoveryAt: string | null;
  createdAt: string;
  openIncidents: number;
  myRole: ProjectRole | null;
  /** Language names from the latest completed discovery, most files first. */
  languages: string[];
  /** New incidents start an investigation by themselves. */
  autoInvestigate: boolean;
  /** Automatic investigations that may be queued or running at once. */
  autoInvestigateLimit: number;
  /** Outside actions need two owners to approve, neither of them the proposer. */
  twoApprovers: boolean;
  /** The model profile this project's investigations use; null means the installation model. */
  modelProfileId: string | null;
  modelProfileName: string | null;
}

export type RepositoryKind = "None" | "Local" | "GitHub" | "Unsupported" | "GitLab" | "AzureDevOps" | "GitHubEnterprise";
export type DiscoveryStatus = "Queued" | "Running" | "Completed" | "Failed";

export interface Detection {
  name: string;
  language: string | null;
  detectedBy: { path: string; rule: string }[];
}

/** Mirrors contracts/discovery-result.schema.json. */
export interface DiscoveryResult {
  schemaVersion: 1;
  commit: string;
  defaultBranch: string;
  filesScanned: number;
  truncated: boolean;
  languages: { name: string; files: number; percent: number }[];
  frameworks: Detection[];
  buildTools: Detection[];
  testFrameworks: Detection[];
  dependencyManifests: { path: string; kind: string }[];
  entryPoints: Detection[];
  modules: { name: string; path: string; language: string; buildTool: string | null }[];
  analysisSupport: { language: string; supported: boolean; note: string }[];
  limitations: string[];
}

export interface Discovery {
  id: string;
  projectId: string;
  status: DiscoveryStatus;
  attempts: number;
  commitSha: string | null;
  result: DiscoveryResult | null;
  error: string | null;
  createdAt: string;
  startedAt: string | null;
  completedAt: string | null;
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
  serviceId: string | null;
  serviceName: string | null;
  resolvedAt: string | null;
  resolutionNote: string | null;
  assigneeId: string | null;
  assigneeName: string | null;
  /** The limit that was reached when the incident arrived, if it was not investigated automatically because of it. */
  autoInvestigateSkippedAtLimit: number | null;
}

export interface LogSearchItem {
  id: string;
  loggedAt: string;
  level: string;
  service: string;
  source: string;
  message: string;
  requestId: string | null;
  traceId: string | null;
  origin: DataOrigin;
}

/** One page of stored log records, newest first. */
export interface LogSearchPage {
  items: LogSearchItem[];
  /** Null when the range holds nothing older. */
  nextCursor: string | null;
  from: string;
  to: string;
}

export interface Service {
  id: string;
  projectId: string;
  name: string;
  language: string | null;
  framework: string | null;
  path: string | null;
  /** Names it had before a rename; logs and alerts sent under them still match it. */
  previousNames: string[];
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
  recentEvents: RecentEvent[];
  trends: DashboardTrends;
}

/** Aggregates over every incident the caller can see. Days are UTC calendar days, oldest first, today last. */
export interface DashboardTrends {
  days: number;
  daily: { date: string; created: number; resolved: number }[];
  unresolvedBySeverity: { severity: Severity; count: number }[];
  unresolvedByProject: { projectId: string; name: string; origin: DataOrigin; count: number }[];
  /** True when demo or recorded incidents are among the aggregated records. */
  includesDemo: boolean;
}

export type InvestigationStatus = "Queued" | "Running" | "Completed" | "Failed";
export type JobStatus = "Queued" | "Running" | "Succeeded" | "Failed" | "DeadLettered";

export interface Investigation {
  id: string;
  projectId: string;
  incidentId: string;
  status: InvestigationStatus;
  modelOrigin: DataOrigin;
  createdAt: string;
  completedAt: string | null;
  jobStatus: JobStatus | null;
  jobAttempts: number;
  jobMaxAttempts: number;
  jobLastError: string | null;
}

/** Mirrors contracts/incident-event.schema.json. */
export interface IncidentEvent {
  schemaVersion: 1;
  id: string;
  sequence: number;
  projectId: string;
  incidentId: string;
  investigationId: string | null;
  type: string;
  payload: Record<string, unknown>;
  origin: DataOrigin;
  createdAt: string;
}

export interface RecentEvent {
  id: string;
  sequence: number;
  type: string;
  incidentId: string;
  investigationId: string;
  origin: DataOrigin;
  createdAt: string;
  incidentTitle: string;
}

/** Mirrors contracts/evidence-item.schema.json. */
export interface Evidence {
  schemaVersion: 1;
  id: string;
  investigationId: string;
  type: "Log" | "Commit" | "SourceFile" | "Analyzer" | "Reproduction" | "Other" | "Metric" | "Deployment";
  provider: string;
  sourceRef: string | null;
  title: string;
  summary: string;
  occurredAt: string | null;
  collectedAt: string;
  excerpt: string | null;
  metadata: Record<string, unknown>;
  reliability: number;
  reliabilityNotes: string | null;
  origin: DataOrigin;
}

export interface Hypothesis {
  id: string;
  investigationId: string;
  rank: number;
  kind: string;
  explanation: string;
  /** Heuristic ranking value. Never a probability. */
  investigativeScore: number;
  scoreRationale: string;
  status: "Proposed" | "Supported" | "Challenged" | "Rejected";
  affectedServices: string[];
  verificationPlan: string[];
  critique: string[];
  missingEvidence: string[];
  supportingEvidenceIds: string[];
  contradictingEvidenceIds: string[];
  origin: DataOrigin;
  /** A person's verdict: "Confirmed" (this was the cause) or "Rejected". */
  feedback: { verdict: "Confirmed" | "Rejected"; note: string | null; givenBy: string | null; givenAt: string } | null;
}

/** GET /api/v1/insights/accuracy */
export interface Accuracy {
  judged: number;
  topHypothesisConfirmed: number;
  confirmedInTopThree: number;
  noneConfirmed: number;
}
export interface Approval {
  id: string;
  projectId: string;
  incidentId: string;
  incidentTitle: string;
  investigationId: string | null;
  actionType: string;
  destination: string;
  reason: string;
  risk: string;
  payload: Record<string, unknown>;
  status: "Pending" | "Approved" | "Rejected" | "Executed" | "ExecutionFailed" | "NotExecuted";
  requestedBy: string | null;
  requestedAt: string;
  decidedBy: string | null;
  decidedAt: string | null;
  decisionNote: string | null;
  executionResult: string | null;
  externalUrl: string | null;
  executedAt: string | null;
  origin: DataOrigin;
  requiredApprovals: number;
  /** While waiting: the approvals that count so far. Afterwards: everyone who approved. */
  approvals: { userId: string; name: string; note: string | null; at: string }[];
  /** Active owners who may approve this action. */
  eligibleApprovers: number;
  requestedByName: string | null;
  /** Why the signed-in person cannot approve this waiting action, apart from not being an owner. */
  viewerBlocked: "proposer" | "editor" | "approved" | null;
  /** Goes up with each edit of the text. Approving names the version that was read. */
  version: number;
  edits: { version: number; userId: string; name: string; at: string }[];
  /** The text as first proposed; null when it was never edited. */
  originalPayload: Record<string, unknown> | null;
  viewerCanEdit: boolean;
}

/** Lowercase level names used by log ingestion and the detection endpoints. */
export type DetectionLevel = "warn" | "error" | "fatal";

/** A project's log detection settings. `updatedAt` is null while the project still uses the defaults. */
export interface DetectionSettings {
  enabled: boolean;
  minimumLevel: DetectionLevel;
  threshold: number;
  windowMinutes: number;
  lookBackHours: number;
  cooldownMinutes: number;
  updatedAt: string | null;
  updatedBy: string | null;
}

export type LookBackState = "NotStarted" | "Skipped" | "Running" | "Completed" | "Stopped" | "Failed";

/** Progress of the one-time scan over logs stored before detection was turned on. */
export interface LookBackStatus {
  state: LookBackState;
  due: boolean;
  from: string | null;
  until: string | null;
  scanned: number;
  opened: number;
}

/** What the log detector did for a project. A detector that never ran has zeros and `lastRunAt` null. */
export interface DetectorStatus {
  lastRunAt: string | null;
  lastSuccessAt: string | null;
  nextRunAt: string | null;
  recordsScannedLast: number;
  recordsScannedTotal: number;
  incidentsOpenedLast: number;
  incidentsOpenedTotal: number;
  burstsLinkedLast: number;
  burstsLinkedTotal: number;
  burstsLimitedLast: number;
  burstsLimitedTotal: number;
  pending: boolean;
  lastError: string | null;
  lastErrorAt: string | null;
  lookBack: LookBackStatus;
}

/** Response of GET and PUT /projects/{id}/detection/settings. */
export interface DetectionOverview {
  settings: DetectionSettings;
  status: DetectorStatus;
}

export type DetectionOutcome = "Opened" | "LinkedOpen" | "LinkedResolved" | "NotOpenedLimit";

/** One burst the detector found and the incident it opened or linked to (null when not opened). */
export interface DetectionRecord {
  id: string;
  incidentId: string | null;
  service: string;
  messagePattern: string;
  windowStart: string;
  windowEnd: string;
  windowMinutes: number;
  threshold: number;
  recordCount: number;
  highestLevel: string;
  firstLoggedAt: string;
  lastLoggedAt: string;
  outcome: DetectionOutcome;
  fromLookBack: boolean;
  origin: DataOrigin;
  createdAt: string;
}

/** A stored log record that formed a burst. The message is redacted by the API. */
export interface MatchingLogRecord {
  id: string;
  loggedAt: string;
  level: string;
  service: string;
  message: string;
  origin: DataOrigin;
}

export type ModelProviderKind = "openai-compatible" | "anthropic" | "azure-openai" | "bedrock" | "vertex";

/** GET /api/v1/admin/model. Source "database" means saved on the Settings page; "environment" means HAUNTOPS_MODEL_*. */
export interface ModelSettings {
  source: "database" | "environment";
  mode: "replay" | "live";
  provider: ModelProviderKind | string;
  model: string | null;
  endpoint: string | null;
  apiVersion: string | null;
  keyConfigured: boolean;
  keyHint: string | null;
  status: "NotTested" | "Connected" | "Failed" | null;
  lastCheckResult: string | null;
  lastCheckedAt: string | null;
  updatedAt: string | null;
  credentialStorageAvailable: boolean;
  credentialStorageProblem: string | null;
  environment: { mode: "replay" | "live"; provider: string; model: string | null; endpoint: string | null; keyConfigured: boolean | null };
  /** Model profiles tried in this order when the installation's (or a project's) model cannot answer. */
  fallbackProfileIds: string[];
  /** Prices per million tokens; null leaves the cost of calls unknown. */
  inputPricePerMillion: number | null;
  outputPricePerMillion: number | null;
}

/** GET /api/v1/admin/model/profiles: a named model with its own provider, key and prices. The key is never returned. */
export interface ModelProfile {
  id: string;
  name: string;
  provider: ModelProviderKind | string;
  model: string;
  endpoint: string | null;
  apiVersion: string | null;
  keyConfigured: boolean;
  keyHint: string | null;
  inputPricePerMillion: number | null;
  outputPricePerMillion: number | null;
  status: "NotTested" | "Connected" | "Failed";
  lastCheckResult: string | null;
  lastCheckedAt: string | null;
  updatedAt: string;
  projectCount: number;
  isFallback: boolean;
}

/** GET /api/v1/model/profiles: names only, for project owners choosing a model. */
export interface ModelProfileName {
  id: string;
  name: string;
}

export interface UsageNumbers {
  calls: number;
  inputTokens: number;
  outputTokens: number;
  /** Null when no call in the group has a known cost. */
  cost: number | null;
  callsWithoutCost: number;
}

/** GET /api/v1/admin/model/usage and /api/v1/projects/{id}/model/usage. */
export interface UsageReport {
  days: number;
  since: string;
  totals: UsageNumbers;
  byModel: (UsageNumbers & { provider: string; model: string; profileName: string | null })[];
  byProject: (UsageNumbers & { projectId: string; projectName: string })[];
}

export interface IncidentComment {
  id: string;
  authorId: string | null;
  authorName: string | null;
  body: string;
  createdAt: string;
  canDelete: boolean;
}

/** GET /api/v1/account/api-keys. The key itself is only in CreatedApiKey, once. */
export interface ApiKey {
  id: string;
  name: string;
  /** The first 8 characters after "hok_". */
  prefix: string;
  scope: "read" | "write";
  createdAt: string;
  lastUsedAt: string | null;
  expiresAt: string | null;
}

export interface CreatedApiKey {
  key: ApiKey;
  token: string;
}

/** GET /api/v1/incidents/{id}/report/revisions: edits newest first, then the generated version (id null). */
export interface ReportRevision {
  id: string | null;
  editedBy: string | null;
  editedAt: string;
  length: number;
}

/** GET /api/v1/notifications. */
export interface AppNotification {
  id: string;
  kind: "investigation.completed" | "investigation.failed" | "approval.waiting" | "job.dead_lettered" | string;
  title: string;
  body: string;
  /** A path in the web app. */
  link: string;
  projectId: string | null;
  incidentId: string | null;
  createdAt: string;
  readAt: string | null;
}

export interface NotificationList {
  unread: number;
  items: AppNotification[];
}

export interface AccountNotificationSettings {
  email: boolean;
  /** SMTP is configured on this installation. */
  emailAvailable: boolean;
}

export interface ProjectNotificationSettings {
  slack: boolean;
  /** The project has a Slack integration. */
  slackAvailable: boolean;
}
