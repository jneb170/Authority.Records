using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Locations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.11 PR 3c (D23, D24) on PostgreSQL, which production runs and the pipeline tests do not: the evidence items'
/// visibility rule as SQL, <c>evidence.read</c>'s scope (the item's people as parameters, the user's units as an array, the
/// case grants as a correlated <c>EXISTS</c>) and the restricted-report rule (the report's restriction as a correlated
/// <c>EXISTS</c>, lifted for a holder of <c>evidence.custody</c> or a user who qualifies), against items of another agency.
/// </summary>
public sealed class PostgresEvidenceVisibilityTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;
    private readonly TestCustodyKeys _keys = new();
    private int _tags;

    public PostgresEvidenceVisibilityTests()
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

    public void Dispose()
    {
        _database?.Dispose();
        _keys.Dispose();
    }

    private static readonly Guid North = Guid.NewGuid();
    private static readonly Guid South = Guid.NewGuid();
    private static readonly Guid Vice = Guid.NewGuid();
    private static readonly EvidencePerson Officer = new(Guid.NewGuid(), "Officer Quill", null);
    private static readonly EvidencePerson Other = new(Guid.NewGuid(), "Officer Marsh", null);

    private AppDbContext Writer(Guid agencyId) => new(
        new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
        new TestTenantProvider(Database.TenantId, agencyId),
        new TestDomainEventDispatcher(),
        custodyKeys: _keys.Ring);

    /// <summary>The agency's drop locker.</summary>
    private async Task<EvidenceStorageLocation> LockerAsync(Guid agencyId)
    {
        await using var db = Writer(agencyId);
        var tenant = new TestTenantProvider(Database.TenantId, agencyId);
        var id = await new CreateEvidenceLocationHandler(db, tenant).Handle(
            new CreateEvidenceLocationCommand("DROP", "Drop locker", EvidenceLocationKind.Locker, true, null, 0, null), CancellationToken.None);
        return await db.EvidenceStorageLocations.AsNoTracking().SingleAsync(l => l.Id == id);
    }

    private async Task<Guid> ReportAsync(Guid agencyId)
    {
        await using var db = Writer(agencyId);
        return await TestReports.SaveIncidentAsync(db, Database.TenantId, agencyId);
    }

    /// <summary>An item <paramref name="by"/> submitted into the locker from report <paramref name="report"/> (one of its own unless named), owned by <paramref name="unit"/>.</summary>
    private async Task<Guid> ItemAsync(Guid agencyId, EvidenceStorageLocation locker, EvidencePerson by, Guid? unit, Guid? report = null)
    {
        await using var db = Writer(agencyId);
        var property = new PropertyItem(Database.TenantId, agencyId, new PropertyItemDetails
        {
            PropertyDescriptionCode = "07",
            SerialNumberState = PropertySerialStates.None,
        });
        db.PropertyItems.Add(property);
        await db.SaveChangesAsync();

        var intake = new EvidenceIntake(Database.TenantId, agencyId, $"EV-2026-{++_tags:D6}", property.Id, InvolvementOwnerTypes.Incident,
            report ?? await ReportAsync(agencyId), 1,
            ReportPropertySnapshot.Of(property, by.UserId),
            new EvidenceClassification(EvidenceCustodyReason.Evidence, EvidenceCategories.GeneralEvidence, EvidenceRetentionClasses.General, null, null),
            new EvidenceStateRules([], false, false),
            new EvidencePackage(1, null, null, null, null, null),
            null);
        var place = new EvidencePlace(locker.Id, "DROP Drop locker", locker.IsTemporary, locker.IsActive);
        var (item, submitted) = EvidenceItem.TakeIn(intake, EvidenceDropOff.IntoLocation(place), null, new EvidenceAct(by, DateTime.UtcNow));
        if (unit is { } owning)
            ((IUnitOwned)item).StampOwningUnit(owning);
        db.EvidenceItems.Add(item);
        db.EvidenceCustodyEvents.Add(submitted);
        await db.SaveChangesAsync();
        return item.Id;
    }

    /// <summary>
    /// A context for the officer, who holds <c>evidence.read</c> at <paramref name="scope"/> and <paramref name="others"/>, works
    /// North, in a division that holds North and South.
    /// </summary>
    private AppDbContext Reader(PermissionScope scope, params string[] others)
    {
        string[] held = [Permissions.EvidenceRead, .. others];
        return new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
            new TestTenantProvider(Database.TenantId, Database.AgencyId),
            new TestDomainEventDispatcher(),
            recordAccess: new FixedAccess(RecordAccess.For(
                Database.AgencyId, Officer.UserId, held.Contains, null,
                p => !held.Contains(p) ? null : p == Permissions.EvidenceRead ? scope : PermissionScope.Agency,
                () => new ScopeUnits(true, [North], [North, South]))));
    }

    [PostgresFact]
    public async Task The_evidence_rule_narrows_by_scope_and_the_reports_restriction_and_never_shows_another_agencys_item_on_postgres()
    {
        var locker = await LockerAsync(Database.AgencyId);
        var mine = await ItemAsync(Database.AgencyId, locker, Officer, North);
        var inSouth = await ItemAsync(Database.AgencyId, locker, Other, South);
        var inVice = await ItemAsync(Database.AgencyId, locker, Other, Vice);
        var unowned = await ItemAsync(Database.AgencyId, locker, Other, null);
        var assignedReport = await ReportAsync(Database.AgencyId);
        var assigned = await ItemAsync(Database.AgencyId, locker, Other, Vice, assignedReport);
        var restrictedReport = await ReportAsync(Database.AgencyId);
        var restricted = await ItemAsync(Database.AgencyId, locker, Other, North, restrictedReport);
        // Another agency's item, owned by the officer's own unit and submitted by them: still never seen.
        var otherAgency = Guid.NewGuid();
        var theirs = await ItemAsync(otherAgency, await LockerAsync(otherAgency), Officer, North);

        await using (var app = Writer(Database.AgencyId))
        {
            // The officer investigates the case on one report; another report is sensitive.
            app.Set<RecordAccessGrant>().Add(new RecordAccessGrant(Database.TenantId, Database.AgencyId, RestrictableRecordTypes.Incident,
                assignedReport, Officer.UserId, RecordAccessReason.Investigator, DateTime.UtcNow));
            app.Set<RestrictedRecord>().Add(new RestrictedRecord(restrictedReport, Database.TenantId, Database.AgencyId,
                RestrictableRecordTypes.Incident, RecordRestrictions.Sensitive, DateTime.UtcNow));
            await app.SaveChangesAsync();
        }

        Guid[] all = [mine, inSouth, inVice, unowned, assigned, restricted, theirs];
        var expected = new Dictionary<PermissionScope, Guid[]>
        {
            [PermissionScope.Own] = [mine],
            [PermissionScope.Assigned] = [mine, assigned],
            [PermissionScope.Unit] = [mine, assigned, unowned],
            [PermissionScope.Division] = [mine, assigned, unowned, inSouth],
            [PermissionScope.Agency] = [mine, assigned, unowned, inSouth, inVice],
        };
        foreach (var (scope, seen) in expected)
        {
            await using var officer = Reader(scope);
            Assert.Equal(seen.Order(), (await officer.EvidenceItems.WhereVisibleTo(officer.Access).Where(i => all.Contains(i.Id))
                .Select(i => i.Id).ToListAsync()).Order());
            Assert.Equal(seen.Length, await officer.EvidenceItems.WhereVisibleTo(officer.Access).CountAsync(i => all.Contains(i.Id)));

            // A custodian sees the restricted report's item within their scope; so does a user who qualifies for the report.
            var withRestricted = scope is PermissionScope.Unit or PermissionScope.Division or PermissionScope.Agency ? [.. seen, restricted] : seen;
            await using var custodian = Reader(scope, Permissions.EvidenceCustody);
            Assert.Equal(withRestricted.Order(), (await custodian.EvidenceItems.WhereVisibleTo(custodian.Access).Where(i => all.Contains(i.Id))
                .Select(i => i.Id).ToListAsync()).Order());
            await using var qualified = Reader(scope, Permissions.RestrictedSensitive);
            Assert.Equal(withRestricted.Order(), (await qualified.EvidenceItems.WhereVisibleTo(qualified.Access).Where(i => all.Contains(i.Id))
                .Select(i => i.Id).ToListAsync()).Order());
        }

        // A sealed report's item (roadmap 1.20): nobody sees it but a custodian of records, whatever other category they hold; the property
        // room, within its scope, is told of it by its tag alone.
        var sealedReport = await ReportAsync(Database.AgencyId);
        var sealedItem = await ItemAsync(Database.AgencyId, locker, Other, North, sealedReport);
        await using (var app = Writer(Database.AgencyId))
        {
            app.Set<RestrictedRecord>().Add(new RestrictedRecord(sealedReport, Database.TenantId, Database.AgencyId,
                RestrictableRecordTypes.Incident, RecordRestrictions.Sealed, DateTime.UtcNow));
            await app.SaveChangesAsync();
        }
        await using (var everyCategory = Reader(PermissionScope.Agency,
                         Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive, Permissions.RestrictedInternal))
        {
            var seen = await everyCategory.EvidenceItems.WhereVisibleTo(everyCategory.Access).Where(i => i.Id == sealedItem || i.Id == restricted)
                .Select(i => i.Id).ToListAsync();
            Assert.Equal([restricted], seen);
        }
        foreach (var (scope, told) in new[] { (PermissionScope.Agency, true), (PermissionScope.Unit, true), (PermissionScope.Own, false) })
        {
            await using var custodian = Reader(scope, Permissions.EvidenceCustody);
            Assert.False(await custodian.EvidenceItems.WhereVisibleTo(custodian.Access).AnyAsync(i => i.Id == sealedItem));
            Assert.Equal(told ? [sealedItem] : [], await custodian.EvidenceItems.WhereTagOnlyTo(custodian.Access).Select(i => i.Id).ToArrayAsync());
            Assert.Equal(told, await custodian.EvidenceItems.WhereVisibleOrTagOnlyTo(custodian.Access).AnyAsync(i => i.Id == sealedItem));
        }

        // The list, in every order: it comes after the others but in the order of the tags, and a filter that would tell more leaves it out.
        await using (var custodian = Reader(PermissionScope.Agency, Permissions.EvidenceCustody))
        {
            var list = new GetEvidenceItemsPageHandler(custodian, new TestTenantProvider(Database.TenantId, Database.AgencyId), new Utc());
            async Task<IReadOnlyList<EvidenceItemListItemDto>> ListAsync(GetEvidenceItemsPageQuery query) =>
                (await list.Handle(query with { PageSize = 100 }, CancellationToken.None)).Items;
            foreach (var sort in new[] { EvidenceListSortFields.Intake, EvidenceListSortFields.Due, EvidenceListSortFields.Tag })
                foreach (var descending in new[] { false, true })
                {
                    var rows = await ListAsync(new(SortField: sort, SortDescending: descending));
                    Assert.Equal(7, rows.Count);
                    Assert.Equal(sealedItem, Assert.Single(rows, r => r.TagOnly).Id);
                    // The newest tag of them all, so by tag it is the last going up and the first going down.
                    Assert.Equal(sealedItem, rows[sort == EvidenceListSortFields.Tag && descending ? 0 : ^1].Id);
                }
            Assert.Equal([sealedItem], (await ListAsync(new(OnHold: true))).Select(r => r.Id));
            Assert.DoesNotContain(await ListAsync(new(Status: EvidenceStatus.Submitted)), r => r.TagOnly);
        }
        await using (var records = Reader(PermissionScope.Agency, Permissions.EvidenceCustody, Permissions.RestrictedSealed))
        {
            Assert.True(await records.EvidenceItems.WhereVisibleTo(records.Access).AnyAsync(i => i.Id == sealedItem));
            Assert.Empty(await records.EvidenceItems.WhereTagOnlyTo(records.Access).ToListAsync());
        }

        // Without evidence.read, nothing.
        await using var none = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
            new TestTenantProvider(Database.TenantId, Database.AgencyId),
            new TestDomainEventDispatcher(),
            recordAccess: new FixedAccess(RecordAccess.For(Database.AgencyId, Officer.UserId, p => p == Permissions.EvidenceCustody)));
        Assert.Equal(0, await none.EvidenceItems.WhereVisibleTo(none.Access).CountAsync());
    }

    private sealed class Utc : IAgencyTimeZoneProvider
    {
        public TimeZoneInfo GetTimeZone(Guid agencyId) => TimeZoneInfo.Utc;
    }

    private sealed class FixedAccess(RecordAccess access) : IRecordAccessContext
    {
        public RecordAccess Current => access;
    }
}
