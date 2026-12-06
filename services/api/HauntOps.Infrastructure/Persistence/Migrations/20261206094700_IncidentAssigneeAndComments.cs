using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HauntOps.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class IncidentAssigneeAndComments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "assignee_id",
                table: "incidents",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "incident_comments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    incident_id = table.Column<Guid>(type: "uuid", nullable: false),
                    author_id = table.Column<Guid>(type: "uuid", nullable: true),
                    body = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_incident_comments", x => x.id);
                    table.ForeignKey(
                        name: "fk_incident_comments_incidents_incident_id",
                        column: x => x.incident_id,
                        principalTable: "incidents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_incident_comments_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_incident_comments_users_author_id",
                        column: x => x.author_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_incidents_assignee_id",
                table: "incidents",
                column: "assignee_id");

            migrationBuilder.CreateIndex(
                name: "ix_incidents_project_id_assignee_id",
                table: "incidents",
                columns: new[] { "project_id", "assignee_id" });

            migrationBuilder.CreateIndex(
                name: "ix_incident_comments_author_id",
                table: "incident_comments",
                column: "author_id");

            migrationBuilder.CreateIndex(
                name: "ix_incident_comments_incident_id_created_at",
                table: "incident_comments",
                columns: new[] { "incident_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_incident_comments_project_id",
                table: "incident_comments",
                column: "project_id");

            migrationBuilder.AddForeignKey(
                name: "fk_incidents_users_assignee_id",
                table: "incidents",
                column: "assignee_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_incidents_users_assignee_id",
                table: "incidents");

            migrationBuilder.DropTable(
                name: "incident_comments");

            migrationBuilder.DropIndex(
                name: "ix_incidents_assignee_id",
                table: "incidents");

            migrationBuilder.DropIndex(
                name: "ix_incidents_project_id_assignee_id",
                table: "incidents");

            migrationBuilder.DropColumn(
                name: "assignee_id",
                table: "incidents");
        }
    }
}
