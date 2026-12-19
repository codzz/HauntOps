using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HauntOps.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ApprovalDestination : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "destination_fingerprint",
                table: "approvals",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            // Duplicates could be proposed before this index; only the newest of each stays waiting.
            migrationBuilder.Sql(
                """
                UPDATE approvals a SET status = 'Rejected', decided_at = now(),
                    decision_note = 'Superseded by a newer request for the same action.'
                WHERE a.status = 'Pending' AND EXISTS (
                    SELECT 1 FROM approvals b
                    WHERE b.status = 'Pending' AND b.incident_id = a.incident_id AND b.action_type = a.action_type
                      AND (b.requested_at, b.id) > (a.requested_at, a.id));
                """);

            migrationBuilder.CreateIndex(
                name: "ix_approvals_incident_id_action_type",
                table: "approvals",
                columns: new[] { "incident_id", "action_type" },
                unique: true,
                filter: "status = 'Pending'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_approvals_incident_id_action_type",
                table: "approvals");

            migrationBuilder.DropColumn(
                name: "destination_fingerprint",
                table: "approvals");
        }
    }
}
