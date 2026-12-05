using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HauntOps.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Detection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "detection_records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    incident_id = table.Column<Guid>(type: "uuid", nullable: true),
                    service = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    message_pattern = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    window_start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    window_end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    window_minutes = table.Column<int>(type: "integer", nullable: false),
                    threshold = table.Column<int>(type: "integer", nullable: false),
                    record_count = table.Column<int>(type: "integer", nullable: false),
                    highest_level = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    first_logged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_logged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    from_look_back = table.Column<bool>(type: "boolean", nullable: false),
                    origin = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_detection_records", x => x.id);
                    table.ForeignKey(
                        name: "fk_detection_records_incidents_incident_id",
                        column: x => x.incident_id,
                        principalTable: "incidents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_detection_records_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "detection_settings",
                columns: table => new
                {
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    minimum_level = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    threshold = table.Column<int>(type: "integer", nullable: false),
                    window_minutes = table.Column<int>(type: "integer", nullable: false),
                    look_back_hours = table.Column<int>(type: "integer", nullable: false),
                    cooldown_minutes = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_detection_settings", x => x.project_id);
                    table.ForeignKey(
                        name: "fk_detection_settings_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_detection_settings_users_updated_by",
                        column: x => x.updated_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "detector_states",
                columns: table => new
                {
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    locked_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    lease_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    next_run_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    live_cursor_ingested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    live_cursor_id = table.Column<Guid>(type: "uuid", nullable: true),
                    look_back_state = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    look_back_due = table.Column<bool>(type: "boolean", nullable: false),
                    look_back_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    look_back_from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    look_back_cursor_logged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    look_back_cursor_id = table.Column<Guid>(type: "uuid", nullable: true),
                    last_run_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_success_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    records_scanned_last = table.Column<long>(type: "bigint", nullable: false),
                    records_scanned_total = table.Column<long>(type: "bigint", nullable: false),
                    incidents_opened_last = table.Column<int>(type: "integer", nullable: false),
                    incidents_opened_total = table.Column<long>(type: "bigint", nullable: false),
                    bursts_linked_last = table.Column<int>(type: "integer", nullable: false),
                    bursts_linked_total = table.Column<long>(type: "bigint", nullable: false),
                    bursts_limited_last = table.Column<int>(type: "integer", nullable: false),
                    bursts_limited_total = table.Column<long>(type: "bigint", nullable: false),
                    pending = table.Column<bool>(type: "boolean", nullable: false),
                    last_error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    last_error_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    look_back_scanned = table.Column<long>(type: "bigint", nullable: false),
                    look_back_opened = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_detector_states", x => x.project_id);
                    table.ForeignKey(
                        name: "fk_detector_states_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "detection_record_logs",
                columns: table => new
                {
                    detection_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    log_record_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_detection_record_logs", x => new { x.detection_record_id, x.log_record_id });
                    table.ForeignKey(
                        name: "fk_detection_record_logs_detection_records_detection_record_id",
                        column: x => x.detection_record_id,
                        principalTable: "detection_records",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_detection_record_logs_log_records_log_record_id",
                        column: x => x.log_record_id,
                        principalTable: "log_records",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_detection_record_logs_log_record_id",
                table: "detection_record_logs",
                column: "log_record_id");

            migrationBuilder.CreateIndex(
                name: "ix_detection_records_incident_id",
                table: "detection_records",
                column: "incident_id");

            migrationBuilder.CreateIndex(
                name: "ix_detection_records_project_id_service_message_pattern_window",
                table: "detection_records",
                columns: new[] { "project_id", "service", "message_pattern", "window_start" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_detection_settings_updated_by",
                table: "detection_settings",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "ix_detector_states_next_run_at",
                table: "detector_states",
                column: "next_run_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "detection_record_logs");

            migrationBuilder.DropTable(
                name: "detection_settings");

            migrationBuilder.DropTable(
                name: "detector_states");

            migrationBuilder.DropTable(
                name: "detection_records");
        }
    }
}
