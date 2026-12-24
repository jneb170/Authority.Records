using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Post-MVP item 7, PR 1, on a real PostgreSQL: <c>IncidentFamilyViolence</c> only adds, so the image before it still writes an incident,
/// and one section stands for an incident and one row for a victim, which go with the incident.
/// </summary>
public sealed class PostgresFamilyViolenceTests
{
    private const string Migration = "IncidentFamilyViolence";
    private static readonly DateTime Now = new(2026, 11, 20, 18, 0, 0, DateTimeKind.Utc);

    [PostgresFact]
    public async Task The_migration_only_adds_a_column_that_may_be_empty_and_two_tables()
    {
        using var database = new PostgresTestDatabase();
        const string columns = "SELECT table_name || '.' || column_name || ' ' || data_type || ' ' || is_nullable FROM information_schema.columns "
            + "WHERE table_schema = 'public' ORDER BY 1";
        await using (var db = database.CreateAppContext())
        {
            var all = db.Database.GetMigrations().ToList();
            await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(all[all.FindIndex(m => m.EndsWith($"_{Migration}", StringComparison.Ordinal)) - 1]);
        }
        var before = database.Query(columns);
        await using (var db = database.CreateAppContext())
            await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(Migration);

        var after = database.Query(columns);
        Assert.Empty(before.Except(after));
        var added = after.Except(before).ToList();
        Assert.Equal(["Incidents.FamilyViolenceAnswer character varying YES"], added.Where(c => c.StartsWith("Incidents.", StringComparison.Ordinal)));
        Assert.All(added, c => Assert.Matches("^(Incidents|IncidentFamilyViolences|IncidentFamilyViolenceVictims)[.]", c));
    }

    [PostgresFact]
    public async Task Two_first_saves_at_once_leave_one_section_and_the_second_reads_as_somebody_elses_change()
    {
        using var database = new PostgresTestDatabase();
        await using (var setup = database.CreateAppContext())
            await setup.Database.MigrateAsync();
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = database.TenantId,
            AgencyId = database.AgencyId,
            Details = new IncidentDetails { IncidentNum = "26-FVRACE", LocalNum = "", Description = "Test", CFSNum = "" },
        });
        var victim = Guid.NewGuid();
        await using (var setup = database.CreateAppContext())
        {
            setup.Add(incident);
            await setup.SaveChangesAsync();
        }

        async Task AnswerAsync(AppDbContext db, string answer)
        {
            var read = await db.Incidents.SingleAsync(i => i.Id == incident.Id);
            var section = new IncidentFamilyViolence(read);
            section.Set(read, new FamilyViolenceEntry(answer, Victims: [new(victim, NoticeNotGiven: FamilyViolenceNoticeReasons.Refused)]),
                new FamilyViolenceQuestions(true, true), Now, new UserModificationContext(Guid.NewGuid()));
            db.Add(section);
        }

        await using (var first = database.CreateAppContext())
        await using (var second = database.CreateAppContext())
        {
            await AnswerAsync(first, FamilyViolenceAnswers.Yes);
            await AnswerAsync(second, FamilyViolenceAnswers.No);
            await first.SaveChangesAsync();
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        }

        await using var check = database.CreateAppContext();
        Assert.Equal("Yes", await check.Incidents.Where(i => i.Id == incident.Id).Select(i => i.FamilyViolenceAnswer).SingleAsync());
        Assert.Equal((victim, "Refused"), (await check.IncidentFamilyViolences.SingleAsync()).Victims.Select(v => (v.InvolvementId, v.NoticeNotGiven)).Single());
        // They go with their incident.
        database.Query($"DELETE FROM \"Incidents\" WHERE \"Id\" = '{incident.Id}'");
        Assert.Equal(["0"], database.Query("SELECT count(*)::text FROM \"IncidentFamilyViolenceVictims\""));
    }
}
