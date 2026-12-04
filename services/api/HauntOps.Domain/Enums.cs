namespace HauntOps.Domain;

// Enums are stored as text so the Python worker can read and write them without a mapping table.

public enum ProjectRole { Owner, Member }

public enum IncidentSeverity { Low, Medium, High, Critical }

public enum IncidentStatus { Open, Investigating, Resolved }

public enum InvestigationStatus { Queued, Running, Completed, Failed }

public enum JobStatus { Queued, Running, Succeeded, Failed, DeadLettered }

public enum AgentRunStatus { Running, Completed, Failed, Unavailable }

public enum EvidenceType { Log, Commit, SourceFile, Analyzer, Reproduction, Other }

public enum HypothesisStatus { Proposed, Supported, Challenged, Rejected }

public enum EvidenceRelation { Supporting, Contradicting }

/// <summary>
/// Pending: waiting for an owner. Approved: approved and being executed. Rejected: never executed.
/// Executed / ExecutionFailed: the external call was made and succeeded or failed. NotExecuted: approved, but the
/// integration is not configured, so nothing was sent.
/// </summary>
public enum ApprovalStatus { Pending, Approved, Rejected, Executed, ExecutionFailed, NotExecuted }

/// <summary>Where a project's repository lives. Local repositories are only set up by the demo profile.</summary>
public enum RepositoryKind { None, Local, GitHub, Unsupported }

public enum DiscoveryStatus { Queued, Running, Completed, Failed }

/// <summary>Outcome of one sandbox test run. Unreachable: the sandbox did not answer, so nothing ran.</summary>
public enum TestRunStatus { Passed, Failed, Error, TimedOut, Rejected, Unreachable }

public enum IntegrationKind { GitHub, Jira, Slack }

/// <summary>Connected: the last test call succeeded. Failed: it did not. NotTested: saved but never checked.</summary>
public enum IntegrationStatus { NotTested, Connected, Failed }

// Not named LogLevel, which would clash with Microsoft.Extensions.Logging.LogLevel.
public enum LogSeverity { Trace, Debug, Info, Warn, Error, Fatal }

/// <summary>Where the data in a record came from. Anything but Live must be labelled in the UI.</summary>
public enum DataOrigin { Live, Demo, Recorded }
