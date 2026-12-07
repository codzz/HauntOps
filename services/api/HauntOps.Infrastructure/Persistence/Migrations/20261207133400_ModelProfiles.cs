using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HauntOps.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ModelProfiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "model_profile_id",
                table: "projects",
                type: "uuid",
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "secret_ciphertext",
                table: "model_settings",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(2000)",
                oldMaxLength: 2000,
                oldNullable: true);

            migrationBuilder.AddColumn<List<Guid>>(
                name: "fallback_profile_ids",
                table: "model_settings",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'::uuid[]");

            migrationBuilder.AddColumn<decimal>(
                name: "input_price_per_million",
                table: "model_settings",
                type: "numeric(12,6)",
                precision: 12,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "output_price_per_million",
                table: "model_settings",
                type: "numeric(12,6)",
                precision: 12,
                scale: 6,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "model_profiles",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    provider = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    model = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    endpoint = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    api_version = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    secret_ciphertext = table.Column<string>(type: "text", nullable: true),
                    secret_hint = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    input_price_per_million = table.Column<decimal>(type: "numeric(12,6)", precision: 12, scale: 6, nullable: true),
                    output_price_per_million = table.Column<decimal>(type: "numeric(12,6)", precision: 12, scale: 6, nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    last_check_result = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    last_checked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_model_profiles", x => x.id);
                    table.ForeignKey(
                        name: "fk_model_profiles_users_updated_by",
                        column: x => x.updated_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "model_usage",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    investigation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    agent = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    provider = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    model = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    profile_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    input_tokens = table.Column<int>(type: "integer", nullable: true),
                    output_tokens = table.Column<int>(type: "integer", nullable: true),
                    cost = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_model_usage", x => x.id);
                    table.ForeignKey(
                        name: "fk_model_usage_investigations_investigation_id",
                        column: x => x.investigation_id,
                        principalTable: "investigations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_model_usage_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_projects_model_profile_id",
                table: "projects",
                column: "model_profile_id");

            migrationBuilder.CreateIndex(
                name: "ix_model_profiles_name",
                table: "model_profiles",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_model_profiles_updated_by",
                table: "model_profiles",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "ix_model_usage_created_at",
                table: "model_usage",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_model_usage_investigation_id",
                table: "model_usage",
                column: "investigation_id");

            migrationBuilder.CreateIndex(
                name: "ix_model_usage_project_id_created_at",
                table: "model_usage",
                columns: new[] { "project_id", "created_at" });

            migrationBuilder.AddForeignKey(
                name: "fk_projects_model_profiles_model_profile_id",
                table: "projects",
                column: "model_profile_id",
                principalTable: "model_profiles",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_projects_model_profiles_model_profile_id",
                table: "projects");

            migrationBuilder.DropTable(
                name: "model_profiles");

            migrationBuilder.DropTable(
                name: "model_usage");

            migrationBuilder.DropIndex(
                name: "ix_projects_model_profile_id",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "model_profile_id",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "fallback_profile_ids",
                table: "model_settings");

            migrationBuilder.DropColumn(
                name: "input_price_per_million",
                table: "model_settings");

            migrationBuilder.DropColumn(
                name: "output_price_per_million",
                table: "model_settings");

            migrationBuilder.AlterColumn<string>(
                name: "secret_ciphertext",
                table: "model_settings",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);
        }
    }
}
