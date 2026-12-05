using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <summary>
    /// Switches off the Stolen and Recovered vehicle-role items that agencies were seeded before roadmap 1.9's D24 took
    /// them out of the defaults (queued fix Q3, from the owner's decisions of 4 December 2026). Data only: the model does
    /// not change. <see cref="RetiredVehicleRolesOff"/> says which items are switched off, and why.
    /// </summary>
    public partial class SwitchOffRetiredVehicleRoles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Each item switched off is audited first, then switched off.
            migrationBuilder.Sql(RetiredVehicleRolesOff.Audit);
            migrationBuilder.Sql(RetiredVehicleRolesOff.SwitchOff);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Not reversed: which items were switched off is in the audit log (RetiredVehicleRolesOff).
        }
    }
}
