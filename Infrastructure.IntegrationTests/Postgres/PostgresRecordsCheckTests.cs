using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Records.Application.Incidents.RecordsChecks;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Records' check of approved reports (post-MVP item 14) on a real PostgreSQL built by the migrations: everybody already on a report counts as one of its
/// writers once it is migrated, and of two steps saved at the same moment the second is refused in the check's own words.
/// </summary>
public sealed class PostgresRecordsCheckTests
{
    private static readonly DateTime When = new(2026, 7, 14, 22, 40, 0, DateTimeKind.Utc);

    private static async Task<Incident> IncidentAsync(PostgresTestDatabase database)
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = database.TenantId,
            AgencyId = database.AgencyId,
            Details = new IncidentDetails { IncidentNum = "26-RC0001", LocalNum = "", Description = "Test", CFSNum = "" },
        });
        await using var db = database.CreateAppContext();
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        return incident;
    }

    [PostgresFact]
    public async Task Everybody_already_on_a_report_counts_as_one_of_its_writers_once_it_is_migrated()
    {
        using var database = new PostgresTestDatabase();
        await using (var db = database.CreateAppContext())
            await db.Database.MigrateAsync();
        var incident = await IncidentAsync(database);
        var colleague = Guid.NewGuid();
        await using (var db = database.CreateAppContext())
        {
            // Saved as someone who only amended it, so nothing but the migration can make them a writer.
            db.IncidentContributors.Add(new IncidentContributor(database.TenantId, database.AgencyId, incident.Id, colleague, When));
            await db.SaveChangesAsync();
            Assert.Null((await db.IncidentContributors.AsNoTracking().SingleAsync(c => c.UserId == colleague)).WroteAtUtc);
            // As the image before it left the database, then forward again.
            var before = db.Database.GetMigrations().TakeWhile(m => !m.EndsWith("_AddIncidentRecordsChecks", StringComparison.Ordinal)).Last();
            await db.GetService<IMigrator>().MigrateAsync(before);
        }
        Assert.Empty(database.Query("SELECT column_name FROM information_schema.columns WHERE table_name = 'IncidentContributors' AND column_name = 'WroteAtUtc'"));

        await using (var db = database.CreateAppContext())
            await db.Database.MigrateAsync();

        await using var after = database.CreateAppContext();
        Assert.Equal(When, (await after.IncidentContributors.AsNoTracking().SingleAsync(c => c.UserId == colleague)).WroteAtUtc);
    }

    [PostgresFact]
    public async Task Of_two_steps_saved_at_the_same_moment_the_second_is_refused_as_changed()
    {
        using var database = new PostgresTestDatabase();
        await using (var db = database.CreateAppContext())
            await db.Database.MigrateAsync();
        var incident = await IncidentAsync(database);
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();

        // Both read the report before either saved, so both are its first step.
        await using (var db = database.CreateAppContext())
            await RecordsCheckSteps.SaveAsync(db, IncidentRecordsCheck.SentBack(incident, null, first, When, When, "The plate is missing."), CancellationToken.None);
        await using (var db = database.CreateAppContext())
        {
            var refused = await Assert.ThrowsAsync<DomainException>(() =>
                RecordsCheckSteps.SaveAsync(db, IncidentRecordsCheck.Checked(incident, null, second, When, When), CancellationToken.None));
            Assert.Equal(RecordsCheckSteps.ChangedCode, refused.Code);
        }

        await using var after = database.CreateAppContext();
        Assert.Equal(first, (await after.IncidentRecordsChecks.AsNoTracking().SingleAsync()).ByUserId);
    }
}
