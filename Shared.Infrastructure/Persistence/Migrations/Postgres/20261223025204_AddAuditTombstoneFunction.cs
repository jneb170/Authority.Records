using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <summary>
    /// Roadmap 1.20 PR 9: the function that empties an audit entry, and no table or column. The image before it never calls it.
    /// </summary>
    public partial class AddAuditTombstoneFunction : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(AuditTombstoneFunction.Create());
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(AuditTombstoneFunction.Drop());
        }
    }
}
