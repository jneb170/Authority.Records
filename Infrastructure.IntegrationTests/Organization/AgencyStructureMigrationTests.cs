using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Organization;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Organization;

/// <summary>
/// The SQLite migration that adds the agency structure (production runs SQLite): each item of the retired
/// <c>InvestigativeUnit</c> picklist becomes a top-level unit with the same id, so cases keep their unit (roadmap 1.3).
/// </summary>
public sealed class AgencyStructureMigrationTests : IDisposable
{
    private const string Before = "20261126204131_AddPropertyInvolvements";

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();

    public AgencyStructureMigrationTests() => _connection.Open();

    [Fact]
    public async Task Each_investigative_unit_becomes_a_unit_with_the_same_id()
    {
        await using var db = NewDb();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Before);

        var active = Guid.NewGuid();
        var inactive = Guid.NewGuid();
        var deleted = Guid.NewGuid();
        var otherType = Guid.NewGuid();
        InsertPicklistItem(active, PicklistTypes.Retired.InvestigativeUnit, "PropertyCrimes", "Property Crimes", isActive: true);
        InsertPicklistItem(inactive, PicklistTypes.Retired.InvestigativeUnit, "Vice", "Vice", isActive: false);
        InsertPicklistItem(deleted, PicklistTypes.Retired.InvestigativeUnit, "Juvenile", "Juvenile", isActive: true, isDeleted: true);
        InsertPicklistItem(otherType, PicklistTypes.CaseActivityType, "Canvass", "Canvass", isActive: true);

        await migrator.MigrateAsync();

        // Read back through EF Core, so the rows are ones the application can load and use.
        var units = await db.OrgUnits.AsNoTracking().IgnoreQueryFilters().ToDictionaryAsync(u => u.Id);
        Assert.Equal(3, units.Count);
        Assert.DoesNotContain(otherType, units.Keys);

        var property = units[active];
        Assert.Equal((_agencyId, (Guid?)null, "Property Crimes", "PropertyCrimes", OrgUnitKind.Unit, "Investigative unit", true),
            (property.AgencyId, property.ParentId, property.Name, property.Code, property.Kind, property.TypeLabel, property.IsActive));
        Assert.Equal(OrgUnit.Segment(active), property.Path);
        Assert.Equal([active], property.AncestorsAndSelf());

        // An inactive or deleted item stays as an inactive unit, so an old case still shows its name.
        Assert.False(units[inactive].IsActive);
        Assert.False(units[deleted].IsActive);
        Assert.False(units[deleted].IsDeleted);
        Assert.Equal("Juvenile", units[deleted].Name);
    }

    [Fact]
    public async Task A_database_with_no_investigative_units_gets_none()
    {
        await using var db = NewDb();
        await db.GetService<IMigrator>().MigrateAsync();

        Assert.Empty(await db.OrgUnits.IgnoreQueryFilters().ToListAsync());
    }

    private void InsertPicklistItem(Guid id, string type, string value, string label, bool isActive, bool isDeleted = false)
    {
        using var insert = _connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO PicklistItems (Id, JurisdictionId, AgencyId, PicklistType, Value, Label, SortOrder, IsActive,
                                       IsSystemDefault, IsDeleted, Version, CreatedAt, CreatedBy, RowVersion)
            VALUES ($id, $jurisdiction, $agency, $type, $value, $label, 0, $active, 1, $deleted, 0, '2026-01-02 03:04:05', $user, X'00')
            """;
        insert.Parameters.AddWithValue("$id", id.ToString().ToUpperInvariant()); // EF Core's SQLite GUID format
        insert.Parameters.AddWithValue("$jurisdiction", _jurisdictionId.ToString().ToUpperInvariant());
        insert.Parameters.AddWithValue("$agency", _agencyId.ToString().ToUpperInvariant());
        insert.Parameters.AddWithValue("$type", type);
        insert.Parameters.AddWithValue("$value", value);
        insert.Parameters.AddWithValue("$label", label);
        insert.Parameters.AddWithValue("$active", isActive ? 1 : 0);
        insert.Parameters.AddWithValue("$deleted", isDeleted ? 1 : 0);
        insert.Parameters.AddWithValue("$user", Guid.NewGuid().ToString().ToUpperInvariant());
        insert.ExecuteNonQuery();
    }

    private AppDbContext NewDb()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .ReplaceService<IMigrationsAssembly, SqliteMigrationsAssembly>()
            .Options;
        return new AppDbContext(options, new TestTenantProvider(_jurisdictionId), new TestDomainEventDispatcher());
    }

    public void Dispose() => _connection.Dispose();
}
