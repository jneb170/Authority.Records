using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.3, D15 (PR 4c, fourth part), on PostgreSQL, which production runs and the pipeline tests do not: the save that
/// makes a juvenile's arrest writes the name's juvenile-only row under the stamper's locks (an advisory lock per name, the
/// table in ROW EXCLUSIVE mode), and the Visibility filter on names and <c>WhereVisibleTo</c> on the name read model, with
/// their record types as an array parameter and their correlated <c>EXISTS</c>, hide the name from a user who does not
/// qualify and holds no part in its record, and show it to one who does.
/// </summary>
public sealed class PostgresJuvenileOnlyNameTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;

    public PostgresJuvenileOnlyNameTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;

        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.EnsureCreated();
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    private PostgresTestDatabase Database => _database!;

    public void Dispose() => _database?.Dispose();

    private static readonly Guid Outsider = Guid.NewGuid();
    private static readonly Guid Officer = Guid.NewGuid();

    /// <summary>A fourteen-year-old's name and their arrest, saved as the arrest screen saves it.</summary>
    private async Task<(Guid NameId, Guid ArrestId)> JuvenileArrestAsync()
    {
        await using var app = Database.CreateAppContext();
        var name = new Name(Database.TenantId, Database.AgencyId, NameTypes.Person, "YOUNG", "SAM", null, null, null,
            DateTime.UtcNow.Date.AddYears(-14), null, null, null, null, null, null, null, null, null, null, null, true, null);
        app.Names.Add(name);
        // This context dispatches no events, so the name's read-model row is written here, as its projection writes it.
        app.NameReadModels.Add(NameReadModel.From(name, null));
        await app.SaveChangesAsync();
        var arrest = new Arrest(Database.TenantId, Database.AgencyId, name.Id,
            DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-1).AddHours(10), DateTimeKind.Unspecified),
            "AR-" + Random.Shared.Next(100000, 999999), null);
        app.Arrests.Add(arrest);
        await app.SaveChangesAsync();
        return (name.Id, arrest.Id);
    }

    private AppDbContext ContextFor(Guid userId, params string[] permissions) => new(
        new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
        new TestTenantProvider(Database.TenantId, Database.AgencyId),
        new TestDomainEventDispatcher(),
        recordAccess: new FixedAccess(RecordAccess.For(Database.AgencyId, userId, permissions.Contains)));

    [PostgresFact]
    public async Task A_name_that_is_only_a_juvenile_subject_is_hidden_on_postgres_unless_the_user_qualifies_or_took_part()
    {
        var (nameId, arrestId) = await JuvenileArrestAsync();
        await using (var app = Database.CreateAppContext())
        {
            var row = await app.JuvenileOnlyNameRecords.SingleAsync(j => j.NameId == nameId);
            Assert.Equal(arrestId, row.RecordId);
            Assert.False(row.RecordDeleted);
            // The officer who made the arrest took part in it.
            app.Set<RecordAccessGrant>().Add(new RecordAccessGrant(Database.TenantId, Database.AgencyId, RestrictableRecordTypes.Arrest,
                arrestId, Officer, RecordAccessReason.Contributor, DateTime.UtcNow));
            await app.SaveChangesAsync();
        }

        string[] reads = [Permissions.NameRead, Permissions.ArrestRead];
        await using (var outsider = ContextFor(Outsider, reads))
        {
            Assert.False(await outsider.Names.AnyAsync(n => n.Id == nameId));
            Assert.False(await outsider.NameReadModels.WhereVisibleTo(outsider.Access).AnyAsync(n => n.Id == nameId));
        }

        await using (var officer = ContextFor(Officer, reads))
        {
            Assert.True(await officer.Names.AnyAsync(n => n.Id == nameId));
            Assert.True(await officer.NameReadModels.WhereVisibleTo(officer.Access).AnyAsync(n => n.Id == nameId));
        }

        // Without arrest.read the officer cannot see the arrest, so the name is hidden from them too.
        await using (var withoutArrests = ContextFor(Officer, Permissions.NameRead))
            Assert.False(await withoutArrests.Names.AnyAsync(n => n.Id == nameId));

        await using (var holder = ContextFor(Outsider, Permissions.NameRead, Permissions.RestrictedJuvenile))
        {
            Assert.True(await holder.Names.AnyAsync(n => n.Id == nameId));
            Assert.True(await holder.NameReadModels.WhereVisibleTo(holder.Access).AnyAsync(n => n.Id == nameId));
        }
    }

    [PostgresFact]
    public async Task The_start_up_step_and_the_rebuild_write_the_same_rows_on_postgres()
    {
        var (nameId, arrestId) = await JuvenileArrestAsync();
        await using (var app = Database.CreateAppContext())
        {
            await app.JuvenileOnlyNameRecords.Where(j => j.NameId == nameId).ExecuteDeleteAsync();
            await new RecordRestrictionMaintenance(app).StampJuvenileOnlyNamesAsync(CancellationToken.None);
        }
        await using (var app = Database.CreateAppContext())
        {
            Assert.Equal(arrestId, (await app.JuvenileOnlyNameRecords.SingleAsync(j => j.NameId == nameId)).RecordId);
            Assert.True(await app.Set<CompletedDataStep>().AnyAsync(s => s.Key == RecordRestrictionMaintenance.JuvenileOnlyNamesStep));
            // Taken away again, so the row below is the rebuild's own.
            await app.JuvenileOnlyNameRecords.Where(j => j.NameId == nameId).ExecuteDeleteAsync();
        }
        await using (var app = Database.CreateAppContext())
            await new RecordRestrictionMaintenance(app).RecomputeAsync(Database.TenantId, CancellationToken.None);
        await using (var app = Database.CreateAppContext())
            Assert.Equal(arrestId, (await app.JuvenileOnlyNameRecords.SingleAsync(j => j.NameId == nameId)).RecordId);
    }

    private sealed class FixedAccess(RecordAccess access) : IRecordAccessContext
    {
        public RecordAccess Current => access;
    }
}
