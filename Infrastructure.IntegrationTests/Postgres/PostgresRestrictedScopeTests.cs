using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.3, PR 5 (second part), on PostgreSQL, which production runs and the pipeline tests do not: a restricted-access
/// permission held at unit or division scope qualifies on the records owned within the user's unit or division subtree, or by
/// none, through the aggregates' Visibility filter (the record's own unit; the categories as parameters, the subtrees as
/// arrays), <c>WhereVisibleTo</c> on the read model (its own unit), the restriction test that looks the unit up in the read
/// model by the restricted record's type, and D15's juvenile-only names (looked up the same way in the filter on names).
/// </summary>
public sealed class PostgresRestrictedScopeTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;

    public PostgresRestrictedScopeTests()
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

    private static readonly Guid North = Guid.NewGuid();
    private static readonly Guid South = Guid.NewGuid();
    private static readonly Guid Vice = Guid.NewGuid();
    private static readonly Guid Officer = Guid.NewGuid();

    /// <summary>An arrest of a 14-year-old, owned by <paramref name="unit"/>, with its read-model row: Juvenile, and the name juvenile-only.</summary>
    private async Task<(Guid ArrestId, Guid NameId)> JuvenileArrestAsync(Guid? unit)
    {
        await using var app = Database.CreateAppContext();
        var name = new Name(Database.TenantId, Database.AgencyId, NameTypes.Person, "SCOPE" + Guid.NewGuid().ToString("N")[..6], "PAT",
            null, null, null, DateTime.UtcNow.Date.AddYears(-14).AddDays(-10), null, null, null, null, null, null, null, null, null, null, null, true, null);
        app.Names.Add(name);
        // This context dispatches no events, so the read-model rows are written here, as the projections write them.
        app.NameReadModels.Add(NameReadModel.From(name, null));
        await app.SaveChangesAsync();
        var arrest = new Arrest(Database.TenantId, Database.AgencyId, name.Id,
            DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-1).AddHours(10), DateTimeKind.Unspecified),
            "AR-" + Random.Shared.Next(100000, 999999), null);
        if (unit is { } owning)
            ((IUnitOwned)arrest).StampOwningUnit(owning);
        app.Arrests.Add(arrest);
        await app.SaveChangesAsync();
        app.ArrestReadModels.Add(ArrestReadModel.From(arrest, null));
        await app.SaveChangesAsync();
        return (arrest.Id, name.Id);
    }

    private AppDbContext ContextFor(PermissionScope? juvenileScope) => new(
        new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
        new TestTenantProvider(Database.TenantId, Database.AgencyId),
        new TestDomainEventDispatcher(),
        recordAccess: new FixedAccess(RecordAccess.For(
            Database.AgencyId, Officer, p => p is Permissions.ArrestRead or Permissions.NameRead || (p == Permissions.RestrictedJuvenile && juvenileScope is not null),
            null,
            p => p == Permissions.RestrictedJuvenile ? juvenileScope : PermissionScope.Agency,
            // Officer works North, in a division that holds North and South; Vice is another division's.
            () => new ScopeUnits(true, [North], [North, South]))));

    [PostgresFact]
    public async Task A_restricted_grant_at_a_narrower_scope_qualifies_only_within_it_on_postgres()
    {
        var (inNorth, northName) = await JuvenileArrestAsync(North);
        var (inSouth, southName) = await JuvenileArrestAsync(South);
        var (inVice, viceName) = await JuvenileArrestAsync(Vice);
        var (unowned, unownedName) = await JuvenileArrestAsync(null);
        await using (var app = Database.CreateAppContext())
            Assert.Equal(4, await app.RestrictedRecords.CountAsync(r => (r.Restrictions & (int)RecordRestrictions.Juvenile) != 0));

        var all = new[] { inNorth, inSouth, inVice, unowned };
        var nameOf = new Dictionary<Guid, Guid> { [inNorth] = northName, [inSouth] = southName, [inVice] = viceName, [unowned] = unownedName };
        var expected = new Dictionary<PermissionScope, Guid[]>
        {
            [PermissionScope.Agency] = [inNorth, inSouth, inVice, unowned],
            [PermissionScope.Division] = [inNorth, inSouth, unowned],
            [PermissionScope.Unit] = [inNorth, unowned],
        };
        foreach (var (scope, seen) in expected.Select(e => ((PermissionScope?)e.Key, e.Value)).Append((null, [])))
        {
            await using var officer = ContextFor(scope);
            var access = officer.Access;
            var byFilter = await officer.Arrests.Where(a => all.Contains(a.Id)).Select(a => a.Id).ToListAsync();
            var byReadModel = await officer.ArrestReadModels.WhereVisibleTo(access).Where(a => all.Contains(a.Id)).Select(a => a.Id).ToListAsync();
            // The restriction test that looks the record's unit up by its type, as involvements, NIBRS reports and names use it.
            var byLookup = await officer.ArrestReadModels.WhereRestrictionsAllow(access, a => a.Id).Where(a => all.Contains(a.Id)).Select(a => a.Id).ToListAsync();
            Assert.Equal(seen.Order(), byFilter.Order());
            Assert.Equal(seen.Order(), byReadModel.Order());
            Assert.Equal(seen.Order(), byLookup.Order());

            // Each juvenile's name shows only through a record the officer may see.
            var names = nameOf.Values.ToList();
            var namesByFilter = await officer.Names.Where(n => names.Contains(n.Id)).Select(n => n.Id).ToListAsync();
            var namesByReadModel = await officer.NameReadModels.WhereVisibleTo(access).Where(n => names.Contains(n.Id)).Select(n => n.Id).ToListAsync();
            var shown = seen.Select(id => nameOf[id]).Order().ToList();
            Assert.Equal(shown, namesByFilter.Order());
            Assert.Equal(shown, namesByReadModel.Order());
        }
    }

    private sealed class FixedAccess(RecordAccess access) : IRecordAccessContext
    {
        public RecordAccess Current => access;
    }
}
