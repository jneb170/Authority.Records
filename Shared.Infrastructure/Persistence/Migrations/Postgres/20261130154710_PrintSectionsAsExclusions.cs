using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <summary>
    /// Stores each agency's default print sections as the sections it leaves out (#424, option 3). Data only: the model
    /// does not change. <see cref="PrintSectionsAsExclusionsStep"/> says which rows move, to what, and why.
    /// </summary>
    public partial class PrintSectionsAsExclusions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Each stored list audited first, then moved to its new key as the sections left out.
            migrationBuilder.Sql(PrintSectionsAsExclusionsStep.Audit);
            migrationBuilder.Sql(PrintSectionsAsExclusionsStep.Convert);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Not reversed: what each agency stored before is in the audit log (PrintSectionsAsExclusionsStep).
        }
    }
}
