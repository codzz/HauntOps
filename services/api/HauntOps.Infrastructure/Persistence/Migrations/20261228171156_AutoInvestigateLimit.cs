using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HauntOps.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AutoInvestigateLimit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "auto_investigate_limit",
                table: "projects",
                type: "integer",
                nullable: false,
                defaultValue: 3);

            migrationBuilder.AddColumn<bool>(
                name: "automatic",
                table: "investigations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "auto_investigate_skipped_at_limit",
                table: "incidents",
                type: "integer",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_projects_auto_investigate_limit",
                table: "projects",
                sql: "auto_investigate_limit BETWEEN 1 AND 20");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_projects_auto_investigate_limit",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "auto_investigate_limit",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "automatic",
                table: "investigations");

            migrationBuilder.DropColumn(
                name: "auto_investigate_skipped_at_limit",
                table: "incidents");
        }
    }
}
