using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HauntOps.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OneActiveInvestigationPerIncident : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_investigations_incident_id",
                table: "investigations");

            migrationBuilder.CreateIndex(
                name: "ux_investigations_one_active_per_incident",
                table: "investigations",
                column: "incident_id",
                unique: true,
                filter: "status IN ('Queued', 'Running')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_investigations_one_active_per_incident",
                table: "investigations");

            migrationBuilder.CreateIndex(
                name: "ix_investigations_incident_id",
                table: "investigations",
                column: "incident_id");
        }
    }
}
