using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <summary>
    /// The first of two steps that take the users' own to-do lists away (roadmap 4.4): Home keeps its notifications and no to-dos.
    /// OwnToDos left the model; EF proposed dropping it, and this migration deliberately does not: the previous image reads and writes
    /// it, and refuses to start on a database without it (PostgresDatabaseStartup). A later release drops it, once a deploy has
    /// carried this one.
    ///
    /// The lines go now: what people typed for themselves alone is not left where no screen, no daily pass and no court order reaches it.
    /// Only the previous image, put back on this database, can add one after that, and it goes with the table.
    /// </summary>
    public partial class StopUsingOwnToDos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""DELETE FROM "OwnToDos";""");

        /// <summary>The table is as it was, and its lines are gone for good.</summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
