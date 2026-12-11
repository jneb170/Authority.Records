using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <summary>
    /// Roadmap 1.11 PR 3a-2 (D6): the chain of custody's triggers. Custody events are insert-only (no <c>UPDATE</c>, <c>DELETE</c>
    /// or <c>TRUNCATE</c>); evidence items are never deleted (no <c>DELETE</c> or <c>TRUNCATE</c>; their state columns move, so no
    /// <c>UPDATE</c> trigger: owner, 9 December 2026, on #648). No model change, no row inserted. The previous image never
    /// changes or deletes either table's rows, so it runs on this schema.
    /// </summary>
    public partial class AddEvidenceAppendOnlyTriggers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.CreateAppendOnly("EvidenceCustodyEvents"));
            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.CreateNeverDeleted("EvidenceItems"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.DropNeverDeleted("EvidenceItems"));
            migrationBuilder.Sql(EvidenceAppendOnlyTriggers.DropAppendOnly("EvidenceCustodyEvents"));
        }
    }
}
