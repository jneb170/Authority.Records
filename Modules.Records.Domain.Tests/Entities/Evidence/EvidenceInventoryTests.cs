using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Domain.Tests.Entities.Evidence;

/// <summary>
/// Roadmap 1.11 PR 6, D19: a count of a storage location. What each scan finds against where the system places the item, what is left
/// at completion, an audit's conductor and witness, and that a closed count takes nothing more. Finding the items, the people who
/// handled them and the open counts is the handlers' (<c>EvidenceInventoryTests</c> in the integration tests).
/// </summary>
public class EvidenceInventoryTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);

    private static readonly EvidencePerson Tech = new(Guid.NewGuid(), "Tech Marsh", null);
    private static readonly EvidencePerson Lieutenant = new(Guid.NewGuid(), "Lt. Vance", null);
    private static readonly EvidencePerson Clerk = new(Guid.NewGuid(), "Clerk Osei", null);

    // MAIN, with a vault and a shelf in it, and the lot beside it.
    private static readonly (EvidencePlace Place, string Tree) Main = Location("MAIN", "/main/");
    private static readonly (EvidencePlace Place, string Tree) Vault = Location("VAULT", "/main/vault/");
    private static readonly (EvidencePlace Place, string Tree) Shelf = Location("SHELF", "/main/shelf/");
    private static readonly (EvidencePlace Place, string Tree) Lot = Location("LOT", "/lot/");

    private static (EvidencePlace, string) Location(string code, string tree) => (new EvidencePlace(Guid.NewGuid(), code, false, true), tree);

    private static EvidenceCountedItem Item(string tag, (EvidencePlace Place, string Tree)? at, EvidenceStatus status = EvidenceStatus.InStorage, int sequence = 2) =>
        new(Guid.NewGuid(), tag, sequence, status, at?.Place.Ref, at?.Tree);

    private static (EvidenceInventory Count, IReadOnlyList<EvidenceInventoryLine> Lines) Open(EvidenceInventoryKind kind = EvidenceInventoryKind.Inventory,
        IReadOnlyCollection<EvidenceCountedItem>? expected = null, EvidencePerson? conductor = null, EvidencePerson? witness = null,
        IReadOnlyCollection<Guid>? handled = null, EvidencePlace? place = null) =>
        EvidenceInventory.Open(Jurisdiction, Agency, kind, place ?? Main.Place, Main.Tree, conductor ?? Tech, conductor ?? Tech, witness, expected ?? [],
            handled ?? [], Now);

    private static EvidenceInventoryResult Scan(EvidenceInventory count, EvidenceCountedItem? item, (EvidencePlace Place, string Tree) at, EvidencePerson? by = null) =>
        Assert.Single(count.RecordScans(at.Place, at.Tree, [new EvidenceScan(item?.TagNumber ?? "OTHER-1", item, null)], by ?? Tech, Now.AddMinutes(1))).Result;

    private static string Refused(Action act) => Assert.Throws<DomainException>(act).Code;

    [Fact]
    public void Opening_records_a_line_for_each_item_expected_there_and_one_event_of_counts_only()
    {
        var (gun, cash) = (Item("EV-2", Vault, sequence: 5), Item("EV-1", Shelf, EvidenceStatus.Submitted, 1));
        var (count, lines) = Open(expected: [gun, cash], witness: Clerk);

        Assert.Equal((EvidenceInventoryStatus.Open, 2, 2), (count.Status, count.ExpectedCount, count.LastSequence));
        Assert.Equal((Main.Place.Id, "MAIN", "/main/"), (count.LocationId, count.LocationPath, count.SubtreePath));
        Assert.Equal((Tech.UserId, Tech.UserId, Clerk.UserId), (count.OpenedByUserId, count.ConductorUserId, count.WitnessUserId));
        Assert.Equal([("EV-1", 1), ("EV-2", 2)], lines.Select(l => (l.TagNumber, l.Sequence)));
        Assert.All(lines, l => Assert.Equal((EvidenceInventoryResult.Expected, null, count.Id), (l.Result, l.ScannedLocationId, l.EvidenceInventoryId)));
        Assert.Equal((gun.Id, 5, EvidenceStatus.InStorage, Vault.Place.Id, "VAULT"),
            (lines[1].EvidenceItemId, lines[1].ItemSequence, lines[1].ItemStatus, lines[1].ItemLocationId, lines[1].ItemLocationPath));

        var raised = Assert.IsType<EvidenceInventoryChangedDomainEvent>(Assert.Single(count.DomainEvents));
        Assert.Equal((EvidenceInventoryChanges.Opened, "Inventory", 2), (raised.Change, raised.Kind, raised.Expected));
        Assert.DoesNotContain("EV-1", raised.ToString());
    }

    [Fact]
    public void A_scan_is_compared_with_where_the_system_places_the_item()
    {
        var (count, _) = Open();
        Assert.Equal(EvidenceInventoryResult.Found, Scan(count, Item("EV-1", Vault), Vault));
        Assert.Equal(EvidenceInventoryResult.FoundElsewhere, Scan(count, Item("EV-2", Vault), Shelf));
        // In the room itself while the system has it on the room's shelf: elsewhere among the counted locations.
        Assert.Equal(EvidenceInventoryResult.FoundElsewhere, Scan(count, Item("EV-3", Shelf), Main));
        Assert.Equal(EvidenceInventoryResult.Unexpected, Scan(count, Item("EV-4", Lot), Shelf));
        Assert.Equal(EvidenceInventoryResult.Unexpected, Scan(count, Item("EV-5", null, EvidenceStatus.CheckedOut), Shelf));
        Assert.Equal(EvidenceInventoryResult.Unexpected, Scan(count, Item("EV-6", null, EvidenceStatus.Missing), Shelf));
        Assert.Equal(EvidenceInventoryResult.UnknownTag, Scan(count, null, Shelf));
        Assert.Equal(7, count.LastSequence);
    }

    [Fact]
    public void A_batch_sent_again_adds_nothing_and_a_tag_scanned_twice_in_it_is_one_line()
    {
        var item = Item("EV-1", Vault);
        var (count, _) = Open(expected: [item]);
        var lines = count.RecordScans(Shelf.Place, Shelf.Tree, [new("EV-1", item, new(EvidenceInventoryResult.Expected, null)), new("EV-1", item, null)], Tech, Now);
        Assert.Equal((EvidenceInventoryResult.FoundElsewhere, Shelf.Place.Id, 2), (Assert.Single(lines).Result, lines[0].ScannedLocationId, lines[0].Sequence));

        Assert.Empty(count.RecordScans(Shelf.Place, Shelf.Tree, [new("EV-1", item, new(EvidenceInventoryResult.FoundElsewhere, Shelf.Place.Id))], Tech, Now));
        Assert.Equal(2, count.LastSequence);
        // Scanned where it belongs after all: a new line, which is what the count then says of it.
        Assert.Equal(EvidenceInventoryResult.Found, Assert.Single(count.RecordScans(Vault.Place, Vault.Tree,
            [new("EV-1", item, new(EvidenceInventoryResult.FoundElsewhere, Shelf.Place.Id))], Tech, Now)).Result);
    }

    [Fact]
    public void Scans_are_1_to_200_at_a_time_in_a_counted_location()
    {
        var (count, _) = Open();
        EvidenceScan[] Tags(int n) => Enumerable.Range(1, n).Select(i => new EvidenceScan($"TAG-{i}", null, null)).ToArray();
        Assert.Equal(EvidenceInventory.ScansCode, Refused(() => count.RecordScans(Shelf.Place, Shelf.Tree, [], Tech, Now)));
        Assert.Equal(EvidenceInventory.ScansCode, Refused(() => count.RecordScans(Shelf.Place, Shelf.Tree, Tags(201), Tech, Now)));
        Assert.Equal(EvidenceInventory.ScanLocationCode, Refused(() => count.RecordScans(Lot.Place, Lot.Tree, Tags(1), Tech, Now)));
        Assert.Equal(200, count.RecordScans(Shelf.Place, Shelf.Tree, Tags(200), Tech, Now).Count);
    }

    [Fact]
    public void Completing_says_what_is_missing_and_what_moved_during_the_count_and_counts_the_discrepancies()
    {
        var (gone, moved) = (Item("EV-2", Vault), Item("EV-1", Shelf));
        var (count, _) = Open(expected: [gone, moved]);
        count.ClearDomainEvents();

        var lines = count.Complete([new(gone, false), new(moved with { Location = null, LocationTreePath = null, LastSequence = 3 }, true)],
            new EvidenceInventoryTally(10, 1, 2, 3, 0, 0), [], Tech, Now.AddHours(1));

        Assert.Equal([("EV-1", EvidenceInventoryResult.MovedDuringCount), ("EV-2", EvidenceInventoryResult.Missing)], lines.Select(l => (l.TagNumber, l.Result)));
        // What moved during the count is listed, and is no discrepancy.
        Assert.Equal((EvidenceInventoryStatus.Completed, Now.AddHours(1), 7), (count.Status, count.CompletedAtUtc, count.DiscrepancyCount));
        var raised = Assert.IsType<EvidenceInventoryChangedDomainEvent>(Assert.Single(count.DomainEvents));
        Assert.Equal((EvidenceInventoryChanges.Completed, 10, 1, 2, 3, 1, 1),
            (raised.Change, raised.Found, raised.FoundElsewhere, raised.Unexpected, raised.UnknownTag, raised.MovedDuringCount, raised.Missing));
    }

    [Fact]
    public void A_completed_or_cancelled_count_takes_nothing_more()
    {
        var (completed, _) = Open();
        completed.Complete([], new EvidenceInventoryTally(0, 0, 0, 0, 0, 0), [], Tech, Now);
        var (cancelled, _) = Open();
        cancelled.Cancel("  Fire alarm  ", Tech, Now);
        Assert.Equal((EvidenceInventoryStatus.Cancelled, "Fire alarm", (int?)null), (cancelled.Status, cancelled.CancelReason, cancelled.DiscrepancyCount));

        foreach (var count in new[] { completed, cancelled })
        {
            var sequence = count.LastSequence;
            Assert.Equal(EvidenceInventory.ClosedCode, Refused(() => count.RecordScans(Shelf.Place, Shelf.Tree, [new("EV-1", null, null)], Tech, Now)));
            Assert.Equal(EvidenceInventory.ClosedCode, Refused(() => count.Complete([], new EvidenceInventoryTally(0, 0, 0, 0, 0, 0), [], Tech, Now)));
            Assert.Equal(EvidenceInventory.ClosedCode, Refused(() => count.Cancel("Again", Tech, Now)));
            Assert.Equal(sequence, count.LastSequence);
        }
    }

    [Fact]
    public void Cancelling_needs_a_reason()
    {
        var (count, _) = Open();
        Assert.Equal(EvidenceInventory.ReasonCode, Refused(() => count.Cancel(" ", Tech, Now)));
        Assert.Equal(EvidenceInventory.ReasonCode, Refused(() => count.Cancel(new string('x', 501), Tech, Now)));
        Assert.Equal(EvidenceInventoryStatus.Open, count.Status);
    }

    [Fact]
    public void Neither_the_conductor_nor_the_witness_of_an_audit_has_handled_the_items_and_an_inventory_asks_neither()
    {
        Assert.Equal(EvidenceInventory.NotIndependentCode, Refused(() => Open(EvidenceInventoryKind.Audit, conductor: Lieutenant, handled: [Lieutenant.UserId])));
        Assert.Equal(EvidenceInventory.NotIndependentCode,
            Refused(() => Open(EvidenceInventoryKind.Audit, conductor: Lieutenant, witness: Clerk, handled: [Clerk.UserId])));
        Open(conductor: Tech, witness: Clerk, handled: [Tech.UserId, Clerk.UserId]);

        // Checked again on completion: one of them moved an item meanwhile.
        var (audit, _) = Open(EvidenceInventoryKind.Audit, conductor: Lieutenant, witness: Clerk);
        Assert.Equal(EvidenceInventory.NotIndependentCode,
            Refused(() => audit.Complete([], new EvidenceInventoryTally(0, 0, 0, 0, 0, 0), [Clerk.UserId], Lieutenant, Now)));
        Assert.Equal(EvidenceInventoryStatus.Open, audit.Status);
        audit.Complete([], new EvidenceInventoryTally(0, 0, 0, 0, 0, 0), [], Lieutenant, Now);
    }

    [Theory]
    [InlineData(EvidenceInventoryKind.Inventory)]
    [InlineData(EvidenceInventoryKind.Audit)]
    public void The_witness_is_never_the_conductor(EvidenceInventoryKind kind) =>
        Assert.Equal(EvidenceInventory.WitnessCode, Refused(() => Open(kind, conductor: Lieutenant, witness: Lieutenant with { Name = "L. Vance" })));

    [Fact]
    public void Only_the_conductor_scans_and_completes_an_audit_and_anyone_may_help_with_an_inventory()
    {
        var (audit, _) = Open(EvidenceInventoryKind.Audit, conductor: Lieutenant);
        Assert.Equal(EvidenceInventory.NotConductorCode, Refused(() => audit.RecordScans(Shelf.Place, Shelf.Tree, [new("EV-1", null, null)], Clerk, Now)));
        Assert.Equal(EvidenceInventory.NotConductorCode, Refused(() => audit.Complete([], new EvidenceInventoryTally(0, 0, 0, 0, 0, 0), [], Clerk, Now)));
        // One its conductor left open must not hold the location: someone else cancels it.
        audit.Cancel("The conductor left", Clerk, Now);
        Assert.Equal(Clerk.UserId, audit.ClosedByUserId);

        var (inventory, _) = Open();
        Assert.Single(inventory.RecordScans(Shelf.Place, Shelf.Tree, [new("EV-1", null, null)], Clerk, Now));
        inventory.Complete([], new EvidenceInventoryTally(0, 0, 0, 1, 0, 0), [], Clerk, Now);
        Assert.Equal(Clerk.Name, inventory.ClosedByName);
    }

    [Fact]
    public void A_count_is_of_a_location_in_use_and_expects_only_items_in_it()
    {
        Assert.Equal(EvidenceInventory.LocationCode, Refused(() => Open(place: Main.Place with { IsActive = false })));
        Assert.Throws<ArgumentException>(() => Open(expected: [Item("EV-1", Lot)]));
    }

    [Theory]
    [InlineData("/main/", "/main/", true)]
    [InlineData("/main/", "/main/vault/", true)]
    [InlineData("/main/vault/", "/main/", true)]
    [InlineData("/main/vault/", "/main/shelf/", false)]
    [InlineData("/main/", "/lot/", false)]
    public void Two_counts_overlap_when_one_location_is_the_others_or_holds_it(string a, string b, bool overlap)
    {
        Assert.Equal(overlap, EvidenceInventory.Overlap(a, b));
        Assert.Equal(overlap, EvidenceInventory.Overlap(b, a));
    }
}
