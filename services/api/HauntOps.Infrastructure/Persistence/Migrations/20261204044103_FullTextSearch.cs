using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HauntOps.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Full-text search over incidents and evidence: generated tsvector columns with GIN indexes. The columns are
    /// maintained by PostgreSQL and are not part of the EF model; only the search endpoint reads them, with raw SQL.
    /// </summary>
    public partial class FullTextSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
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
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP INDEX IF EXISTS ix_evidence_search_vector;
                ALTER TABLE evidence DROP COLUMN IF EXISTS search_vector;
                DROP INDEX IF EXISTS ix_incidents_search_vector;
                ALTER TABLE incidents DROP COLUMN IF EXISTS search_vector;
                """);
        }
    }
}
