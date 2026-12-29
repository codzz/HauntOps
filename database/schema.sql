-- Generated from the API's EF Core migrations by scripts/export-schema.ps1. Do not edit.
-- Used by worker tests only. The API applies migrations itself at startup.
CREATE TABLE IF NOT EXISTS __ef_migrations_history (
    migration_id character varying(150) NOT NULL,
    product_version character varying(32) NOT NULL,
    CONSTRAINT pk___ef_migrations_history PRIMARY KEY (migration_id)
);

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE TABLE outbox_messages (
        id uuid NOT NULL,
        project_id uuid,
        type character varying(100) NOT NULL,
        payload jsonb NOT NULL,
        created_at timestamp with time zone NOT NULL,
        published_at timestamp with time zone,
        attempts integer NOT NULL,
        CONSTRAINT pk_outbox_messages PRIMARY KEY (id)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE TABLE projects (
        id uuid NOT NULL,
        name character varying(200) NOT NULL,
        description character varying(4000),
        repository_url character varying(2000),
        default_branch character varying(200) NOT NULL,
        origin character varying(20) NOT NULL,
        last_discovery_at timestamp with time zone,
        created_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_projects PRIMARY KEY (id)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE TABLE users (
        id uuid NOT NULL,
        email character varying(320) NOT NULL,
        display_name character varying(200) NOT NULL,
        password_hash text NOT NULL,
        origin character varying(20) NOT NULL,
        created_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_users PRIMARY KEY (id)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE TABLE project_services (
        id uuid NOT NULL,
        project_id uuid NOT NULL,
        name character varying(200) NOT NULL,
        language text,
        framework text,
        path text,
        CONSTRAINT pk_project_services PRIMARY KEY (id),
        CONSTRAINT fk_project_services_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE TABLE project_members (
        project_id uuid NOT NULL,
        user_id uuid NOT NULL,
        role character varying(20) NOT NULL,
        CONSTRAINT pk_project_members PRIMARY KEY (project_id, user_id),
        CONSTRAINT fk_project_members_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE,
        CONSTRAINT fk_project_members_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE TABLE incidents (
        id uuid NOT NULL,
        project_id uuid NOT NULL,
        service_id uuid,
        title character varying(300) NOT NULL,
        description character varying(20000) NOT NULL,
        severity character varying(20) NOT NULL,
        status character varying(20) NOT NULL,
        source character varying(50) NOT NULL,
        origin character varying(20) NOT NULL,
        occurred_at timestamp with time zone,
        created_at timestamp with time zone NOT NULL,
        idempotency_key character varying(200),
        CONSTRAINT pk_incidents PRIMARY KEY (id),
        CONSTRAINT fk_incidents_project_services_service_id FOREIGN KEY (service_id) REFERENCES project_services (id) ON DELETE SET NULL,
        CONSTRAINT fk_incidents_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE TABLE approvals (
        id uuid NOT NULL,
        project_id uuid NOT NULL,
        incident_id uuid NOT NULL,
        action_type character varying(100) NOT NULL,
        destination character varying(500) NOT NULL,
        reason text NOT NULL,
        risk text NOT NULL,
        payload jsonb NOT NULL,
        status character varying(20) NOT NULL,
        requested_at timestamp with time zone NOT NULL,
        decided_by uuid,
        decided_at timestamp with time zone,
        execution_result text,
        CONSTRAINT pk_approvals PRIMARY KEY (id),
        CONSTRAINT fk_approvals_incidents_incident_id FOREIGN KEY (incident_id) REFERENCES incidents (id) ON DELETE CASCADE,
        CONSTRAINT fk_approvals_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE,
        CONSTRAINT fk_approvals_users_decided_by FOREIGN KEY (decided_by) REFERENCES users (id) ON DELETE RESTRICT
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE TABLE investigations (
        id uuid NOT NULL,
        project_id uuid NOT NULL,
        incident_id uuid NOT NULL,
        status character varying(20) NOT NULL,
        model_origin character varying(20) NOT NULL,
        created_at timestamp with time zone NOT NULL,
        completed_at timestamp with time zone,
        CONSTRAINT pk_investigations PRIMARY KEY (id),
        CONSTRAINT fk_investigations_incidents_incident_id FOREIGN KEY (incident_id) REFERENCES incidents (id) ON DELETE CASCADE,
        CONSTRAINT fk_investigations_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE TABLE agent_runs (
        id uuid NOT NULL,
        project_id uuid NOT NULL,
        investigation_id uuid NOT NULL,
        agent_name character varying(100) NOT NULL,
        status character varying(20) NOT NULL,
        started_at timestamp with time zone NOT NULL,
        completed_at timestamp with time zone,
        output jsonb,
        error text,
        CONSTRAINT pk_agent_runs PRIMARY KEY (id),
        CONSTRAINT fk_agent_runs_investigations_investigation_id FOREIGN KEY (investigation_id) REFERENCES investigations (id) ON DELETE CASCADE,
        CONSTRAINT fk_agent_runs_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE TABLE evidence (
        id uuid NOT NULL,
        project_id uuid NOT NULL,
        incident_id uuid NOT NULL,
        investigation_id uuid NOT NULL,
        type character varying(30) NOT NULL,
        provider character varying(100) NOT NULL,
        source_ref character varying(2000),
        title character varying(500) NOT NULL,
        summary text NOT NULL,
        occurred_at timestamp with time zone,
        collected_at timestamp with time zone NOT NULL,
        excerpt text,
        metadata jsonb NOT NULL,
        reliability numeric(3,2) NOT NULL,
        reliability_notes text,
        origin character varying(20) NOT NULL,
        CONSTRAINT pk_evidence PRIMARY KEY (id),
        CONSTRAINT ck_evidence_reliability CHECK (reliability >= 0 AND reliability <= 1),
        CONSTRAINT fk_evidence_incidents_incident_id FOREIGN KEY (incident_id) REFERENCES incidents (id) ON DELETE CASCADE,
        CONSTRAINT fk_evidence_investigations_investigation_id FOREIGN KEY (investigation_id) REFERENCES investigations (id) ON DELETE CASCADE,
        CONSTRAINT fk_evidence_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE TABLE hypotheses (
        id uuid NOT NULL,
        project_id uuid NOT NULL,
        investigation_id uuid NOT NULL,
        rank integer NOT NULL,
        explanation text NOT NULL,
        investigative_score numeric(8,3) NOT NULL,
        score_rationale text NOT NULL,
        status character varying(20) NOT NULL,
        affected_services jsonb NOT NULL,
        verification_plan jsonb NOT NULL,
        origin character varying(20) NOT NULL,
        CONSTRAINT pk_hypotheses PRIMARY KEY (id),
        CONSTRAINT fk_hypotheses_investigations_investigation_id FOREIGN KEY (investigation_id) REFERENCES investigations (id) ON DELETE CASCADE,
        CONSTRAINT fk_hypotheses_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE TABLE incident_events (
        id uuid NOT NULL,
        sequence bigint GENERATED ALWAYS AS IDENTITY,
        project_id uuid NOT NULL,
        incident_id uuid NOT NULL,
        investigation_id uuid,
        type character varying(100) NOT NULL,
        payload jsonb NOT NULL,
        origin character varying(20) NOT NULL,
        created_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_incident_events PRIMARY KEY (id),
        CONSTRAINT fk_incident_events_incidents_incident_id FOREIGN KEY (incident_id) REFERENCES incidents (id) ON DELETE CASCADE,
        CONSTRAINT fk_incident_events_investigations_investigation_id FOREIGN KEY (investigation_id) REFERENCES investigations (id) ON DELETE CASCADE,
        CONSTRAINT fk_incident_events_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE TABLE incident_reports (
        id uuid NOT NULL,
        project_id uuid NOT NULL,
        incident_id uuid NOT NULL,
        investigation_id uuid NOT NULL,
        markdown text NOT NULL,
        content jsonb NOT NULL,
        origin character varying(20) NOT NULL,
        created_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_incident_reports PRIMARY KEY (id),
        CONSTRAINT fk_incident_reports_incidents_incident_id FOREIGN KEY (incident_id) REFERENCES incidents (id) ON DELETE CASCADE,
        CONSTRAINT fk_incident_reports_investigations_investigation_id FOREIGN KEY (investigation_id) REFERENCES investigations (id) ON DELETE CASCADE,
        CONSTRAINT fk_incident_reports_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE TABLE investigation_jobs (
        id uuid NOT NULL,
        project_id uuid NOT NULL,
        investigation_id uuid NOT NULL,
        status character varying(20) NOT NULL,
        attempts integer NOT NULL,
        max_attempts integer NOT NULL,
        available_at timestamp with time zone NOT NULL,
        lease_expires_at timestamp with time zone,
        locked_by character varying(200),
        last_error text,
        idempotency_key character varying(200) NOT NULL,
        payload jsonb NOT NULL,
        created_at timestamp with time zone NOT NULL,
        updated_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_investigation_jobs PRIMARY KEY (id),
        CONSTRAINT fk_investigation_jobs_investigations_investigation_id FOREIGN KEY (investigation_id) REFERENCES investigations (id) ON DELETE CASCADE,
        CONSTRAINT fk_investigation_jobs_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE TABLE hypothesis_evidence (
        hypothesis_id uuid NOT NULL,
        evidence_id uuid NOT NULL,
        relation character varying(20) NOT NULL,
        CONSTRAINT pk_hypothesis_evidence PRIMARY KEY (hypothesis_id, evidence_id),
        CONSTRAINT fk_hypothesis_evidence_evidence_evidence_id FOREIGN KEY (evidence_id) REFERENCES evidence (id) ON DELETE CASCADE,
        CONSTRAINT fk_hypothesis_evidence_hypotheses_hypothesis_id FOREIGN KEY (hypothesis_id) REFERENCES hypotheses (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_agent_runs_investigation_id ON agent_runs (investigation_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_agent_runs_project_id ON agent_runs (project_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_approvals_decided_by ON approvals (decided_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_approvals_incident_id ON approvals (incident_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_approvals_project_id_status ON approvals (project_id, status);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_evidence_incident_id ON evidence (incident_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_evidence_investigation_id ON evidence (investigation_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_evidence_project_id_incident_id ON evidence (project_id, incident_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_hypotheses_investigation_id_rank ON hypotheses (investigation_id, rank);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_hypotheses_project_id ON hypotheses (project_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_hypothesis_evidence_evidence_id ON hypothesis_evidence (evidence_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_incident_events_incident_id_sequence ON incident_events (incident_id, sequence);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_incident_events_investigation_id_sequence ON incident_events (investigation_id, sequence);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_incident_events_project_id ON incident_events (project_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE UNIQUE INDEX ix_incident_events_sequence ON incident_events (sequence);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_incident_reports_incident_id ON incident_reports (incident_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_incident_reports_investigation_id ON incident_reports (investigation_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_incident_reports_project_id_incident_id ON incident_reports (project_id, incident_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_incidents_project_id_created_at ON incidents (project_id, created_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE UNIQUE INDEX ix_incidents_project_id_idempotency_key ON incidents (project_id, idempotency_key) WHERE idempotency_key IS NOT NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_incidents_project_id_severity ON incidents (project_id, severity);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_incidents_project_id_status ON incidents (project_id, status);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_incidents_service_id ON incidents (service_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE UNIQUE INDEX ix_investigation_jobs_idempotency_key ON investigation_jobs (idempotency_key);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_investigation_jobs_investigation_id ON investigation_jobs (investigation_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_investigation_jobs_lease_expires_at ON investigation_jobs (lease_expires_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_investigation_jobs_project_id ON investigation_jobs (project_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_investigation_jobs_status_available_at ON investigation_jobs (status, available_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_investigations_incident_id ON investigations (incident_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_investigations_project_id_incident_id ON investigations (project_id, incident_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_investigations_project_id_status ON investigations (project_id, status);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_outbox_messages_created_at ON outbox_messages (created_at) WHERE published_at IS NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_project_members_user_id ON project_members (user_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE UNIQUE INDEX ix_project_services_project_id_name ON project_services (project_id, name);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE INDEX ix_projects_created_at ON projects (created_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    CREATE UNIQUE INDEX ix_users_email ON users (email);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203135846_InitialSchema') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261203135846_InitialSchema', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203152933_OneActiveInvestigationPerIncident') THEN
    DROP INDEX ix_investigations_incident_id;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203152933_OneActiveInvestigationPerIncident') THEN
    CREATE UNIQUE INDEX ux_investigations_one_active_per_incident ON investigations (incident_id) WHERE status IN ('Queued', 'Running');
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203152933_OneActiveInvestigationPerIncident') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261203152933_OneActiveInvestigationPerIncident', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203170047_LogRecords') THEN
    CREATE TABLE log_records (
        id uuid NOT NULL,
        project_id uuid NOT NULL,
        source character varying(100) NOT NULL,
        source_record_id character varying(200),
        logged_at timestamp with time zone NOT NULL,
        level character varying(10) NOT NULL,
        service character varying(200) NOT NULL,
        message character varying(8000) NOT NULL,
        request_id character varying(200),
        trace_id character varying(200),
        attributes jsonb NOT NULL,
        origin character varying(20) NOT NULL,
        ingested_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_log_records PRIMARY KEY (id),
        CONSTRAINT fk_log_records_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203170047_LogRecords') THEN
    CREATE INDEX ix_log_records_project_id_logged_at ON log_records (project_id, logged_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203170047_LogRecords') THEN
    CREATE INDEX ix_log_records_project_id_request_id ON log_records (project_id, request_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203170047_LogRecords') THEN
    CREATE UNIQUE INDEX ix_log_records_project_id_source_source_record_id ON log_records (project_id, source, source_record_id) WHERE source_record_id IS NOT NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203170047_LogRecords') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261203170047_LogRecords', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203181104_UserIsAdmin') THEN
    ALTER TABLE users ADD is_admin boolean NOT NULL DEFAULT FALSE;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203181104_UserIsAdmin') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261203181104_UserIsAdmin', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203183342_IncidentResolution') THEN
    ALTER TABLE incidents ADD resolution_note character varying(4000);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203183342_IncidentResolution') THEN
    ALTER TABLE incidents ADD resolved_at timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203183342_IncidentResolution') THEN
    CREATE INDEX ix_incidents_project_id_resolved_at ON incidents (project_id, resolved_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261203183342_IncidentResolution') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261203183342_IncidentResolution', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204015550_ProjectDiscovery') THEN
    ALTER TABLE projects ADD repository_kind character varying(20) NOT NULL DEFAULT 'None';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204015550_ProjectDiscovery') THEN
    CREATE TABLE project_discovery_records (
        id uuid NOT NULL,
        project_id uuid NOT NULL,
        status character varying(20) NOT NULL,
        requested_by uuid,
        attempts integer NOT NULL,
        locked_by character varying(200),
        lease_expires_at timestamp with time zone,
        commit_sha character varying(64),
        result jsonb,
        error character varying(2000),
        created_at timestamp with time zone NOT NULL,
        started_at timestamp with time zone,
        completed_at timestamp with time zone,
        CONSTRAINT pk_project_discovery_records PRIMARY KEY (id),
        CONSTRAINT fk_project_discovery_records_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE,
        CONSTRAINT fk_project_discovery_records_users_requested_by FOREIGN KEY (requested_by) REFERENCES users (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204015550_ProjectDiscovery') THEN
    CREATE INDEX ix_project_discovery_records_project_id_created_at ON project_discovery_records (project_id, created_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204015550_ProjectDiscovery') THEN
    CREATE INDEX ix_project_discovery_records_requested_by ON project_discovery_records (requested_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204015550_ProjectDiscovery') THEN
    CREATE INDEX ix_project_discovery_records_status_created_at ON project_discovery_records (status, created_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204015550_ProjectDiscovery') THEN
    CREATE UNIQUE INDEX ux_discovery_one_active_per_project ON project_discovery_records (project_id) WHERE status IN ('Queued', 'Running');
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204015550_ProjectDiscovery') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261204015550_ProjectDiscovery', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204034240_TestRuns') THEN
    CREATE TABLE test_runs (
        id uuid NOT NULL,
        project_id uuid NOT NULL,
        investigation_id uuid NOT NULL,
        commit_sha character varying(64) NOT NULL,
        role character varying(20) NOT NULL,
        runner character varying(50) NOT NULL,
        target character varying(500) NOT NULL,
        status character varying(20) NOT NULL,
        exit_code integer,
        duration_ms integer NOT NULL,
        passed integer,
        failed integer,
        skipped integer,
        total integer,
        failed_tests jsonb NOT NULL,
        output_tail character varying(20000) NOT NULL,
        limitations jsonb NOT NULL,
        origin character varying(20) NOT NULL,
        created_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_test_runs PRIMARY KEY (id),
        CONSTRAINT fk_test_runs_investigations_investigation_id FOREIGN KEY (investigation_id) REFERENCES investigations (id) ON DELETE CASCADE,
        CONSTRAINT fk_test_runs_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204034240_TestRuns') THEN
    CREATE INDEX ix_test_runs_investigation_id ON test_runs (investigation_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204034240_TestRuns') THEN
    CREATE INDEX ix_test_runs_project_id_investigation_id_created_at ON test_runs (project_id, investigation_id, created_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204034240_TestRuns') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261204034240_TestRuns', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204043102_HypothesisCritique') THEN
    ALTER TABLE hypotheses ADD critique jsonb NOT NULL DEFAULT ('[]'::jsonb);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204043102_HypothesisCritique') THEN
    ALTER TABLE hypotheses ADD kind character varying(30) NOT NULL DEFAULT '';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204043102_HypothesisCritique') THEN
    ALTER TABLE hypotheses ADD missing_evidence jsonb NOT NULL DEFAULT ('[]'::jsonb);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204043102_HypothesisCritique') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261204043102_HypothesisCritique', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204044103_FullTextSearch') THEN
    ALTER TABLE incidents ADD COLUMN search_vector tsvector GENERATED ALWAYS AS (
        setweight(to_tsvector('english', coalesce(title, '')), 'A') ||
        setweight(to_tsvector('english', coalesce(description, '')), 'B') ||
        setweight(to_tsvector('english', coalesce(resolution_note, '')), 'B')) STORED;
    CREATE INDEX ix_incidents_search_vector ON incidents USING GIN (search_vector);

    ALTER TABLE evidence ADD COLUMN search_vector tsvector GENERATED ALWAYS AS (
        setweight(to_tsvector('english', coalesce(title, '')), 'A') ||
        setweight(to_tsvector('english', coalesce(summary, '')), 'B') ||
        setweight(to_tsvector('english', left(coalesce(excerpt, ''), 100000)), 'C')) STORED;
    CREATE INDEX ix_evidence_search_vector ON evidence USING GIN (search_vector);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204044103_FullTextSearch') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261204044103_FullTextSearch', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204050924_Integrations') THEN
    CREATE TABLE integrations (
        id uuid NOT NULL,
        project_id uuid NOT NULL,
        kind character varying(20) NOT NULL,
        config jsonb NOT NULL,
        secret_ciphertext character varying(4000),
        secret_hint character varying(20),
        status character varying(20) NOT NULL,
        last_checked_at timestamp with time zone,
        last_check_result character varying(1000),
        created_by uuid,
        created_at timestamp with time zone NOT NULL,
        updated_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_integrations PRIMARY KEY (id),
        CONSTRAINT fk_integrations_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE,
        CONSTRAINT fk_integrations_users_created_by FOREIGN KEY (created_by) REFERENCES users (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204050924_Integrations') THEN
    CREATE INDEX ix_integrations_created_by ON integrations (created_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204050924_Integrations') THEN
    CREATE UNIQUE INDEX ix_integrations_project_id_kind ON integrations (project_id, kind);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204050924_Integrations') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261204050924_Integrations', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204053013_IngestionCredentials') THEN
    CREATE TABLE api_tokens (
        id uuid NOT NULL,
        project_id uuid NOT NULL,
        name character varying(100) NOT NULL,
        prefix character varying(20) NOT NULL,
        token_hash character varying(64) NOT NULL,
        created_by uuid,
        created_at timestamp with time zone NOT NULL,
        last_used_at timestamp with time zone,
        revoked_at timestamp with time zone,
        CONSTRAINT pk_api_tokens PRIMARY KEY (id),
        CONSTRAINT fk_api_tokens_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE,
        CONSTRAINT fk_api_tokens_users_created_by FOREIGN KEY (created_by) REFERENCES users (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204053013_IngestionCredentials') THEN
    CREATE TABLE webhook_secrets (
        project_id uuid NOT NULL,
        ciphertext character varying(1000) NOT NULL,
        hint character varying(20) NOT NULL,
        created_by uuid,
        created_at timestamp with time zone NOT NULL,
        last_used_at timestamp with time zone,
        CONSTRAINT pk_webhook_secrets PRIMARY KEY (project_id),
        CONSTRAINT fk_webhook_secrets_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE,
        CONSTRAINT fk_webhook_secrets_users_created_by FOREIGN KEY (created_by) REFERENCES users (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204053013_IngestionCredentials') THEN
    CREATE INDEX ix_api_tokens_created_by ON api_tokens (created_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204053013_IngestionCredentials') THEN
    CREATE INDEX ix_api_tokens_project_id ON api_tokens (project_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204053013_IngestionCredentials') THEN
    CREATE UNIQUE INDEX ix_api_tokens_token_hash ON api_tokens (token_hash);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204053013_IngestionCredentials') THEN
    CREATE INDEX ix_webhook_secrets_created_by ON webhook_secrets (created_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204053013_IngestionCredentials') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261204053013_IngestionCredentials', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204060453_ApprovalsAndAudit') THEN
    ALTER TABLE approvals ALTER COLUMN risk TYPE character varying(1000);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204060453_ApprovalsAndAudit') THEN
    ALTER TABLE approvals ALTER COLUMN reason TYPE character varying(1000);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204060453_ApprovalsAndAudit') THEN
    ALTER TABLE approvals ALTER COLUMN execution_result TYPE character varying(1000);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204060453_ApprovalsAndAudit') THEN
    ALTER TABLE approvals ADD decision_note character varying(1000);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204060453_ApprovalsAndAudit') THEN
    ALTER TABLE approvals ADD executed_at timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204060453_ApprovalsAndAudit') THEN
    ALTER TABLE approvals ADD external_url character varying(2000);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204060453_ApprovalsAndAudit') THEN
    ALTER TABLE approvals ADD investigation_id uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204060453_ApprovalsAndAudit') THEN
    ALTER TABLE approvals ADD origin character varying(20) NOT NULL DEFAULT 'Live';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204060453_ApprovalsAndAudit') THEN
    ALTER TABLE approvals ADD requested_by uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204060453_ApprovalsAndAudit') THEN
    CREATE TABLE audit_events (
        id bigint GENERATED ALWAYS AS IDENTITY,
        project_id uuid,
        actor_id uuid,
        actor_email character varying(320),
        action character varying(100) NOT NULL,
        target_type character varying(50) NOT NULL,
        target_id character varying(100),
        details jsonb NOT NULL,
        created_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_audit_events PRIMARY KEY (id)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204060453_ApprovalsAndAudit') THEN
    CREATE INDEX ix_approvals_investigation_id ON approvals (investigation_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204060453_ApprovalsAndAudit') THEN
    CREATE INDEX ix_approvals_requested_by ON approvals (requested_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204060453_ApprovalsAndAudit') THEN
    CREATE INDEX ix_audit_events_project_id_created_at ON audit_events (project_id, created_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204060453_ApprovalsAndAudit') THEN
    ALTER TABLE approvals ADD CONSTRAINT fk_approvals_investigations_investigation_id FOREIGN KEY (investigation_id) REFERENCES investigations (id) ON DELETE SET NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204060453_ApprovalsAndAudit') THEN
    ALTER TABLE approvals ADD CONSTRAINT fk_approvals_users_requested_by FOREIGN KEY (requested_by) REFERENCES users (id) ON DELETE SET NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204060453_ApprovalsAndAudit') THEN
    CREATE FUNCTION audit_events_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
    BEGIN
        RAISE EXCEPTION 'audit_events is append-only: % is not allowed', TG_OP;
    END;
    $$;
    CREATE TRIGGER audit_events_no_update_delete BEFORE UPDATE OR DELETE ON audit_events
        FOR EACH ROW EXECUTE FUNCTION audit_events_append_only();
    CREATE TRIGGER audit_events_no_truncate BEFORE TRUNCATE ON audit_events
        FOR EACH STATEMENT EXECUTE FUNCTION audit_events_append_only();
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204060453_ApprovalsAndAudit') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261204060453_ApprovalsAndAudit', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204075617_UserSessionStamp') THEN
    ALTER TABLE users ADD session_stamp character varying(64) NOT NULL DEFAULT (md5(random()::text));
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261204075617_UserSessionStamp') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261204075617_UserSessionStamp', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261205152025_Detection') THEN
    CREATE TABLE detection_records (
        id uuid NOT NULL,
        project_id uuid NOT NULL,
        incident_id uuid,
        service character varying(200) NOT NULL,
        message_pattern character varying(300) NOT NULL,
        window_start timestamp with time zone NOT NULL,
        window_end timestamp with time zone NOT NULL,
        window_minutes integer NOT NULL,
        threshold integer NOT NULL,
        record_count integer NOT NULL,
        highest_level character varying(10) NOT NULL,
        first_logged_at timestamp with time zone NOT NULL,
        last_logged_at timestamp with time zone NOT NULL,
        outcome character varying(20) NOT NULL,
        from_look_back boolean NOT NULL,
        origin character varying(20) NOT NULL,
        created_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_detection_records PRIMARY KEY (id),
        CONSTRAINT fk_detection_records_incidents_incident_id FOREIGN KEY (incident_id) REFERENCES incidents (id) ON DELETE CASCADE,
        CONSTRAINT fk_detection_records_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261205152025_Detection') THEN
    CREATE TABLE detection_settings (
        project_id uuid NOT NULL,
        enabled boolean NOT NULL DEFAULT FALSE,
        minimum_level character varying(10) NOT NULL,
        threshold integer NOT NULL,
        window_minutes integer NOT NULL,
        look_back_hours integer NOT NULL,
        cooldown_minutes integer NOT NULL,
        updated_at timestamp with time zone NOT NULL,
        updated_by uuid,
        CONSTRAINT pk_detection_settings PRIMARY KEY (project_id),
        CONSTRAINT fk_detection_settings_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE,
        CONSTRAINT fk_detection_settings_users_updated_by FOREIGN KEY (updated_by) REFERENCES users (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261205152025_Detection') THEN
    CREATE TABLE detector_states (
        project_id uuid NOT NULL,
        locked_by character varying(200),
        lease_expires_at timestamp with time zone,
        next_run_at timestamp with time zone NOT NULL DEFAULT (now()),
        live_cursor_ingested_at timestamp with time zone,
        live_cursor_id uuid,
        look_back_state character varying(20) NOT NULL,
        look_back_due boolean NOT NULL,
        look_back_until timestamp with time zone,
        look_back_from timestamp with time zone,
        look_back_cursor_logged_at timestamp with time zone,
        look_back_cursor_id uuid,
        last_run_at timestamp with time zone,
        last_success_at timestamp with time zone,
        records_scanned_last bigint NOT NULL,
        records_scanned_total bigint NOT NULL,
        incidents_opened_last integer NOT NULL,
        incidents_opened_total bigint NOT NULL,
        bursts_linked_last integer NOT NULL,
        bursts_linked_total bigint NOT NULL,
        bursts_limited_last integer NOT NULL,
        bursts_limited_total bigint NOT NULL,
        pending boolean NOT NULL,
        last_error character varying(1000),
        last_error_at timestamp with time zone,
        look_back_scanned bigint NOT NULL,
        look_back_opened integer NOT NULL,
        CONSTRAINT pk_detector_states PRIMARY KEY (project_id),
        CONSTRAINT fk_detector_states_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261205152025_Detection') THEN
    CREATE TABLE detection_record_logs (
        detection_record_id uuid NOT NULL,
        log_record_id uuid NOT NULL,
        CONSTRAINT pk_detection_record_logs PRIMARY KEY (detection_record_id, log_record_id),
        CONSTRAINT fk_detection_record_logs_detection_records_detection_record_id FOREIGN KEY (detection_record_id) REFERENCES detection_records (id) ON DELETE CASCADE,
        CONSTRAINT fk_detection_record_logs_log_records_log_record_id FOREIGN KEY (log_record_id) REFERENCES log_records (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261205152025_Detection') THEN
    CREATE INDEX ix_detection_record_logs_log_record_id ON detection_record_logs (log_record_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261205152025_Detection') THEN
    CREATE INDEX ix_detection_records_incident_id ON detection_records (incident_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261205152025_Detection') THEN
    CREATE UNIQUE INDEX ix_detection_records_project_id_service_message_pattern_window ON detection_records (project_id, service, message_pattern, window_start);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261205152025_Detection') THEN
    CREATE INDEX ix_detection_settings_updated_by ON detection_settings (updated_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261205152025_Detection') THEN
    CREATE INDEX ix_detector_states_next_run_at ON detector_states (next_run_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261205152025_Detection') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261205152025_Detection', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261205201608_AlertTokens') THEN
    CREATE TABLE alert_tokens (
        project_id uuid NOT NULL,
        token_hash character varying(64) NOT NULL,
        hint character varying(20) NOT NULL,
        created_by uuid,
        created_at timestamp with time zone NOT NULL,
        last_used_at timestamp with time zone,
        CONSTRAINT pk_alert_tokens PRIMARY KEY (project_id),
        CONSTRAINT fk_alert_tokens_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE,
        CONSTRAINT fk_alert_tokens_users_created_by FOREIGN KEY (created_by) REFERENCES users (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261205201608_AlertTokens') THEN
    CREATE INDEX ix_alert_tokens_created_by ON alert_tokens (created_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261205201608_AlertTokens') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261205201608_AlertTokens', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206034625_ModelSettings') THEN
    CREATE TABLE model_settings (
        id integer NOT NULL,
        mode character varying(20) NOT NULL,
        provider character varying(40) NOT NULL,
        model character varying(200) NOT NULL,
        endpoint character varying(500),
        api_version character varying(40),
        secret_ciphertext character varying(2000),
        secret_hint character varying(20),
        status character varying(20) NOT NULL,
        last_check_result character varying(1000),
        last_checked_at timestamp with time zone,
        updated_by uuid,
        updated_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_model_settings PRIMARY KEY (id),
        CONSTRAINT ck_model_settings_singleton CHECK (id = 1),
        CONSTRAINT fk_model_settings_users_updated_by FOREIGN KEY (updated_by) REFERENCES users (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206034625_ModelSettings') THEN
    CREATE INDEX ix_model_settings_updated_by ON model_settings (updated_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206034625_ModelSettings') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261206034625_ModelSettings', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206043452_UserAdministration') THEN
    ALTER TABLE users ADD is_disabled boolean NOT NULL DEFAULT FALSE;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206043452_UserAdministration') THEN
    ALTER TABLE users ADD must_change_password boolean NOT NULL DEFAULT FALSE;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206043452_UserAdministration') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261206043452_UserAdministration', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206053532_WorkerHeartbeats') THEN
    CREATE TABLE worker_heartbeats (
        worker_id character varying(200) NOT NULL,
        version character varying(40) NOT NULL,
        model_mode character varying(20) NOT NULL,
        sandbox_reachable boolean,
        started_at timestamp with time zone NOT NULL,
        seen_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_worker_heartbeats PRIMARY KEY (worker_id)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206053532_WorkerHeartbeats') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261206053532_WorkerHeartbeats', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206093738_HypothesisFeedback') THEN
    CREATE TABLE hypothesis_feedback (
        hypothesis_id uuid NOT NULL,
        project_id uuid NOT NULL,
        investigation_id uuid NOT NULL,
        verdict character varying(20) NOT NULL,
        note character varying(2000),
        given_by uuid,
        given_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_hypothesis_feedback PRIMARY KEY (hypothesis_id),
        CONSTRAINT ck_hypothesis_feedback_verdict CHECK (verdict IN ('Confirmed', 'Rejected')),
        CONSTRAINT fk_hypothesis_feedback_hypotheses_hypothesis_id FOREIGN KEY (hypothesis_id) REFERENCES hypotheses (id) ON DELETE CASCADE,
        CONSTRAINT fk_hypothesis_feedback_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE,
        CONSTRAINT fk_hypothesis_feedback_users_given_by FOREIGN KEY (given_by) REFERENCES users (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206093738_HypothesisFeedback') THEN
    CREATE INDEX ix_hypothesis_feedback_given_by ON hypothesis_feedback (given_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206093738_HypothesisFeedback') THEN
    CREATE INDEX ix_hypothesis_feedback_project_id_investigation_id ON hypothesis_feedback (project_id, investigation_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206093738_HypothesisFeedback') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261206093738_HypothesisFeedback', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206094700_IncidentAssigneeAndComments') THEN
    ALTER TABLE incidents ADD assignee_id uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206094700_IncidentAssigneeAndComments') THEN
    CREATE TABLE incident_comments (
        id uuid NOT NULL,
        project_id uuid NOT NULL,
        incident_id uuid NOT NULL,
        author_id uuid,
        body character varying(10000) NOT NULL,
        created_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_incident_comments PRIMARY KEY (id),
        CONSTRAINT fk_incident_comments_incidents_incident_id FOREIGN KEY (incident_id) REFERENCES incidents (id) ON DELETE CASCADE,
        CONSTRAINT fk_incident_comments_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE,
        CONSTRAINT fk_incident_comments_users_author_id FOREIGN KEY (author_id) REFERENCES users (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206094700_IncidentAssigneeAndComments') THEN
    CREATE INDEX ix_incidents_assignee_id ON incidents (assignee_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206094700_IncidentAssigneeAndComments') THEN
    CREATE INDEX ix_incidents_project_id_assignee_id ON incidents (project_id, assignee_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206094700_IncidentAssigneeAndComments') THEN
    CREATE INDEX ix_incident_comments_author_id ON incident_comments (author_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206094700_IncidentAssigneeAndComments') THEN
    CREATE INDEX ix_incident_comments_incident_id_created_at ON incident_comments (incident_id, created_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206094700_IncidentAssigneeAndComments') THEN
    CREATE INDEX ix_incident_comments_project_id ON incident_comments (project_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206094700_IncidentAssigneeAndComments') THEN
    ALTER TABLE incidents ADD CONSTRAINT fk_incidents_users_assignee_id FOREIGN KEY (assignee_id) REFERENCES users (id) ON DELETE SET NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206094700_IncidentAssigneeAndComments') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261206094700_IncidentAssigneeAndComments', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206100432_AutoInvestigate') THEN
    ALTER TABLE projects ADD auto_investigate boolean NOT NULL DEFAULT FALSE;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206100432_AutoInvestigate') THEN
    ALTER TABLE projects ADD auto_investigate_by uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206100432_AutoInvestigate') THEN
    ALTER TABLE projects ADD auto_investigate_since timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206100432_AutoInvestigate') THEN
    CREATE INDEX ix_projects_auto_investigate_by ON projects (auto_investigate_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206100432_AutoInvestigate') THEN
    ALTER TABLE projects ADD CONSTRAINT fk_projects_users_auto_investigate_by FOREIGN KEY (auto_investigate_by) REFERENCES users (id) ON DELETE SET NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206100432_AutoInvestigate') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261206100432_AutoInvestigate', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206154720_ServicePreviousNames') THEN
    ALTER TABLE project_services ADD previous_names text[] NOT NULL DEFAULT ('{}'::text[]);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261206154720_ServicePreviousNames') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261206154720_ServicePreviousNames', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207020719_LogSourcesAndMetrics') THEN
    ALTER TABLE log_records ADD pulled boolean NOT NULL DEFAULT FALSE;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207020719_LogSourcesAndMetrics') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261207020719_LogSourcesAndMetrics', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207105738_AccountTokens') THEN
    CREATE TABLE account_tokens (
        id uuid NOT NULL,
        purpose character varying(20) NOT NULL,
        user_id uuid,
        email character varying(320) NOT NULL,
        payload_json jsonb,
        token_hash character varying(64) NOT NULL,
        expires_at timestamp with time zone NOT NULL,
        used_at timestamp with time zone,
        revoked_at timestamp with time zone,
        created_by_user_id uuid,
        created_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_account_tokens PRIMARY KEY (id),
        CONSTRAINT fk_account_tokens_users_created_by_user_id FOREIGN KEY (created_by_user_id) REFERENCES users (id) ON DELETE SET NULL,
        CONSTRAINT fk_account_tokens_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207105738_AccountTokens') THEN
    CREATE INDEX ix_account_tokens_created_by_user_id ON account_tokens (created_by_user_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207105738_AccountTokens') THEN
    CREATE INDEX ix_account_tokens_purpose_email ON account_tokens (purpose, email);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207105738_AccountTokens') THEN
    CREATE UNIQUE INDEX ix_account_tokens_token_hash ON account_tokens (token_hash);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207105738_AccountTokens') THEN
    CREATE INDEX ix_account_tokens_user_id ON account_tokens (user_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207105738_AccountTokens') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261207105738_AccountTokens', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207111546_TwoStepSignIn') THEN
    ALTER TABLE users ADD recovery_code_hashes text[] NOT NULL DEFAULT ('{}'::text[]);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207111546_TwoStepSignIn') THEN
    ALTER TABLE users ADD totp_enabled_at timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207111546_TwoStepSignIn') THEN
    ALTER TABLE users ADD totp_last_step bigint NOT NULL DEFAULT 0;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207111546_TwoStepSignIn') THEN
    ALTER TABLE users ADD totp_secret character varying(500);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207111546_TwoStepSignIn') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261207111546_TwoStepSignIn', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207112303_SingleSignOn') THEN
    CREATE TABLE external_logins (
        id uuid NOT NULL,
        issuer character varying(500) NOT NULL,
        subject character varying(255) NOT NULL,
        user_id uuid NOT NULL,
        created_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_external_logins PRIMARY KEY (id),
        CONSTRAINT fk_external_logins_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207112303_SingleSignOn') THEN
    CREATE UNIQUE INDEX ix_external_logins_issuer_subject ON external_logins (issuer, subject);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207112303_SingleSignOn') THEN
    CREATE INDEX ix_external_logins_user_id ON external_logins (user_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207112303_SingleSignOn') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261207112303_SingleSignOn', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207133400_ModelProfiles') THEN
    ALTER TABLE projects ADD model_profile_id uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207133400_ModelProfiles') THEN
    ALTER TABLE model_settings ALTER COLUMN secret_ciphertext TYPE text;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207133400_ModelProfiles') THEN
    ALTER TABLE model_settings ADD fallback_profile_ids uuid[] NOT NULL DEFAULT ('{}'::uuid[]);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207133400_ModelProfiles') THEN
    ALTER TABLE model_settings ADD input_price_per_million numeric(12,6);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207133400_ModelProfiles') THEN
    ALTER TABLE model_settings ADD output_price_per_million numeric(12,6);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207133400_ModelProfiles') THEN
    CREATE TABLE model_profiles (
        id uuid NOT NULL,
        name character varying(100) NOT NULL,
        provider character varying(50) NOT NULL,
        model character varying(200) NOT NULL,
        endpoint character varying(500),
        api_version character varying(50),
        secret_ciphertext text,
        secret_hint character varying(20),
        input_price_per_million numeric(12,6),
        output_price_per_million numeric(12,6),
        status character varying(20) NOT NULL,
        last_check_result character varying(1000),
        last_checked_at timestamp with time zone,
        updated_by uuid,
        created_at timestamp with time zone NOT NULL,
        updated_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_model_profiles PRIMARY KEY (id),
        CONSTRAINT fk_model_profiles_users_updated_by FOREIGN KEY (updated_by) REFERENCES users (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207133400_ModelProfiles') THEN
    CREATE TABLE model_usage (
        id uuid NOT NULL,
        project_id uuid NOT NULL,
        investigation_id uuid,
        agent character varying(50) NOT NULL,
        provider character varying(50) NOT NULL,
        model character varying(200) NOT NULL,
        profile_name character varying(100),
        input_tokens integer,
        output_tokens integer,
        cost numeric(18,6),
        created_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_model_usage PRIMARY KEY (id),
        CONSTRAINT fk_model_usage_investigations_investigation_id FOREIGN KEY (investigation_id) REFERENCES investigations (id) ON DELETE SET NULL,
        CONSTRAINT fk_model_usage_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207133400_ModelProfiles') THEN
    CREATE INDEX ix_projects_model_profile_id ON projects (model_profile_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207133400_ModelProfiles') THEN
    CREATE UNIQUE INDEX ix_model_profiles_name ON model_profiles (name);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207133400_ModelProfiles') THEN
    CREATE INDEX ix_model_profiles_updated_by ON model_profiles (updated_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207133400_ModelProfiles') THEN
    CREATE INDEX ix_model_usage_created_at ON model_usage (created_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207133400_ModelProfiles') THEN
    CREATE INDEX ix_model_usage_investigation_id ON model_usage (investigation_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207133400_ModelProfiles') THEN
    CREATE INDEX ix_model_usage_project_id_created_at ON model_usage (project_id, created_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207133400_ModelProfiles') THEN
    ALTER TABLE projects ADD CONSTRAINT fk_projects_model_profiles_model_profile_id FOREIGN KEY (model_profile_id) REFERENCES model_profiles (id) ON DELETE SET NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207133400_ModelProfiles') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261207133400_ModelProfiles', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207180028_ApiKeys') THEN
    CREATE TABLE api_keys (
        id uuid NOT NULL,
        user_id uuid NOT NULL,
        name character varying(100) NOT NULL,
        prefix character varying(8) NOT NULL,
        token_hash character varying(64) NOT NULL,
        scope character varying(10) NOT NULL,
        created_at timestamp with time zone NOT NULL,
        last_used_at timestamp with time zone,
        expires_at timestamp with time zone,
        revoked_at timestamp with time zone,
        CONSTRAINT pk_api_keys PRIMARY KEY (id),
        CONSTRAINT fk_api_keys_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207180028_ApiKeys') THEN
    CREATE UNIQUE INDEX ix_api_keys_token_hash ON api_keys (token_hash);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207180028_ApiKeys') THEN
    CREATE INDEX ix_api_keys_user_id ON api_keys (user_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207180028_ApiKeys') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261207180028_ApiKeys', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207182026_ReportRevisions') THEN
    CREATE TABLE report_revisions (
        id uuid NOT NULL,
        report_id uuid NOT NULL,
        project_id uuid NOT NULL,
        markdown text NOT NULL,
        edited_by uuid,
        edited_by_name character varying(200) NOT NULL,
        created_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_report_revisions PRIMARY KEY (id),
        CONSTRAINT fk_report_revisions_incident_reports_report_id FOREIGN KEY (report_id) REFERENCES incident_reports (id) ON DELETE CASCADE,
        CONSTRAINT fk_report_revisions_users_edited_by FOREIGN KEY (edited_by) REFERENCES users (id) ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207182026_ReportRevisions') THEN
    CREATE INDEX ix_report_revisions_edited_by ON report_revisions (edited_by);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207182026_ReportRevisions') THEN
    CREATE INDEX ix_report_revisions_report_id_created_at ON report_revisions (report_id, created_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207182026_ReportRevisions') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261207182026_ReportRevisions', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207194637_OutboxRetry') THEN
    ALTER TABLE outbox_messages ADD next_attempt_at timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207194637_OutboxRetry') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261207194637_OutboxRetry', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207195557_Notifications') THEN
    ALTER TABLE users ADD email_notifications boolean NOT NULL DEFAULT FALSE;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207195557_Notifications') THEN
    CREATE TABLE notification_cursor (
        id integer NOT NULL,
        last_sequence bigint NOT NULL,
        last_job_check timestamp with time zone NOT NULL,
        CONSTRAINT pk_notification_cursor PRIMARY KEY (id)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207195557_Notifications') THEN
    CREATE TABLE notifications (
        id uuid NOT NULL,
        user_id uuid NOT NULL,
        project_id uuid,
        incident_id uuid,
        kind character varying(50) NOT NULL,
        title character varying(500) NOT NULL,
        body character varying(1000) NOT NULL,
        link character varying(500) NOT NULL,
        source_key character varying(200) NOT NULL,
        created_at timestamp with time zone NOT NULL,
        read_at timestamp with time zone,
        CONSTRAINT pk_notifications PRIMARY KEY (id),
        CONSTRAINT fk_notifications_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE,
        CONSTRAINT fk_notifications_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207195557_Notifications') THEN
    CREATE TABLE project_notification_settings (
        project_id uuid NOT NULL,
        slack_enabled boolean NOT NULL,
        updated_by uuid,
        updated_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_project_notification_settings PRIMARY KEY (project_id),
        CONSTRAINT fk_project_notification_settings_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207195557_Notifications') THEN
    CREATE TABLE notification_deliveries (
        id uuid NOT NULL,
        channel character varying(10) NOT NULL,
        notification_id uuid,
        project_id uuid,
        to_address character varying(320),
        subject character varying(500) NOT NULL,
        text character varying(4000) NOT NULL,
        created_at timestamp with time zone NOT NULL,
        attempts integer NOT NULL,
        next_attempt_at timestamp with time zone,
        sent_at timestamp with time zone,
        last_error character varying(500),
        CONSTRAINT pk_notification_deliveries PRIMARY KEY (id),
        CONSTRAINT fk_notification_deliveries_notifications_notification_id FOREIGN KEY (notification_id) REFERENCES notifications (id) ON DELETE CASCADE,
        CONSTRAINT fk_notification_deliveries_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207195557_Notifications') THEN
    CREATE INDEX ix_notification_deliveries_notification_id ON notification_deliveries (notification_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207195557_Notifications') THEN
    CREATE INDEX ix_notification_deliveries_project_id ON notification_deliveries (project_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207195557_Notifications') THEN
    CREATE INDEX ix_notification_deliveries_sent_at ON notification_deliveries (sent_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207195557_Notifications') THEN
    CREATE INDEX ix_notifications_project_id ON notifications (project_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207195557_Notifications') THEN
    CREATE INDEX ix_notifications_user_id_created_at ON notifications (user_id, created_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207195557_Notifications') THEN
    CREATE UNIQUE INDEX ix_notifications_user_id_source_key ON notifications (user_id, source_key);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207195557_Notifications') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261207195557_Notifications', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207204418_NotificationClaims') THEN
    ALTER TABLE notification_deliveries ADD claimed_until timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261207204418_NotificationClaims') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261207204418_NotificationClaims', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219094625_ApprovalDestination') THEN
    ALTER TABLE approvals ADD destination_fingerprint character varying(64);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219094625_ApprovalDestination') THEN
    UPDATE approvals a SET status = 'Rejected', decided_at = now(),
        decision_note = 'Superseded by a newer request for the same action.'
    WHERE a.status = 'Pending' AND EXISTS (
        SELECT 1 FROM approvals b
        WHERE b.status = 'Pending' AND b.incident_id = a.incident_id AND b.action_type = a.action_type
          AND (b.requested_at, b.id) > (a.requested_at, a.id));
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219094625_ApprovalDestination') THEN
    CREATE UNIQUE INDEX ix_approvals_incident_id_action_type ON approvals (incident_id, action_type) WHERE status = 'Pending';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261219094625_ApprovalDestination') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261219094625_ApprovalDestination', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261228171156_AutoInvestigateLimit') THEN
    ALTER TABLE projects ADD auto_investigate_limit integer NOT NULL DEFAULT 3;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261228171156_AutoInvestigateLimit') THEN
    ALTER TABLE investigations ADD automatic boolean NOT NULL DEFAULT FALSE;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261228171156_AutoInvestigateLimit') THEN
    ALTER TABLE incidents ADD auto_investigate_skipped_at_limit integer;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261228171156_AutoInvestigateLimit') THEN
    ALTER TABLE projects ADD CONSTRAINT ck_projects_auto_investigate_limit CHECK (auto_investigate_limit BETWEEN 1 AND 20);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261228171156_AutoInvestigateLimit') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261228171156_AutoInvestigateLimit', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261229014559_TwoApprovers') THEN
    ALTER TABLE projects ADD two_approvers boolean NOT NULL DEFAULT FALSE;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261229014559_TwoApprovers') THEN
    ALTER TABLE approvals ADD required_approvals integer NOT NULL DEFAULT 1;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261229014559_TwoApprovers') THEN
    CREATE TABLE approval_votes (
        approval_id uuid NOT NULL,
        user_id uuid NOT NULL,
        note character varying(1000),
        created_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_approval_votes PRIMARY KEY (approval_id, user_id),
        CONSTRAINT fk_approval_votes_approvals_approval_id FOREIGN KEY (approval_id) REFERENCES approvals (id) ON DELETE CASCADE,
        CONSTRAINT fk_approval_votes_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE RESTRICT
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261229014559_TwoApprovers') THEN
    ALTER TABLE approvals ADD CONSTRAINT ck_approvals_required_approvals CHECK (required_approvals IN (1, 2));
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261229014559_TwoApprovers') THEN
    CREATE INDEX ix_approval_votes_user_id ON approval_votes (user_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261229014559_TwoApprovers') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261229014559_TwoApprovers', '10.0.16');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261229120802_EditActions') THEN
    ALTER TABLE approvals ADD version integer NOT NULL DEFAULT 1;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261229120802_EditActions') THEN
    CREATE TABLE approval_edits (
        approval_id uuid NOT NULL,
        version integer NOT NULL,
        user_id uuid NOT NULL,
        previous_payload jsonb NOT NULL,
        created_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_approval_edits PRIMARY KEY (approval_id, version),
        CONSTRAINT fk_approval_edits_approvals_approval_id FOREIGN KEY (approval_id) REFERENCES approvals (id) ON DELETE CASCADE,
        CONSTRAINT fk_approval_edits_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE RESTRICT
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261229120802_EditActions') THEN
    CREATE INDEX ix_approval_edits_user_id ON approval_edits (user_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM __ef_migrations_history WHERE "migration_id" = '20261229120802_EditActions') THEN
    INSERT INTO __ef_migrations_history (migration_id, product_version)
    VALUES ('20261229120802_EditActions', '10.0.16');
    END IF;
END $EF$;
COMMIT;

