using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Npgsql;
using Shared.Infrastructure.Persistence;
using Shared.Infrastructure.Persistence.Migrations;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Holds on evidence (roadmap 1.11 PR 4a, D6, D9, D11) on a PostgreSQL built by the migrations: the triggers refuse changing, deleting
/// or truncating a hold or a release, as they do the chain; one hold lifted twice at once keeps one lift; the one query of every derived
/// hold runs there and finds each; and a hold placed after an item was read fails the save that read it. The rules themselves are
/// <c>EvidenceHoldFlowTests</c>'.
/// </summary>
public sealed class PostgresEvidenceHoldTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 20, 15, 0, 0, DateTimeKind.Utc);
    private static readonly EvidencePerson Commander = new(Guid.NewGuid(), "Commander Osei", null);
    private readonly PostgresTestDatabase? _database;
    private readonly TestCustodyKeys _keys = new();

    public PostgresEvidenceHoldTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;
        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.Migrate();
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _database?.Dispose();
        _keys.Dispose();
    }

    private AppDbContext Context() => new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_database!.ConnectionString).Options,
        new TestTenantProvider(_database.TenantId, _database.AgencyId), new TestDomainEventDispatcher(), custodyKeys: _keys.Ring);

    private Guid Jurisdiction => _database!.TenantId;
    private Guid Agency => _database!.AgencyId;

    /// <summary>An open incident that lists a property item, and that item in evidence from it.</summary>
    private async Task<(Guid Incident, Guid Item)> TakenInAsync()
    {
        await using var db = Context();
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Jurisdiction,
            AgencyId = Agency,
            Details = new IncidentDetails { IncidentNum = "26-HOLD0001", LocalNum = "", Description = "Test", CFSNum = "" },
        });
        incident.Open(new UserModificationContext(Commander.UserId), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        var property = new PropertyItem(Jurisdiction, Agency, new PropertyItemDetails
        {
            PropertyDescriptionCode = "25", SerialNumberState = PropertySerialStates.None, Description = "Duffel bag",
        });
        var role = new PicklistItem(Jurisdiction, Agency, PicklistTypes.PropertyInvolvementRole, "6", "Seized", 1);
        db.AddRange(incident, property, role);
        await db.SaveChangesAsync();
        db.PropertyInvolvements.Add(new PropertyInvolvement(Jurisdiction, Agency, InvolvementOwnerTypes.Incident, incident.Id, property, role.Id, null, 1, 1, Commander.UserId));

        var locker = EvidenceStorageLocation.Create(Jurisdiction, Agency, "DROP", "Drop locker", EvidenceLocationKind.Locker, true, null, 0, null);
        db.EvidenceStorageLocations.Add(locker);
        var intake = new EvidenceIntake(Jurisdiction, Agency, "EV-2026-000001", property.Id, InvolvementOwnerTypes.Incident, incident.Id, 1,
            ReportPropertySnapshot.Of(property, Commander.UserId),
            new EvidenceClassification(EvidenceCustodyReason.Evidence, EvidenceCategories.GeneralEvidence, EvidenceRetentionClasses.General, null, null),
            new EvidenceStateRules([], false, false), new EvidencePackage(1, "TaggedLooseItem", null, null, null, null), null);
        var (item, submitted) = EvidenceItem.TakeIn(intake, EvidenceDropOff.IntoLocation(new EvidencePlace(locker.Id, "DROP Drop locker", true, true)), null,
            new EvidenceAct(Commander, Now));
        db.EvidenceItems.Add(item);
        db.EvidenceCustodyEvents.Add(submitted);
        await db.SaveChangesAsync();
        return (incident.Id, item.Id);
    }

    private async Task<EvidenceHold> PlaceAsync(Guid itemId)
    {
        await using var db = Context();
        var hold = EvidenceHold.OnItem(await db.EvidenceItems.AsNoTracking().SingleAsync(i => i.Id == itemId),
            new EvidenceHoldTerms(EvidenceHoldReason.Prosecutor, null, null, "Asked by the DA."), Commander, Now);
        db.EvidenceHolds.Add(hold);
        await db.SaveChangesAsync();
        return hold;
    }

    private static EvidenceHoldRelease Lift(EvidenceHold hold, string reason) =>
        EvidenceHoldRelease.Lift(hold, "EV-2026-000001", reason, null, null, Commander, Now);

    [PostgresFact]
    public async Task The_triggers_refuse_changing_deleting_or_truncating_a_hold_or_a_release()
    {
        var hold = await PlaceAsync((await TakenInAsync()).Item);
        await using (var db = Context())
        {
            db.EvidenceHoldReleases.Add(Lift(hold, "The DA is done."));
            await db.SaveChangesAsync();
        }

        foreach (var (sql, table) in new[]
                 {
                     ("UPDATE \"EvidenceHolds\" SET \"Note\" = 'Edited by hand'", "EvidenceHolds"),
                     ("DELETE FROM \"EvidenceHoldReleases\"", "EvidenceHoldReleases"),
                     ("UPDATE \"EvidenceHoldReleases\" SET \"Reason\" = 'Edited by hand'", "EvidenceHoldReleases"),
                     ("TRUNCATE \"EvidenceHoldReleases\"", "EvidenceHoldReleases"),
                     ("TRUNCATE \"EvidenceHolds\" CASCADE", "EvidenceHold"),
                 })
        {
            await using var db = Context();
            var refusal = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(sql));
            Assert.Equal(EvidenceAppendOnlyTriggers.RefusedSqlState, refusal.SqlState);
            Assert.Contains(table, refusal.MessageText, StringComparison.Ordinal);
        }
        await using (var db = Context())
        {
            await db.EvidenceHoldReleases.Where(r => r.Id == Guid.Empty).ExecuteDeleteAsync(); // no row, nothing to refuse
            await Assert.ThrowsAsync<PostgresException>(() => db.EvidenceHolds.ExecuteDeleteAsync());
        }
        Assert.Equal(["Asked by the DA."], _database!.Query("SELECT \"Note\" FROM \"EvidenceHolds\""));
        Assert.Equal(["The DA is done."], _database.Query("SELECT \"Reason\" FROM \"EvidenceHoldReleases\""));
    }

    [PostgresFact]
    public async Task Two_lifts_of_one_hold_at_once_keep_one()
    {
        var hold = await PlaceAsync((await TakenInAsync()).Item);
        await using var second = Context();
        second.EvidenceHoldReleases.Add(Lift(hold, "Second to save."));
        await using (var first = Context())
        {
            first.EvidenceHoldReleases.Add(Lift(hold, "First to save."));
            await first.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        Assert.Equal(["First to save."], _database!.Query("SELECT \"Reason\" FROM \"EvidenceHoldReleases\""));
    }

    [PostgresFact]
    public async Task Every_derived_hold_is_found_and_one_placed_meanwhile_fails_the_save_that_read_the_item()
    {
        var (incident, itemId) = await TakenInAsync();
        await using (var db = Context())
        {
            var arrestee = new Name(Jurisdiction, Agency, NameTypes.Person, "DOYLE", "MARTY", null, null, null,
                new DateTime(1990, 4, 2), null, null, null, null, null, null, null, null, null, null, null, true, null);
            db.Names.Add(arrestee);
            var arrest = new Arrest(Jurisdiction, Agency, arrestee.Id, new DateTime(2026, 12, 1, 9, 0, 0), "AR-1", null);
            db.Arrests.Add(arrest);
            db.IncidentArrestLinks.Add(new IncidentArrestLink(Jurisdiction, incident, arrest.Id, Commander.UserId));
            var order = CourtOrder.Log(Jurisdiction, Agency, 2026, 1, CourtOrderKinds.For(StateProfile.Texas)[0],
                new CourtOrderDetails("County Court", "CR-1", "Example", null, null, "Marlowe Quill", null, null, false),
                new CourtOrderReceipt(new DateOnly(2026, 12, 10), CourtOrders.FromCourt, CourtOrders.SecureEmail), null,
                [new CourtOrderMatterDetails("Theft", new DateOnly(2025, 3, 9), null, null, null, null)], 30, new DateOnly(2026, 12, 12), Commander.UserId, Now);
            order.AddScopeLine(CourtOrders.IncidentRecord, incident, null, CourtOrders.Remove, null, "As the order says.", null, Commander.UserId, Now);
            db.CourtOrders.Add(order);
            await db.SaveChangesAsync();
        }

        await using var reading = Context();
        var item = await reading.EvidenceItems.SingleAsync(i => i.Id == itemId);
        var facts = (await EvidenceHoldFacts.ForItemsAsync(reading, [item], CancellationToken.None))[itemId];
        Assert.Equal([EvidenceHoldReason.CourtOrder, EvidenceHoldReason.ReportOpen, EvidenceHoldReason.ProsecutionPending], facts.Select(f => f.Reason).Order());
        Assert.Equal([itemId], await EvidenceHoldFacts.WhereOnHold(reading, reading.EvidenceItems).Select(i => i.Id).ToListAsync());

        await PlaceAsync(itemId);
        reading.TouchConcurrencyToken(item);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => reading.SaveChangesAsync());
    }
}
