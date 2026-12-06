using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HauntOps.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AutoInvestigate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "auto_investigate",
                table: "projects",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "auto_investigate_by",
                table: "projects",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "auto_investigate_since",
                table: "projects",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_projects_auto_investigate_by",
                table: "projects",
                column: "auto_investigate_by");

            migrationBuilder.AddForeignKey(
                name: "fk_projects_users_auto_investigate_by",
                table: "projects",
                column: "auto_investigate_by",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_projects_users_auto_investigate_by",
                table: "projects");

            migrationBuilder.DropIndex(
                name: "ix_projects_auto_investigate_by",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "auto_investigate",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "auto_investigate_by",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "auto_investigate_since",
                table: "projects");
        }
    }
}
