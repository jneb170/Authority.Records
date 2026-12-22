using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <summary>
    /// The first of two steps that take the table of people's own shortcuts away (roadmap 3.11 PR 9a). UserHotkeyOverrides left
    /// the model, since a person's shortcuts are rows of UserSettings now; EF proposed dropping it, and this migration deliberately
    /// does not: the previous image reads and writes it, and refuses to start on a database without it (PostgresDatabaseStartup),
    /// and OwnShortcutsCopy reads what people had chosen out of it once this has run. A later release drops it, once a deploy has
    /// carried this one.
    ///
    /// Nothing in the database changes, so there is nothing to undo either.
    /// </summary>
    public partial class StopUsingUserHotkeyOverrides : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
