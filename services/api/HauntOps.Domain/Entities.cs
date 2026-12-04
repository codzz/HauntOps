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
}

public class Incident
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid? ServiceId { get; set; }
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
}

public class Investigation
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid IncidentId { get; set; }
    public InvestigationStatus Status { get; set; } = InvestigationStatus.Queued;
    /// <summary>Live when a real model ran, Recorded when a stored model run was replayed.</summary>
    public DataOrigin ModelOrigin { get; set; } = DataOrigin.Recorded;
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

public class Approval
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid IncidentId { get; set; }
    /// <summary>The investigation whose report the action carries, if any. Approval events appear in its timeline.</summary>
    public Guid? InvestigationId { get; set; }
    public string ActionType { get; set; } = "";
    public string Destination { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Risk { get; set; } = "";
    public string Payload { get; set; } = "{}";
    public ApprovalStatus Status { get; set; } = ApprovalStatus.Pending;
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
}
