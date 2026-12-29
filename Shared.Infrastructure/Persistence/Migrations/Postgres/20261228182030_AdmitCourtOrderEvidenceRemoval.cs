using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <summary>
    /// Roadmap 1.20 PR 4d (1.11, D6 and D28): the checked exemption in the chain of custody's triggers. A row of evidence may be deleted in a
    /// transaction that says it carries out a court order, once the report the row belongs to is gone; every <c>UPDATE</c> and <c>TRUNCATE</c> is
    /// refused as before, and so is every delete of a count. No model change, no table or column, no row written: the trigger functions are
    /// replaced in place. The previous image never deletes a row of these tables and never sets the marker, so it runs on this schema.
    /// </summary>
    public partial class AdmitCourtOrderEvidenceRemoval : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(EvidenceCourtOrderExemption.Create());
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(EvidenceCourtOrderExemption.Drop());
        }
    }
}
