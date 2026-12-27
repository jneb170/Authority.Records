using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The migration that takes the users' own to-do lists away (roadmap 4.4), on a real PostgreSQL: no line that somebody typed is left,
/// and the table stays as the previous image needs it, until a later release drops it.
/// </summary>
public sealed class StopUsingOwnToDosTests
{
    [PostgresFact]
    public async Task The_lines_go_and_the_previous_image_still_finds_its_table()
    {
        using var database = new PostgresTestDatabase();
        await using var db = database.CreateAppContext();
        var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
        await migrator.MigrateAsync("AddHomeNoticesAndToDos");
        void Type(string text) => database.Query(
            $"""INSERT INTO "OwnToDos" ("Id", "JurisdictionId", "AgencyId", "UserId", "Text", "CreatedAtUtc", "DoneAtUtc") VALUES (gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), '{text}', now(), NULL)""");
        Type("Call the lab back");

        await db.Database.MigrateAsync();

        Assert.Empty(database.Query("SELECT \"Text\" FROM \"OwnToDos\""));
        Type("Typed on the previous image, put back");
        Assert.Single(database.Query("SELECT \"Text\" FROM \"OwnToDos\""));
    }
}
