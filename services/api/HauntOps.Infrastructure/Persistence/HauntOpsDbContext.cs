using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Infrastructure.Persistence;

public class HauntOpsDbContext(DbContextOptions<HauntOpsDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();
    public DbSet<ProjectService> ProjectServices => Set<ProjectService>();
    public DbSet<Incident> Incidents => Set<Incident>();
    public DbSet<Investigation> Investigations => Set<Investigation>();
    public DbSet<InvestigationJob> InvestigationJobs => Set<InvestigationJob>();
    public DbSet<AgentRun> AgentRuns => Set<AgentRun>();
    public DbSet<Evidence> Evidence => Set<Evidence>();
    public DbSet<Hypothesis> Hypotheses => Set<Hypothesis>();
    public DbSet<HypothesisEvidence> HypothesisEvidence => Set<HypothesisEvidence>();
    public DbSet<IncidentEvent> IncidentEvents => Set<IncidentEvent>();
    public DbSet<IncidentReport> IncidentReports => Set<IncidentReport>();
    public DbSet<Approval> Approvals => Set<Approval>();
    public DbSet<ApprovalVote> ApprovalVotes => Set<ApprovalVote>();
    public DbSet<ApprovalEdit> ApprovalEdits => Set<ApprovalEdit>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<LogRecord> LogRecords => Set<LogRecord>();
    public DbSet<ProjectDiscoveryRecord> ProjectDiscoveryRecords => Set<ProjectDiscoveryRecord>();
    public DbSet<TestRun> TestRuns => Set<TestRun>();
    public DbSet<Integration> Integrations => Set<Integration>();
    public DbSet<ApiToken> ApiTokens => Set<ApiToken>();
    public DbSet<AccountToken> AccountTokens => Set<AccountToken>();
    public DbSet<ExternalLogin> ExternalLogins => Set<ExternalLogin>();
    public DbSet<ModelProfile> ModelProfiles => Set<ModelProfile>();
    public DbSet<ModelUsage> ModelUsage => Set<ModelUsage>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationDelivery> NotificationDeliveries => Set<NotificationDelivery>();
    public DbSet<ProjectNotificationSettings> ProjectNotificationSettings => Set<ProjectNotificationSettings>();
    public DbSet<NotificationCursor> NotificationCursors => Set<NotificationCursor>();
    public DbSet<ReportRevision> ReportRevisions => Set<ReportRevision>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<WebhookSecret> WebhookSecrets => Set<WebhookSecret>();
    public DbSet<AlertToken> AlertTokens => Set<AlertToken>();
    public DbSet<ModelSettings> ModelSettings => Set<ModelSettings>();
    public DbSet<WorkerHeartbeat> WorkerHeartbeats => Set<WorkerHeartbeat>();
    public DbSet<HypothesisFeedback> HypothesisFeedback => Set<HypothesisFeedback>();
    public DbSet<IncidentComment> IncidentComments => Set<IncidentComment>();
    public DbSet<DetectionSettings> DetectionSettings => Set<DetectionSettings>();
    public DbSet<DetectorState> DetectorStates => Set<DetectorState>();
    public DbSet<DetectionRecord> DetectionRecords => Set<DetectionRecord>();
    public DbSet<DetectionRecordLog> DetectionRecordLogs => Set<DetectionRecordLog>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        // Enums are stored as text so the Python worker needs no mapping table.
        b.Entity<User>(e =>
        {
            e.ToTable("users");
            e.HasKey(x => x.Id);
            e.Property(x => x.Email).HasMaxLength(320).IsRequired();
            e.HasIndex(x => x.Email).IsUnique();
            e.Property(x => x.DisplayName).HasMaxLength(200).IsRequired();
            e.Property(x => x.PasswordHash).IsRequired();
            // Existing rows get a random stamp, which signs out sessions created before the column existed.
            e.Property(x => x.SessionStamp).HasMaxLength(64).IsRequired().HasDefaultValueSql("md5(random()::text)");
            e.Property(x => x.Origin).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.TotpSecret).HasMaxLength(500);
            e.Property(x => x.RecoveryCodeHashes).HasDefaultValueSql("'{}'::text[]");
        });

        b.Entity<Project>(e =>
        {
            e.ToTable("projects", t => t.HasCheckConstraint("ck_projects_auto_investigate_limit",
                $"auto_investigate_limit BETWEEN 1 AND {Project.MaxAutoInvestigateLimit}"));
            e.Property(x => x.AutoInvestigateLimit).HasDefaultValue(Project.DefaultAutoInvestigateLimit);
            e.Property(x => x.TwoApprovers).HasDefaultValue(false);
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Description).HasMaxLength(4000);
            e.Property(x => x.RepositoryUrl).HasMaxLength(2000);
            e.Property(x => x.DefaultBranch).HasMaxLength(200).IsRequired();
            e.Property(x => x.RepositoryKind).HasConversion<string>().HasMaxLength(20).HasDefaultValue(RepositoryKind.None);
            e.Property(x => x.Origin).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => x.CreatedAt);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.AutoInvestigateBy).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<ModelProfile>().WithMany().HasForeignKey(x => x.ModelProfileId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<ProjectMember>(e =>
        {
            e.ToTable("project_members");
            e.HasKey(x => new { x.ProjectId, x.UserId });
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.UserId);
        });

        b.Entity<ProjectService>(e =>
        {
            e.ToTable("project_services");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.PreviousNames).HasDefaultValueSql("'{}'::text[]").IsRequired();
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.ProjectId, x.Name }).IsUnique();
        });

        b.Entity<Incident>(e =>
        {
            e.ToTable("incidents");
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(300).IsRequired();
            e.Property(x => x.Description).HasMaxLength(20000).IsRequired();
            e.Property(x => x.Severity).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Source).HasMaxLength(50).IsRequired();
            e.Property(x => x.Origin).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.IdempotencyKey).HasMaxLength(200);
            e.Property(x => x.ResolutionNote).HasMaxLength(4000);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ProjectService>().WithMany().HasForeignKey(x => x.ServiceId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.AssigneeId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.ProjectId, x.AssigneeId });
            e.HasIndex(x => new { x.ProjectId, x.ResolvedAt });
            e.HasIndex(x => new { x.ProjectId, x.Status });
            e.HasIndex(x => new { x.ProjectId, x.Severity });
            e.HasIndex(x => new { x.ProjectId, x.CreatedAt });
            e.HasIndex(x => new { x.ProjectId, x.IdempotencyKey }).IsUnique().HasFilter("idempotency_key IS NOT NULL");
        });

        b.Entity<Investigation>(e =>
        {
            e.ToTable("investigations");
            e.Property(x => x.Automatic).HasDefaultValue(false);
            e.HasKey(x => x.Id);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.ModelOrigin).HasConversion<string>().HasMaxLength(20);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Incident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.ProjectId, x.IncidentId });
            e.HasIndex(x => new { x.ProjectId, x.Status });
            // Idempotent enqueue: at most one queued or running investigation per incident, even under concurrent requests.
            e.HasIndex(x => x.IncidentId)
                .IsUnique()
                .HasFilter("status IN ('Queued', 'Running')")
                .HasDatabaseName("ux_investigations_one_active_per_incident");
        });

        b.Entity<InvestigationJob>(e =>
        {
            e.ToTable("investigation_jobs");
            e.HasKey(x => x.Id);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.LockedBy).HasMaxLength(200);
            e.Property(x => x.IdempotencyKey).HasMaxLength(200).IsRequired();
            e.Property(x => x.Payload).HasColumnType("jsonb");
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Investigation>().WithMany().HasForeignKey(x => x.InvestigationId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
            // Worker claim query: status = queued and available_at <= now, or expired lease.
            e.HasIndex(x => new { x.Status, x.AvailableAt });
            e.HasIndex(x => x.LeaseExpiresAt);
        });

        b.Entity<AgentRun>(e =>
        {
            e.ToTable("agent_runs");
            e.HasKey(x => x.Id);
            e.Property(x => x.AgentName).HasMaxLength(100).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Output).HasColumnType("jsonb");
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Investigation>().WithMany().HasForeignKey(x => x.InvestigationId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.InvestigationId);
        });

        b.Entity<Evidence>(e =>
        {
            e.ToTable("evidence");
            e.HasKey(x => x.Id);
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.Provider).HasMaxLength(100).IsRequired();
            e.Property(x => x.SourceRef).HasMaxLength(2000);
            e.Property(x => x.Title).HasMaxLength(500).IsRequired();
            e.Property(x => x.Summary).IsRequired();
            e.Property(x => x.Metadata).HasColumnType("jsonb");
            e.Property(x => x.Reliability).HasPrecision(3, 2);
            e.Property(x => x.Origin).HasConversion<string>().HasMaxLength(20);
            e.ToTable(t => t.HasCheckConstraint("ck_evidence_reliability", "reliability >= 0 AND reliability <= 1"));
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Incident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Investigation>().WithMany().HasForeignKey(x => x.InvestigationId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.ProjectId, x.IncidentId });
            e.HasIndex(x => x.InvestigationId);
        });

        b.Entity<Hypothesis>(e =>
        {
            e.ToTable("hypotheses");
            e.HasKey(x => x.Id);
            e.Property(x => x.InvestigativeScore).HasPrecision(8, 3);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.AffectedServices).HasColumnType("jsonb");
            e.Property(x => x.VerificationPlan).HasColumnType("jsonb");
            e.Property(x => x.Kind).HasMaxLength(30).HasDefaultValue("");
            e.Property(x => x.Critique).HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
            e.Property(x => x.MissingEvidence).HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
            e.Property(x => x.Origin).HasConversion<string>().HasMaxLength(20);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Investigation>().WithMany().HasForeignKey(x => x.InvestigationId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.InvestigationId, x.Rank });
        });

        b.Entity<HypothesisEvidence>(e =>
        {
            e.ToTable("hypothesis_evidence");
            e.HasKey(x => new { x.HypothesisId, x.EvidenceId });
            e.Property(x => x.Relation).HasConversion<string>().HasMaxLength(20);
            e.HasOne<Hypothesis>().WithMany().HasForeignKey(x => x.HypothesisId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Evidence>().WithMany().HasForeignKey(x => x.EvidenceId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.EvidenceId);
        });

        b.Entity<IncidentEvent>(e =>
        {
            e.ToTable("incident_events");
            e.HasKey(x => x.Id);
            e.Property(x => x.Sequence).UseIdentityAlwaysColumn();
            e.Property(x => x.Type).HasMaxLength(100).IsRequired();
            e.Property(x => x.Payload).HasColumnType("jsonb");
            e.Property(x => x.Origin).HasConversion<string>().HasMaxLength(20);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Incident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Investigation>().WithMany().HasForeignKey(x => x.InvestigationId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.Sequence).IsUnique();
            e.HasIndex(x => new { x.InvestigationId, x.Sequence });
            e.HasIndex(x => new { x.IncidentId, x.Sequence });
        });

        b.Entity<IncidentReport>(e =>
        {
            e.ToTable("incident_reports");
            e.HasKey(x => x.Id);
            e.Property(x => x.Content).HasColumnType("jsonb");
            e.Property(x => x.Origin).HasConversion<string>().HasMaxLength(20);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Incident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Investigation>().WithMany().HasForeignKey(x => x.InvestigationId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.ProjectId, x.IncidentId });
        });

        b.Entity<Approval>(e =>
        {
            e.ToTable("approvals", t => t.HasCheckConstraint("ck_approvals_required_approvals", "required_approvals IN (1, 2)"));
            e.Property(x => x.RequiredApprovals).HasDefaultValue(1);
            e.Property(x => x.Version).HasDefaultValue(1);
            e.HasKey(x => x.Id);
            e.Property(x => x.ActionType).HasMaxLength(100).IsRequired();
            e.Property(x => x.Destination).HasMaxLength(500).IsRequired();
            e.Property(x => x.DestinationFingerprint).HasMaxLength(64);
            e.Property(x => x.Payload).HasColumnType("jsonb");
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Reason).HasMaxLength(1000);
            e.Property(x => x.Risk).HasMaxLength(1000);
            e.Property(x => x.DecisionNote).HasMaxLength(1000);
            e.Property(x => x.ExecutionResult).HasMaxLength(1000);
            e.Property(x => x.ExternalUrl).HasMaxLength(2000);
            e.Property(x => x.Origin).HasConversion<string>().HasMaxLength(20).HasDefaultValue(DataOrigin.Live);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Incident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.DecidedBy).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.RequestedBy).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<Investigation>().WithMany().HasForeignKey(x => x.InvestigationId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.ProjectId, x.Status });
            e.HasIndex(x => x.IncidentId);
            // One waiting request per action and incident, even when two are proposed at the same moment.
            e.HasIndex(x => new { x.IncidentId, x.ActionType }).IsUnique().HasFilter("status = 'Pending'");
        });

        b.Entity<ApprovalEdit>(e =>
        {
            e.ToTable("approval_edits");
            e.HasKey(x => new { x.ApprovalId, x.Version });
            e.Property(x => x.PreviousPayload).HasColumnType("jsonb");
            e.HasOne<Approval>().WithMany().HasForeignKey(x => x.ApprovalId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ApprovalVote>(e =>
        {
            e.ToTable("approval_votes");
            e.HasKey(x => new { x.ApprovalId, x.UserId });
            e.Property(x => x.Note).HasMaxLength(1000);
            e.HasOne<Approval>().WithMany().HasForeignKey(x => x.ApprovalId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<AuditEvent>(e =>
        {
            e.ToTable("audit_events");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).UseIdentityAlwaysColumn();
            e.Property(x => x.ActorEmail).HasMaxLength(320);
            e.Property(x => x.Action).HasMaxLength(100).IsRequired();
            e.Property(x => x.TargetType).HasMaxLength(50).IsRequired();
            e.Property(x => x.TargetId).HasMaxLength(100);
            e.Property(x => x.Details).HasColumnType("jsonb");
            e.HasIndex(x => new { x.ProjectId, x.CreatedAt });
        });

        b.Entity<ProjectDiscoveryRecord>(e =>
        {
            e.ToTable("project_discovery_records");
            e.HasKey(x => x.Id);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.LockedBy).HasMaxLength(200);
            e.Property(x => x.CommitSha).HasMaxLength(64);
            e.Property(x => x.Result).HasColumnType("jsonb");
            e.Property(x => x.Error).HasMaxLength(2000);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.RequestedBy).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.ProjectId, x.CreatedAt });
            e.HasIndex(x => new { x.Status, x.CreatedAt });
            // At most one queued or running discovery per project.
            e.HasIndex(x => x.ProjectId).IsUnique().HasFilter("status IN ('Queued', 'Running')")
                .HasDatabaseName("ux_discovery_one_active_per_project");
        });

        b.Entity<ModelProfile>(e =>
        {
            e.ToTable("model_profiles");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Provider).HasMaxLength(50).IsRequired();
            e.Property(x => x.Model).HasMaxLength(200).IsRequired();
            e.Property(x => x.Endpoint).HasMaxLength(500);
            e.Property(x => x.ApiVersion).HasMaxLength(50);
            e.Property(x => x.SecretHint).HasMaxLength(20);
            e.Property(x => x.InputPricePerMillion).HasPrecision(12, 6);
            e.Property(x => x.OutputPricePerMillion).HasPrecision(12, 6);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.LastCheckResult).HasMaxLength(1000);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UpdatedBy).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<ReportRevision>(e =>
        {
            e.ToTable("report_revisions");
            e.HasKey(x => x.Id);
            e.Property(x => x.EditedByName).HasMaxLength(200).IsRequired();
            e.HasIndex(x => new { x.ReportId, x.CreatedAt });
            e.HasOne<IncidentReport>().WithMany().HasForeignKey(x => x.ReportId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.EditedBy).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<Notification>(e =>
        {
            e.ToTable("notifications");
            e.HasKey(x => x.Id);
            e.Property(x => x.Kind).HasMaxLength(50).IsRequired();
            e.Property(x => x.Title).HasMaxLength(500).IsRequired();
            e.Property(x => x.Body).HasMaxLength(1000).IsRequired();
            e.Property(x => x.Link).HasMaxLength(500).IsRequired();
            e.Property(x => x.SourceKey).HasMaxLength(200).IsRequired();
            // One notification per person per cause, whichever API instance gets there first.
            e.HasIndex(x => new { x.UserId, x.SourceKey }).IsUnique();
            e.HasIndex(x => new { x.UserId, x.CreatedAt });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<NotificationDelivery>(e =>
        {
            e.ToTable("notification_deliveries");
            e.HasKey(x => x.Id);
            e.Property(x => x.Channel).HasMaxLength(10).IsRequired();
            e.Property(x => x.ToAddress).HasMaxLength(320);
            e.Property(x => x.Subject).HasMaxLength(500).IsRequired();
            e.Property(x => x.Text).HasMaxLength(4000).IsRequired();
            e.Property(x => x.LastError).HasMaxLength(500);
            e.HasIndex(x => x.SentAt);
            e.HasOne<Notification>().WithMany().HasForeignKey(x => x.NotificationId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ProjectNotificationSettings>(e =>
        {
            e.ToTable("project_notification_settings");
            e.HasKey(x => x.ProjectId);
            e.HasOne<Project>().WithOne().HasForeignKey<ProjectNotificationSettings>(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<NotificationCursor>(e =>
        {
            e.ToTable("notification_cursor");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
        });

        b.Entity<ApiKey>(e =>
        {
            e.ToTable("api_keys");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.Prefix).HasMaxLength(8).IsRequired();
            e.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.Scope).HasMaxLength(10).IsRequired();
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ModelUsage>(e =>
        {
            e.ToTable("model_usage");
            e.HasKey(x => x.Id);
            e.Property(x => x.Agent).HasMaxLength(50).IsRequired();
            e.Property(x => x.Provider).HasMaxLength(50).IsRequired();
            e.Property(x => x.Model).HasMaxLength(200).IsRequired();
            e.Property(x => x.ProfileName).HasMaxLength(100);
            e.Property(x => x.Cost).HasPrecision(18, 6);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Investigation>().WithMany().HasForeignKey(x => x.InvestigationId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.CreatedAt);
            e.HasIndex(x => new { x.ProjectId, x.CreatedAt });
        });

        b.Entity<ExternalLogin>(e =>
        {
            e.ToTable("external_logins");
            e.HasKey(x => x.Id);
            e.Property(x => x.Issuer).HasMaxLength(500).IsRequired();
            e.Property(x => x.Subject).HasMaxLength(255).IsRequired();
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.Issuer, x.Subject }).IsUnique();
            e.HasIndex(x => x.UserId);
        });

        b.Entity<AccountToken>(e =>
        {
            e.ToTable("account_tokens");
            e.HasKey(x => x.Id);
            e.Property(x => x.Purpose).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Email).HasMaxLength(320).IsRequired();
            e.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.PayloadJson).HasColumnType("jsonb");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => new { x.Purpose, x.Email });
        });

        b.Entity<ApiToken>(e =>
        {
            e.ToTable("api_tokens");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.Prefix).HasMaxLength(20).IsRequired();
            e.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.ProjectId);
        });

        b.Entity<AlertToken>(e =>
        {
            e.ToTable("alert_tokens");
            e.HasKey(x => x.ProjectId);
            e.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.Hint).HasMaxLength(20).IsRequired();
            e.HasOne<Project>().WithOne().HasForeignKey<AlertToken>(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<ModelSettings>(e =>
        {
            e.ToTable("model_settings", t => t.HasCheckConstraint("ck_model_settings_singleton", "id = 1"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Mode).HasMaxLength(20).IsRequired();
            e.Property(x => x.Provider).HasMaxLength(40).IsRequired();
            e.Property(x => x.Model).HasMaxLength(200).IsRequired();
            e.Property(x => x.Endpoint).HasMaxLength(500);
            e.Property(x => x.ApiVersion).HasMaxLength(40);
            // No length limit: a Vertex AI service account key is several kilobytes once encrypted.
            e.Property(x => x.FallbackProfileIds).HasDefaultValueSql("'{}'::uuid[]");
            e.Property(x => x.InputPricePerMillion).HasPrecision(12, 6);
            e.Property(x => x.OutputPricePerMillion).HasPrecision(12, 6);
            e.Property(x => x.SecretHint).HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.LastCheckResult).HasMaxLength(1000);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UpdatedBy).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<WorkerHeartbeat>(e =>
        {
            e.ToTable("worker_heartbeats");
            e.HasKey(x => x.WorkerId);
            e.Property(x => x.WorkerId).HasMaxLength(200);
            e.Property(x => x.Version).HasMaxLength(40).IsRequired();
            e.Property(x => x.ModelMode).HasMaxLength(20).IsRequired();
        });

        b.Entity<HypothesisFeedback>(e =>
        {
            e.ToTable("hypothesis_feedback", t => t.HasCheckConstraint("ck_hypothesis_feedback_verdict", "verdict IN ('Confirmed', 'Rejected')"));
            e.HasKey(x => x.HypothesisId);
            e.Property(x => x.Verdict).HasMaxLength(20).IsRequired();
            e.Property(x => x.Note).HasMaxLength(2000);
            e.HasIndex(x => new { x.ProjectId, x.InvestigationId });
            e.HasOne<Hypothesis>().WithOne().HasForeignKey<HypothesisFeedback>(x => x.HypothesisId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.GivenBy).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<IncidentComment>(e =>
        {
            e.ToTable("incident_comments");
            e.HasKey(x => x.Id);
            e.Property(x => x.Body).HasMaxLength(10000).IsRequired();
            e.HasIndex(x => new { x.IncidentId, x.CreatedAt });
            e.HasOne<Incident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.AuthorId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<WebhookSecret>(e =>
        {
            e.ToTable("webhook_secrets");
            e.HasKey(x => x.ProjectId);
            e.Property(x => x.Ciphertext).HasMaxLength(1000).IsRequired();
            e.Property(x => x.Hint).HasMaxLength(20).IsRequired();
            e.HasOne<Project>().WithOne().HasForeignKey<WebhookSecret>(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<Integration>(e =>
        {
            e.ToTable("integrations");
            e.HasKey(x => x.Id);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Config).HasColumnType("jsonb");
            e.Property(x => x.SecretCiphertext).HasMaxLength(4000);
            e.Property(x => x.SecretHint).HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.LastCheckResult).HasMaxLength(1000);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.ProjectId, x.Kind }).IsUnique();
        });

        b.Entity<TestRun>(e =>
        {
            e.ToTable("test_runs");
            e.HasKey(x => x.Id);
            e.Property(x => x.CommitSha).HasMaxLength(64).IsRequired();
            e.Property(x => x.Role).HasMaxLength(20).IsRequired();
            e.Property(x => x.Runner).HasMaxLength(50).IsRequired();
            e.Property(x => x.Target).HasMaxLength(500).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.FailedTests).HasColumnType("jsonb");
            e.Property(x => x.OutputTail).HasMaxLength(20000);
            e.Property(x => x.Limitations).HasColumnType("jsonb");
            e.Property(x => x.Origin).HasConversion<string>().HasMaxLength(20);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Investigation>().WithMany().HasForeignKey(x => x.InvestigationId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.ProjectId, x.InvestigationId, x.CreatedAt });
        });

        b.Entity<LogRecord>(e =>
        {
            e.ToTable("log_records");
            e.HasKey(x => x.Id);
            e.Property(x => x.Source).HasMaxLength(100).IsRequired();
            e.Property(x => x.SourceRecordId).HasMaxLength(200);
            e.Property(x => x.Level).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Service).HasMaxLength(200).IsRequired();
            e.Property(x => x.Message).HasMaxLength(8000).IsRequired();
            e.Property(x => x.RequestId).HasMaxLength(200);
            e.Property(x => x.TraceId).HasMaxLength(200);
            e.Property(x => x.Attributes).HasColumnType("jsonb");
            e.Property(x => x.Origin).HasConversion<string>().HasMaxLength(20);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            // The log investigator reads by project and time window, and correlates by request id.
            e.HasIndex(x => new { x.ProjectId, x.LoggedAt });
            e.HasIndex(x => new { x.ProjectId, x.RequestId });
            e.HasIndex(x => new { x.ProjectId, x.Source, x.SourceRecordId })
                .IsUnique()
                .HasFilter("source_record_id IS NOT NULL");
        });

        b.Entity<DetectionSettings>(e =>
        {
            e.ToTable("detection_settings");
            e.HasKey(x => x.ProjectId);
            e.Property(x => x.Enabled).HasDefaultValue(false);
            e.Property(x => x.MinimumLevel).HasConversion<string>().HasMaxLength(10);
            e.HasOne<Project>().WithOne().HasForeignKey<DetectionSettings>(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UpdatedBy).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<DetectorState>(e =>
        {
            e.ToTable("detector_states");
            e.HasKey(x => x.ProjectId);
            e.Property(x => x.LockedBy).HasMaxLength(200);
            e.Property(x => x.NextRunAt).HasDefaultValueSql("now()");
            e.Property(x => x.LookBackState).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.LastError).HasMaxLength(1000);
            e.HasOne<Project>().WithOne().HasForeignKey<DetectorState>(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            // Worker claim query: next_run_at <= now, or expired lease.
            e.HasIndex(x => x.NextRunAt);
        });

        b.Entity<DetectionRecord>(e =>
        {
            e.ToTable("detection_records");
            e.HasKey(x => x.Id);
            e.Property(x => x.Service).HasMaxLength(200).IsRequired();
            e.Property(x => x.MessagePattern).HasMaxLength(300).IsRequired();
            e.Property(x => x.HighestLevel).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Origin).HasConversion<string>().HasMaxLength(20);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Incident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Cascade);
            // At most one detection per project, service, message pattern and window.
            e.HasIndex(x => new { x.ProjectId, x.Service, x.MessagePattern, x.WindowStart }).IsUnique();
            e.HasIndex(x => x.IncidentId);
        });

        b.Entity<DetectionRecordLog>(e =>
        {
            e.ToTable("detection_record_logs");
            e.HasKey(x => new { x.DetectionRecordId, x.LogRecordId });
            e.HasOne<DetectionRecord>().WithMany().HasForeignKey(x => x.DetectionRecordId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<LogRecord>().WithMany().HasForeignKey(x => x.LogRecordId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.LogRecordId);
        });

        b.Entity<OutboxMessage>(e =>
        {
            e.ToTable("outbox_messages");
            e.HasKey(x => x.Id);
            e.Property(x => x.Type).HasMaxLength(100).IsRequired();
            e.Property(x => x.Payload).HasColumnType("jsonb");
            // Publisher scans unpublished rows in creation order.
            e.HasIndex(x => x.CreatedAt).HasFilter("published_at IS NULL");
        });
    }
}
