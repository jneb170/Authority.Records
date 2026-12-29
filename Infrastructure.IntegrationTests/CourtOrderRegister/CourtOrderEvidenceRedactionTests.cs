using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Locations;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
using Shared.Infrastructure.CourtOrderRegister;
using Shared.Infrastructure.Persistence.Migrations;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// A person taken out of a record that has evidence (roadmap 1.20 PR 4d, second part): the evidence stays with its record, and what its rows say of the
/// person in typed words is read and marked as any text of a record that stays. The database's own part, the triggers, is tested on PostgreSQL
/// (<c>PostgresCourtOrderEvidenceTests</c>).
/// </summary>
public sealed class CourtOrderEvidenceRedactionTests : CourtOrderEvidenceHarness
{
    private readonly TestCustodyKeys _custodyKeys = new();

    // The rings the check of a chain reads, and the interceptor that vouches for each entry of the trail with them.
    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        _custodyKeys.AddTo(services);
    }

    public override void Dispose()
    {
        base.Dispose();
        _custodyKeys.Dispose();
    }

    [Fact]
    public Task A_person_is_taken_out_of_what_the_chain_says_and_again_after_a_restore() => APersonIsTakenOutOfWhatTheChainSaysAsync();

    /// <summary>
    /// The backup is from while the item was out, and the person had it. Who holds an item now is changed by checking it in alone, so the repeated removal leaves
    /// that and all the rest goes. It is not found back at every check from then on, with an entry and an alert each time that say that records were removed again.
    /// </summary>
    [Fact]
    public async Task What_a_backup_says_of_whoever_holds_an_item_is_left_once_and_not_reported_at_every_check()
    {
        var r = await SharedReportAsync();
        var item = await PlantAsync("EvidenceItems", ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId), ("Status", EvidenceStatus.Disposed));
        var handed = await PlantAsync("EvidenceCustodyEvents", ("EvidenceItemId", item), ("Sequence", 1), ("ToPartyPersonName", "Marlowe Quillfeather"), ("Reason", "Quillfeather asked"));
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        await ReadTextsAsync(orderId, "Quillfeather", "Marlowe");
        BackUp();
        await CarryOutAsync(orderId);
        await RestoreAsync();
        await DrainRefusalChecksAsync();
        await using (var db = CreateDb())
            await db.EvidenceItems.IgnoreQueryFilters().Where(i => i.Id == item)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, EvidenceStatus.CheckedOut).SetProperty(i => i.HolderPartyPersonName, "Marlowe Quillfeather"));

        Assert.Equal(2, (await CheckAsync()).RemovedAgain);
        Assert.Equal(("Marlowe Quillfeather", "[redacted] asked"), (await SaysAsync("ToPartyPersonName"), await SaysAsync("Reason")));
        var rows = (await RowsOfTheCheckAsync()).Count;
        var alerts = (await AlertsAsync()).Select(a => (a.Id, a.Count)).ToList();

        Assert.Equal(new CourtOrderRestoreReport(2, 0, 0, 0, 0), await CheckAsync());
        Assert.Equal(rows, (await RowsOfTheCheckAsync()).Count);
        Assert.Equal(alerts, (await AlertsAsync()).Select(a => (a.Id, a.Count)));

        // Checked in: what the chain says of them is taken out as the order said.
        await using (var db = CreateDb())
            await db.EvidenceItems.IgnoreQueryFilters().Where(i => i.Id == item)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, EvidenceStatus.InStorage).SetProperty(i => i.HolderPartyPersonName, (string?)null));
        await CheckAsync();
        Assert.Equal("[redacted] [redacted]", await SaysAsync("ToPartyPersonName"));

        Task<string?> SaysAsync(string column) => TextOfAsync("EvidenceCustodyEvents", column, handed);
    }

    /// <summary>
    /// The exemption names its columns by hand and is frozen once merged. A typed column added to one of these tables is read in the review like any other, so it
    /// needs a new exemption and a migration, or the redaction somebody marks would be refused by the database.
    /// </summary>
    [Fact]
    public void Every_typed_word_the_review_reads_of_an_insert_only_row_is_one_the_database_lets_a_court_order_redact()
    {
        using var db = CreateDb();
        var tables = new CourtOrderTables(db);
        IEnumerable<string> ReadOf(string table) => CourtOrderStoreCatalog.Find(table)!.FreeText.SelectMany(tables[table].Columns).Distinct().Order(StringComparer.Ordinal);

        foreach (var table in EvidenceCourtOrderExemption.InsertOnlyTables)
            Assert.Equal(ReadOf(table), EvidenceCourtOrderRedaction.Texts.GetValueOrDefault(table, []).Order(StringComparer.Ordinal));
        // Of the tables no trigger watches, the one text that only an act can change is who holds the item now.
        foreach (var table in new[] { "EvidenceItems", "EvidenceDispositionRequests", "EvidenceDispositionItems" })
            Assert.Equal(table == "EvidenceItems" ? ["HolderPartyPersonName"] : [], ReadOf(table).Where(tables[table].Fixed.Contains));
    }

    /// <summary>
    /// What an entry of the chain said at the time is vouched for by the audit trail, and a redaction changes the entry and empties what the trail kept of it. So
    /// the check that a chain of custody for court prints says of the entry that it could not be checked, and never that somebody altered it.
    /// </summary>
    [Fact]
    public async Task A_chain_that_was_redacted_could_not_be_checked_and_did_not_fail()
    {
        var r = await WithoutTextArrestAsync();
        await Send(new SeedEvidenceDefaultsCommand());
        Guid drop;
        await using (var db = CreateDb())
            drop = await db.EvidenceStorageLocations.Where(l => l.AgencyId == AgencyA && l.Code == "MAIN-DROP").Select(l => l.Id).SingleAsync();
        var property = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "07", IsIdentifiable = true, SerialNumberState = PropertySerialStates.Known, SerialNumber = "HLD000001", Description = "Quillfeather's phone",
        }))).Id;
        var entry = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, property,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, NibrsCodes.LossSeized), null));
        var item = (await Send(new TakeEvidenceInCommand(InvolvementOwnerTypes.Incident, r.IncidentId, entry, EvidenceCustodyReason.Evidence,
            EvidenceCategories.GeneralEvidence, new EvidenceValuesInput(1, "PaperBag", "S-1"), DropOffLocationId: drop))).Id;
        await DeliverOutboxAsync();
        Assert.All((await CheckChainAsync()).Events.Values, e => Assert.Equal(EvidenceEventCheck.Verified, e));

        // The item was dealt with, and the person's arrest goes. The report stays, with an item that says whose it was.
        await SetStatusAsync(item, EvidenceStatus.Disposed);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ReadTextsAsync(orderId, "Quillfeather");
        await CarryOutAsync(orderId);

        await using (var db = CreateDb())
            Assert.Equal("[redacted]'s phone", (await db.EvidenceItems.SingleAsync(i => i.Id == item)).IntakeCopy.Description);
        var check = await CheckChainAsync();
        Assert.NotEmpty(check.Events);
        Assert.All(check.Events.Values, e => Assert.Equal(EvidenceEventCheck.NotChecked, e));
        Assert.Empty(check.EntriesWithoutEvent);

        async Task<EvidenceChainCheck> CheckChainAsync()
        {
            await using var db = CreateDb();
            return await _custodyKeys.Verification().CheckAsync(db, await db.EvidenceItems.SingleAsync(i => i.Id == item),
                await db.EvidenceCustodyEvents.Where(e => e.EvidenceItemId == item).OrderBy(e => e.Sequence).ToListAsync(), CancellationToken.None);
        }
    }
}
