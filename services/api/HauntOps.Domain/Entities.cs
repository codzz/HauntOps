namespace HauntOps.Domain;

public class User
{
    public Guid Id { get; set; }
    public string Email { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    /// <summary>Administrators manage users and operations. The first one is created by first-run setup.</summary>
    public bool IsAdmin { get; set; }
    public DataOrigin Origin { get; set; } = DataOrigin.Live;
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Copied into the session cookie at sign-in. Changing it (for example on a password change) ends every other session.</summary>
    public string SessionStamp { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>A disabled user cannot sign in, and their sessions end. Their history (audit, approvals) stays.</summary>
    public bool IsDisabled { get; set; }
    /// <summary>Also send this user's notifications by email (when SMTP is configured). Off by default.</summary>
    public bool EmailNotifications { get; set; }
    /// <summary>Set when an administrator chose the password (new account or reset); cleared when the user changes it.</summary>
    public bool MustChangePassword { get; set; }
    /// <summary>The authenticator secret, encrypted with SecretProtector. Set during enrolment, before it is enabled.</summary>
    public string? TotpSecret { get; set; }
    /// <summary>When two-step sign-in was turned on; null while it is off.</summary>
    public DateTimeOffset? TotpEnabledAt { get; set; }
    /// <summary>The last time step whose code was accepted, so a code works once.</summary>
    public long TotpLastStep { get; set; }
    /// <summary>SHA-256 hashes of the unused recovery codes.</summary>
    public List<string> RecoveryCodeHashes { get; set; } = [];
}

public class Project
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    /// <summary>For GitHub, an https URL. For Local, "local:&lt;name&gt;" under the worker's configured repository root.</summary>
    public string? RepositoryUrl { get; set; }
    public RepositoryKind RepositoryKind { get; set; } = RepositoryKind.None;
    public string DefaultBranch { get; set; } = "main";
    public DataOrigin Origin { get; set; } = DataOrigin.Live;
    public DateTimeOffset? LastDiscoveryAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>New incidents start an investigation by themselves. Off by default: in live mode that sends incident text to the model.</summary>
    public bool AutoInvestigate { get; set; }
    /// <summary>When auto-investigate was turned on: only incidents created after it are picked up.</summary>
    public DateTimeOffset? AutoInvestigateSince { get; set; }
    /// <summary>The owner who turned it on; recorded as the requester of automatic investigations.</summary>
    public Guid? AutoInvestigateBy { get; set; }
    /// <summary>How many automatic investigations may be queued or running at once. Investigations a person starts are never limited.</summary>
    public int AutoInvestigateLimit { get; set; } = DefaultAutoInvestigateLimit;
    public const int DefaultAutoInvestigateLimit = 3;
    public const int MaxAutoInvestigateLimit = 20;
    /// <summary>Outside actions need two different owners to approve, neither of them the person who proposed it. Off by default.</summary>
    public bool TwoApprovers { get; set; }
    /// <summary>The model profile this project's investigations use; null uses the installation model.</summary>
    public Guid? ModelProfileId { get; set; }
}

/// <summary>Grants a user access to a project. Every project-scoped query goes through this.</summary>
public class ProjectMember
{
    public Guid ProjectId { get; set; }
    public Guid UserId { get; set; }
    public ProjectRole Role { get; set; }
}

public class ProjectService
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public string Name { get; set; } = "";
    public string? Language { get; set; }
    public string? Framework { get; set; }
    public string? Path { get; set; }
    /// <summary>Names the service had before it was renamed, newest last. Logs and alerts stored under them still match it.</summary>
    public List<string> PreviousNames { get; set; } = [];

    /// <summary>True when the name is the service's name or one it had before.</summary>
    public bool Answers(string? name) => name is { Length: > 0 } && (Name == name || PreviousNames.Contains(name));
}

public class Incident
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid? ServiceId { get; set; }
    /// <summary>The project member working on the incident, if anyone.</summary>
    public Guid? AssigneeId { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public IncidentSeverity Severity { get; set; }
    public IncidentStatus Status { get; set; } = IncidentStatus.Open;
    public string Source { get; set; } = "manual";
    public DataOrigin Origin { get; set; } = DataOrigin.Live;
    public DateTimeOffset? OccurredAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string? IdempotencyKey { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public string? ResolutionNote { get; set; }
    /// <summary>Set when the incident was not investigated automatically: the project's limit that was reached at the time.</summary>
    public int? AutoInvestigateSkippedAtLimit { get; set; }
}

public class Investigation
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid IncidentId { get; set; }
    public InvestigationStatus Status { get; set; } = InvestigationStatus.Queued;
    /// <summary>Live when a real model ran, Recorded when a stored model run was replayed.</summary>
    public DataOrigin ModelOrigin { get; set; } = DataOrigin.Recorded;
    /// <summary>Started by auto-investigate rather than by a person. Only these count towards the project's limit.</summary>
    public bool Automatic { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

public class InvestigationJob
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid InvestigationId { get; set; }
    public JobStatus Status { get; set; } = JobStatus.Queued;
    public int Attempts { get; set; }
    public int MaxAttempts { get; set; } = 3;
    public DateTimeOffset AvailableAt { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public string? LockedBy { get; set; }
    public string? LastError { get; set; }
    public string IdempotencyKey { get; set; } = "";
    /// <summary>JSON document validated against contracts/ in Task 4.</summary>
    public string Payload { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class AgentRun
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid InvestigationId { get; set; }
    public string AgentName { get; set; } = "";
    public AgentRunStatus Status { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? Output { get; set; }
    public string? Error { get; set; }
}

public class Evidence
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid IncidentId { get; set; }
    public Guid InvestigationId { get; set; }
    public EvidenceType Type { get; set; }
    public string Provider { get; set; } = "";
    public string? SourceRef { get; set; }
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public DateTimeOffset? OccurredAt { get; set; }
    public DateTimeOffset CollectedAt { get; set; }
    public string? Excerpt { get; set; }
    public string Metadata { get; set; } = "{}";
    /// <summary>0 to 1 weight used by the investigative score. Not a probability.</summary>
    public decimal Reliability { get; set; }
    public string? ReliabilityNotes { get; set; }
    public DataOrigin Origin { get; set; } = DataOrigin.Live;
}

public class Hypothesis
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid InvestigationId { get; set; }
    public int Rank { get; set; }
    public string Explanation { get; set; } = "";
    /// <summary>Heuristic investigative score. Never a probability.</summary>
    public decimal InvestigativeScore { get; set; }
    public string ScoreRationale { get; set; } = "";
    public HypothesisStatus Status { get; set; } = HypothesisStatus.Proposed;
    public string AffectedServices { get; set; } = "[]";
    public string VerificationPlan { get; set; } = "[]";
    /// <summary>code_change, other_change, deployment or outside_repository (contracts/analyst-critic-output.schema.json).</summary>
    public string Kind { get; set; } = "";
    /// <summary>JSON array of the critic's objections.</summary>
    public string Critique { get; set; } = "[]";
    /// <summary>JSON array of evidence that would confirm or refute the hypothesis but was not available.</summary>
    public string MissingEvidence { get; set; } = "[]";
    public DataOrigin Origin { get; set; } = DataOrigin.Live;
}

public class HypothesisEvidence
{
    public Guid HypothesisId { get; set; }
    public Guid EvidenceId { get; set; }
    public EvidenceRelation Relation { get; set; }
}

public class IncidentEvent
{
    public Guid Id { get; set; }
    /// <summary>Database-generated, strictly increasing. Clients order and resume by this value.</summary>
    public long Sequence { get; set; }
    public Guid ProjectId { get; set; }
    public Guid IncidentId { get; set; }
    public Guid? InvestigationId { get; set; }
    public string Type { get; set; } = "";
    public string Payload { get; set; } = "{}";
    public DataOrigin Origin { get; set; } = DataOrigin.Live;
    public DateTimeOffset CreatedAt { get; set; }
}

public class IncidentReport
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid IncidentId { get; set; }
    public Guid InvestigationId { get; set; }
    public string Markdown { get; set; } = "";
    public string Content { get; set; } = "{}";
    public DataOrigin Origin { get; set; } = DataOrigin.Recorded;
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>An edit of a report's Markdown. The report's own Markdown and Content stay as the worker generated them.</summary>
public class ReportRevision
{
    public Guid Id { get; set; }
    public Guid ReportId { get; set; }
    public Guid ProjectId { get; set; }
    public string Markdown { get; set; } = "";
    public Guid? EditedBy { get; set; }
    /// <summary>The editor's name at the time, so the history stays readable after the account changes.</summary>
    public string EditedByName { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public class Approval
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid IncidentId { get; set; }
    /// <summary>The investigation whose report the action carries, if any. Approval events appear in its timeline.</summary>
    public Guid? InvestigationId { get; set; }
    public string ActionType { get; set; } = "";
    public string Destination { get; set; } = "";
    /// <summary>Hash of the address the action was proposed for; null when no usable integration existed then.</summary>
    public string? DestinationFingerprint { get; set; }
    public string Reason { get; set; } = "";
    public string Risk { get; set; } = "";
    public string Payload { get; set; } = "{}";
    /// <summary>Goes up by one with each edit of the text. An approval names the version its approver read.</summary>
    public int Version { get; set; } = 1;
    public ApprovalStatus Status { get; set; } = ApprovalStatus.Pending;
    /// <summary>1, or 2 when the project needed two approvers while the action was waiting. Never lowered again.</summary>
    public int RequiredApprovals { get; set; } = 1;
    public Guid? RequestedBy { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public Guid? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? DecisionNote { get; set; }
    /// <summary>For example "not executed: integration not configured". Never a simulated success.</summary>
    public string? ExecutionResult { get; set; }
    /// <summary>Link to what the action created (for example the Jira issue), when the provider returned one.</summary>
    public string? ExternalUrl { get; set; }
    public DateTimeOffset? ExecutedAt { get; set; }
    public DataOrigin Origin { get; set; } = DataOrigin.Live;
}

/// <summary>One change to a waiting action's text. It keeps the text it replaced, so the first edit holds the original.</summary>
public class ApprovalEdit
{
    public Guid ApprovalId { get; set; }
    /// <summary>The version this edit produced; the first edit is version 2.</summary>
    public int Version { get; set; }
    public Guid UserId { get; set; }
    public string PreviousPayload { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>One owner's approval of an action. The key allows one per person and action.</summary>
public class ApprovalVote
{
    public Guid ApprovalId { get; set; }
    public Guid UserId { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// Append-only audit record. A database trigger rejects UPDATE and DELETE on audit_events, so entries cannot be
/// changed after they are written. No foreign keys, so deleting a user or project never rewrites history.
/// </summary>
public class AuditEvent
{
    public long Id { get; set; }
    public Guid? ProjectId { get; set; }
    public Guid? ActorId { get; set; }
    /// <summary>Email at the time of the action, so the record stays readable if the account changes.</summary>
    public string? ActorEmail { get; set; }
    public string Action { get; set; } = "";
    public string TargetType { get; set; } = "";
    public string? TargetId { get; set; }
    /// <summary>JSON details. Never contains credentials.</summary>
    public string Details { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>One run of project discovery (languages, frameworks, build and test tools). Processed by the worker.</summary>
public class ProjectDiscoveryRecord
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public DiscoveryStatus Status { get; set; } = DiscoveryStatus.Queued;
    public Guid? RequestedBy { get; set; }
    public int Attempts { get; set; }
    public string? LockedBy { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public string? CommitSha { get; set; }
    /// <summary>JSON matching contracts/discovery-result.schema.json once completed.</summary>
    public string? Result { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

/// <summary>
/// One execution of a repository's own tests in the sandbox, written by the worker's test runner stage.
/// Rows record real executions only; a run that could not start is stored with its status and reason.
/// </summary>
public class TestRun
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid InvestigationId { get; set; }
    public string CommitSha { get; set; } = "";
    /// <summary>"suspect" or "parent".</summary>
    public string Role { get; set; } = "";
    public string Runner { get; set; } = "";
    public string Target { get; set; } = "";
    public TestRunStatus Status { get; set; }
    public int? ExitCode { get; set; }
    public int DurationMs { get; set; }
    public int? Passed { get; set; }
    public int? Failed { get; set; }
    public int? Skipped { get; set; }
    public int? Total { get; set; }
    /// <summary>JSON array of failed test names.</summary>
    public string FailedTests { get; set; } = "[]";
    /// <summary>Last part of the test output. Untrusted content, redacted by the worker.</summary>
    public string OutputTail { get; set; } = "";
    /// <summary>JSON array of limitation strings.</summary>
    public string Limitations { get; set; } = "[]";
    public DataOrigin Origin { get; set; } = DataOrigin.Live;
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// A project's connection to an external system. The credential is stored only as AES-GCM ciphertext
/// (SecretProtector); APIs return its last four characters at most.
/// </summary>
public class Integration
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public IntegrationKind Kind { get; set; }
    /// <summary>JSON with the non-secret settings of the kind (site URL, project key, channel label).</summary>
    public string Config { get; set; } = "{}";
    public string? SecretCiphertext { get; set; }
    public string? SecretHint { get; set; }
    public IntegrationStatus Status { get; set; } = IntegrationStatus.NotTested;
    public DateTimeOffset? LastCheckedAt { get; set; }
    /// <summary>What the last connection test found. Never contains the credential.</summary>
    public string? LastCheckResult { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// A project token for log ingestion (structured JSON and OTLP). Only a SHA-256 hash of the token is stored;
/// the token itself is shown once, when it is created.
/// </summary>
/// <summary>Links an identity provider's account (issuer and subject) to a HauntOps user, for single sign-on.</summary>
public class ExternalLogin
{
    public Guid Id { get; set; }
    public string Issuer { get; set; } = "";
    public string Subject { get; set; } = "";
    public Guid UserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public enum AccountTokenPurpose { PasswordReset, Invitation, EmailChange }

/// <summary>
/// A single-use link for password reset, invitation or email change. Only a SHA-256 hash of the token is stored; the
/// token itself is in the link. Email is the address the link was issued for (the invited or the new address).
/// </summary>
public class AccountToken
{
    public Guid Id { get; set; }
    public AccountTokenPurpose Purpose { get; set; }
    public Guid? UserId { get; set; }
    public string Email { get; set; } = "";
    /// <summary>Purpose-specific details as JSON (for example the session stamp a reset was issued against).</summary>
    public string? PayloadJson { get; set; }
    public string TokenHash { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class ApiToken
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>The first characters of the token, so people can tell tokens apart. Not enough to use it.</summary>
    public string Prefix { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

/// <summary>The HMAC signing secret of a project's alert webhook, encrypted with SecretProtector.</summary>
/// <summary>Bearer token for the Alertmanager and Grafana receivers, one per project. Only its hash is stored.</summary>
public class AlertToken
{
    public Guid ProjectId { get; set; }
    public string TokenHash { get; set; } = "";
    public string Hint { get; set; } = "";
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
}

public class WebhookSecret
{
    public Guid ProjectId { get; set; }
    public string Ciphertext { get; set; } = "";
    public string Hint { get; set; } = "";
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
}

/// <summary>A structured log record received through the log ingestion API (contracts/log-ingest-request.schema.json).</summary>
public class LogRecord
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    /// <summary>Name of the log stream or file the record came from.</summary>
    public string Source { get; set; } = "";
    /// <summary>The sender's own id for the record. Used to skip duplicates on re-ingestion.</summary>
    public string? SourceRecordId { get; set; }
    public DateTimeOffset LoggedAt { get; set; }
    public LogSeverity Level { get; set; }
    public string Service { get; set; } = "";
    public string Message { get; set; } = "";
    public string? RequestId { get; set; }
    public string? TraceId { get; set; }
    public string Attributes { get; set; } = "{}";
    public DataOrigin Origin { get; set; } = DataOrigin.Live;
    public DateTimeOffset IngestedAt { get; set; }
    /// <summary>
    /// True when the worker read the record from a connected log source (Loki, Elastic, Azure Monitor) during an
    /// investigation. Detection ignores pulled records, so an investigation never opens incidents from its own reads.
    /// </summary>
    public bool Pulled { get; set; }
}

/// <summary>
/// A project's settings for opening incidents from stored log records. A project without a row uses the defaults
/// below; the row is created the first time an owner saves.
/// </summary>
public class DetectionSettings
{
    public Guid ProjectId { get; set; }
    public bool Enabled { get; set; }
    /// <summary>Warn, Error or Fatal. Records at or above this level are counted.</summary>
    public LogSeverity MinimumLevel { get; set; } = LogSeverity.Error;
    /// <summary>Matching records in one window that make a burst, 2 to 10000.</summary>
    public int Threshold { get; set; } = 10;
    /// <summary>Length of the fixed UTC-aligned window, 1 to 60.</summary>
    public int WindowMinutes { get; set; } = 5;
    /// <summary>How far back the one-time scan reaches when detection is turned on, 0 to 168. 0 skips the scan.</summary>
    public int LookBackHours { get; set; } = 24;
    /// <summary>Minutes after a detected incident is resolved during which new bursts link to it, 0 to 1440.</summary>
    public int CooldownMinutes { get; set; } = 30;
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
}

/// <summary>
/// The log detector's runtime state for one project: the worker's claim lease, the resume cursors and the
/// counters shown as the detector status. Written by the worker; created by the API when detection is turned on.
/// </summary>
public class DetectorState
{
    public Guid ProjectId { get; set; }
    public string? LockedBy { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public DateTimeOffset NextRunAt { get; set; }
    /// <summary>Resume point over newly ingested records, ordered by (ingested_at, id).</summary>
    public DateTimeOffset? LiveCursorIngestedAt { get; set; }
    public Guid? LiveCursorId { get; set; }
    public LookBackState LookBackState { get; set; } = LookBackState.NotStarted;
    /// <summary>Set by the API when detection is turned on, so the next cycle starts the look-back scan.</summary>
    public bool LookBackDue { get; set; }
    /// <summary>The moment detection was turned on. The look-back covers records logged before it.</summary>
    public DateTimeOffset? LookBackUntil { get; set; }
    public DateTimeOffset? LookBackFrom { get; set; }
    /// <summary>Resume point of the look-back scan, ordered by (logged_at, id).</summary>
    public DateTimeOffset? LookBackCursorLoggedAt { get; set; }
    public Guid? LookBackCursorId { get; set; }
    public DateTimeOffset? LastRunAt { get; set; }
    public DateTimeOffset? LastSuccessAt { get; set; }
    public long RecordsScannedLast { get; set; }
    public long RecordsScannedTotal { get; set; }
    public int IncidentsOpenedLast { get; set; }
    public long IncidentsOpenedTotal { get; set; }
    public int BurstsLinkedLast { get; set; }
    public long BurstsLinkedTotal { get; set; }
    /// <summary>Bursts not opened as incidents because the per-cycle limit was reached.</summary>
    public int BurstsLimitedLast { get; set; }
    public long BurstsLimitedTotal { get; set; }
    /// <summary>True when the last cycle stopped at its record or time cap with matching records left.</summary>
    public bool Pending { get; set; }
    /// <summary>Redacted, at most 1000 characters.</summary>
    public string? LastError { get; set; }
    public DateTimeOffset? LastErrorAt { get; set; }
    public long LookBackScanned { get; set; }
    public int LookBackOpened { get; set; }
}

/// <summary>
/// One burst found by the log detector: a service and message pattern that reached the threshold inside one window,
/// and the incident it opened or linked to. At most one per project, service, pattern and window.
/// </summary>
public class DetectionRecord
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    /// <summary>Null only when the outcome is NotOpenedLimit.</summary>
    public Guid? IncidentId { get; set; }
    public string Service { get; set; } = "";
    /// <summary>The log investigator's fingerprint of the message, redacted.</summary>
    public string MessagePattern { get; set; } = "";
    public DateTimeOffset WindowStart { get; set; }
    public DateTimeOffset WindowEnd { get; set; }
    /// <summary>The window length and threshold that applied when the burst was found.</summary>
    public int WindowMinutes { get; set; }
    public int Threshold { get; set; }
    public int RecordCount { get; set; }
    public LogSeverity HighestLevel { get; set; }
    public DateTimeOffset FirstLoggedAt { get; set; }
    public DateTimeOffset LastLoggedAt { get; set; }
    public LogDetectionOutcome Outcome { get; set; }
    /// <summary>True when the burst came from logs stored before detection was turned on.</summary>
    public bool FromLookBack { get; set; }
    /// <summary>Same as the incident's origin. Anything but Live is labelled in the UI.</summary>
    public DataOrigin Origin { get; set; } = DataOrigin.Live;
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Links a detection record to the stored log records that formed its burst. Stores no copy of the message.</summary>
public class DetectionRecordLog
{
    public Guid DetectionRecordId { get; set; }
    public Guid LogRecordId { get; set; }
}

public class OutboxMessage
{
    public Guid Id { get; set; }
    public Guid? ProjectId { get; set; }
    public string Type { get; set; } = "";
    public string Payload { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public int Attempts { get; set; }
    /// <summary>After a failed broadcast: not tried again before this time (backoff). Null: due now.</summary>
    public DateTimeOffset? NextAttemptAt { get; set; }
}

/// <summary>
/// The installation's model provider, chosen by an administrator in Settings. One row at most (Id 1). When there is no
/// row, the worker uses the HAUNTOPS_MODEL_* environment settings. The API key is encrypted like integration
/// credentials and is never returned.
/// </summary>
/// <summary>What a model is reached by: shared by the installation model and model profiles.</summary>
public interface IModelTarget
{
    string Provider { get; }
    string Model { get; }
    string? Endpoint { get; }
    string? ApiVersion { get; }
}

/// <summary>
/// A named model administrators define: for a project's own model and as a fallback. Always live. The key is encrypted
/// with SecretProtector (associated data "model-profile:{Id}").
/// </summary>
public class ModelProfile : IModelTarget
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Provider { get; set; } = "openai-compatible";
    public string Model { get; set; } = "";
    public string? Endpoint { get; set; }
    public string? ApiVersion { get; set; }
    public string? SecretCiphertext { get; set; }
    public string? SecretHint { get; set; }
    /// <summary>Price per million input and output tokens, as entered by an administrator. Null: cost unknown.</summary>
    public decimal? InputPricePerMillion { get; set; }
    public decimal? OutputPricePerMillion { get; set; }
    public IntegrationStatus Status { get; set; } = IntegrationStatus.NotTested;
    public string? LastCheckResult { get; set; }
    public DateTimeOffset? LastCheckedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>One successful model call, written by the worker: tokens and, when prices are known, cost.</summary>
public class ModelUsage
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid? InvestigationId { get; set; }
    public string Agent { get; set; } = "";
    public string Provider { get; set; } = "";
    public string Model { get; set; } = "";
    /// <summary>The profile's name, or null for the installation model.</summary>
    public string? ProfileName { get; set; }
    public int? InputTokens { get; set; }
    public int? OutputTokens { get; set; }
    public decimal? Cost { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class ModelSettings : IModelTarget
{
    public const int SingletonId = 1;
    public int Id { get; set; } = SingletonId;
    /// <summary>"replay" or "live".</summary>
    public string Mode { get; set; } = "replay";
    /// <summary>"openai-compatible", "anthropic" or "azure-openai".</summary>
    public string Provider { get; set; } = "openai-compatible";
    /// <summary>Model name; for Azure OpenAI the deployment name.</summary>
    public string Model { get; set; } = "";
    public string? Endpoint { get; set; }
    /// <summary>Azure OpenAI only.</summary>
    public string? ApiVersion { get; set; }
    public string? SecretCiphertext { get; set; }
    public string? SecretHint { get; set; }
    public IntegrationStatus Status { get; set; } = IntegrationStatus.NotTested;
    public string? LastCheckResult { get; set; }
    public DateTimeOffset? LastCheckedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    /// <summary>Model profiles tried in this order when the model in use is unavailable.</summary>
    public List<Guid> FallbackProfileIds { get; set; } = [];
    public decimal? InputPricePerMillion { get; set; }
    public decimal? OutputPricePerMillion { get; set; }
}

/// <summary>
/// The worker's last sign of life, written by the worker every half minute, read by the administrators' status page.
/// One row per worker process.
/// </summary>
public class WorkerHeartbeat
{
    public string WorkerId { get; set; } = "";
    public string Version { get; set; } = "";
    /// <summary>"live" or "replay": what the worker would use for the next job.</summary>
    public string ModelMode { get; set; } = "";
    /// <summary>Null when no sandbox is configured; otherwise whether its health check answered.</summary>
    public bool? SandboxReachable { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset SeenAt { get; set; }
}

/// <summary>
/// A person's verdict on a hypothesis: it was the cause, or it was not. One verdict per hypothesis (the latest wins).
/// Kept apart from the worker's hypotheses so the investigation output itself never changes. Feeds the accuracy figure.
/// </summary>
public class HypothesisFeedback
{
    public Guid HypothesisId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid InvestigationId { get; set; }
    /// <summary>"Confirmed" (this was the cause) or "Rejected" (it was not).</summary>
    public string Verdict { get; set; } = "";
    public string? Note { get; set; }
    public Guid? GivenBy { get; set; }
    public DateTimeOffset GivenAt { get; set; }
}

/// <summary>A note on an incident by a project member: what was tried, who was told, what is next.</summary>
public class IncidentComment
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid IncidentId { get; set; }
    public Guid? AuthorId { get; set; }
    public string Body { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// A personal API key ("hok_…"). Only the SHA-256 hash is stored. It authenticates as its owner with the owner's project
/// access; Scope "read" allows GET and HEAD only.
/// </summary>
public class ApiKey
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>The first 8 characters after "hok_", to recognise the key in the list.</summary>
    public string Prefix { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public string Scope { get; set; } = ApiKeyScopes.Read;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public static class ApiKeyScopes
{
    public const string Read = "read";
    public const string Write = "write";
}

/// <summary>An in-app notification for one user. Carries a title, the project's name and a link: never investigation text.</summary>
public class Notification
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid? ProjectId { get; set; }
    public Guid? IncidentId { get; set; }
    /// <summary>investigation.completed, investigation.failed, approval.waiting or job.dead_lettered.</summary>
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    /// <summary>A path in the web app, such as /incidents/{id}.</summary>
    public string Link { get; set; } = "";
    /// <summary>Identifies what caused it (an event, approval or job id), so one cause notifies each person once.</summary>
    public string SourceKey { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
}

/// <summary>An email or Slack message to send for notifications. Claimed with SKIP LOCKED, so it is sent once.</summary>
public class NotificationDelivery
{
    public Guid Id { get; set; }
    /// <summary>email or slack.</summary>
    public string Channel { get; set; } = "";
    public Guid? NotificationId { get; set; }
    public Guid? ProjectId { get; set; }
    public string? ToAddress { get; set; }
    public string Subject { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    /// <summary>A delivery pass is sending it until then; another pass leaves it alone (or takes over after a crash).</summary>
    public DateTimeOffset? ClaimedUntil { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public string? LastError { get; set; }
}

/// <summary>A project's notification switches. Slack uses the project's Slack integration.</summary>
public class ProjectNotificationSettings
{
    public Guid ProjectId { get; set; }
    public bool SlackEnabled { get; set; }
    public Guid? UpdatedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>How far the notification dispatcher has read (one row). Locked while a pass runs.</summary>
public class NotificationCursor
{
    public const int SingletonId = 1;
    public int Id { get; set; } = SingletonId;
    public long LastSequence { get; set; }
    public DateTimeOffset LastJobCheck { get; set; }
}
