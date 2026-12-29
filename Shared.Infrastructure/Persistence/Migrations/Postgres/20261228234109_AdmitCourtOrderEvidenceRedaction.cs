using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <summary>
    /// Roadmap 1.20 PR 4d, second part (1.11, D6): the second checked exemption in the chain of custody's triggers. A typed word of an
    /// insert-only evidence row may be written over in a transaction that says it carries out a court order, when nothing else of the row
    /// changes and the new text carries a redaction's mark; a request's terms may stop pointing at a name record the same way. Every other
    /// <c>UPDATE</c> and every <c>TRUNCATE</c> is refused as before, and a <c>DELETE</c> is admitted as
    /// <c>AdmitCourtOrderEvidenceRemoval</c> made it. No model change, no table or column, no row written: six trigger functions are replaced
    /// in place and one function is added. The previous image never updates a row of these tables, so it runs on this schema.
    /// </summary>
    public partial class AdmitCourtOrderEvidenceRedaction : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(EvidenceCourtOrderRedaction.Create());
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(EvidenceCourtOrderRedaction.Drop());
        }
    }
}
