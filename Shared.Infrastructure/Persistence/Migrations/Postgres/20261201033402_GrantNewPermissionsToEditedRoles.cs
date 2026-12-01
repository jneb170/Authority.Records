using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <summary>
    /// Gives edited Admin roles the permissions their default gained since roles became editable, and edited Command roles
    /// reports.public (roadmap 1.21, PR 4, approved by the owner on 1 December 2026). Data only: the model does not change.
    /// <see cref="EditedRoleGrant"/> says which roles gain what, and why.
    /// </summary>
    public partial class GrantNewPermissionsToEditedRoles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Each role changed is audited first, then given what it lacks.
            migrationBuilder.Sql(EditedRoleGrant.Audit);
            migrationBuilder.Sql(EditedRoleGrant.Grant);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Not reversed: which roles gained what is in the audit log (EditedRoleGrant).
        }
    }
}
