using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Domain.Tests.Entities.Evidence;

/// <summary>
/// Roadmap 1.11, D10: the storage location tree's own rules (codes, an address for a facility only, at most six levels, no
/// cycles, a parent active and of the same agency, a move rewrites the subtree's path, nothing moves or is deactivated while it
/// holds items), deactivation and reactivation, and the event each change raises, which carries no typed name or address.
/// Unique codes need other rows and are checked by the application layer (API tests).
/// </summary>
public sealed class EvidenceStorageLocationTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();

    private static EvidenceStorageLocation Location(string code, EvidenceStorageLocation? parent = null,
        EvidenceLocationKind kind = EvidenceLocationKind.Shelf, Guid? agency = null)
    {
        var location = EvidenceStorageLocation.Create(Jurisdiction, agency ?? Agency, code, code + " name", kind, false, null, 0, parent);
        location.ClearDomainEvents();
        return location;
    }

    [Fact]
    public void A_location_is_created_active_with_its_code_upper_cased_and_its_creation_recorded_without_its_name_or_address()
    {
        var facility = EvidenceStorageLocation.Create(Jurisdiction, Agency, " main-1 ", "  Main property room ", EvidenceLocationKind.Facility,
            isTemporary: false, address: " 1 Secret Way ", sortOrder: 2, parent: null);

        Assert.Equal(("MAIN-1", "Main property room", EvidenceLocationKind.Facility, "1 Secret Way", 2, true, (Guid?)null, 1),
            (facility.Code, facility.Name, facility.Kind, facility.Address, facility.SortOrder, facility.IsActive, facility.ParentId, facility.Depth));
        Assert.Equal(EvidenceStorageLocation.Segment(facility.Id), facility.Path);
        Assert.Equal("LOC:MAIN-1", facility.LabelBarcode);

        var created = Assert.IsType<EvidenceLocationChangedDomainEvent>(Assert.Single(facility.DomainEvents));
        Assert.Equal((facility.Id, Jurisdiction, Agency, EvidenceLocationChanges.Created, "MAIN-1", "Facility"),
            (created.LocationId, created.JurisdictionId, created.AgencyId, created.Change, created.Code, created.Kind));
        Assert.DoesNotContain("Secret", created.ToString());
        Assert.DoesNotContain("property room", created.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("LOC:1")]
    [InlineData("SHELF 1")]
    [InlineData("SHELF/1")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTU")] // 21
    public void A_code_is_one_to_twenty_letters_digits_and_dashes(string code)
    {
        var refused = Assert.Throws<DomainException>(() =>
            EvidenceStorageLocation.Create(Jurisdiction, Agency, code, "Shelf", EvidenceLocationKind.Shelf, false, null, 0, null));
        Assert.Equal(EvidenceStorageLocation.CodeCode, refused.Code);
    }

    [Fact]
    public void Only_a_facility_has_an_address_and_a_name_and_order_are_bounded()
    {
        Assert.Equal(EvidenceStorageLocation.AddressCode, Assert.Throws<DomainException>(() =>
            EvidenceStorageLocation.Create(Jurisdiction, Agency, "S1", "Shelf", EvidenceLocationKind.Shelf, false, "1 Main St", 0, null)).Code);
        Assert.Equal(EvidenceStorageLocation.NameCode, Assert.Throws<DomainException>(() =>
            EvidenceStorageLocation.Create(Jurisdiction, Agency, "S1", " ", EvidenceLocationKind.Shelf, false, null, 0, null)).Code);
        Assert.Equal(EvidenceStorageLocation.NameCode, Assert.Throws<DomainException>(() =>
            EvidenceStorageLocation.Create(Jurisdiction, Agency, "S1", new string('n', 101), EvidenceLocationKind.Shelf, false, null, 0, null)).Code);
        Assert.Equal(EvidenceStorageLocation.SortOrderCode, Assert.Throws<DomainException>(() =>
            EvidenceStorageLocation.Create(Jurisdiction, Agency, "S1", "Shelf", EvidenceLocationKind.Shelf, false, null, -1, null)).Code);
        Assert.Equal(EvidenceStorageLocation.KindCode, Assert.Throws<DomainException>(() =>
            EvidenceStorageLocation.Create(Jurisdiction, Agency, "S1", "Shelf", (EvidenceLocationKind)42, false, null, 0, null)).Code);

        // A facility that becomes a room keeps no address: the change is refused until the address is cleared.
        var facility = Location("F1", kind: EvidenceLocationKind.Facility);
        facility.Update("F1", "F1 name", EvidenceLocationKind.Facility, false, "1 Main St", 0, codeUsed: false);
        Assert.Equal(EvidenceStorageLocation.AddressCode, Assert.Throws<DomainException>(() =>
            facility.Update("F1", "F1 name", EvidenceLocationKind.Room, false, "1 Main St", 0, codeUsed: false)).Code);
    }

    [Fact]
    public void The_tree_is_at_most_six_levels_deep()
    {
        EvidenceStorageLocation? parent = null;
        for (var level = 1; level <= EvidenceStorageLocation.MaxDepth; level++)
        {
            parent = Location($"L{level}", parent);
            Assert.Equal(level, parent.Depth);
        }

        Assert.Equal(EvidenceStorageLocation.DepthCode, Assert.Throws<DomainException>(() => Location("L7", parent)).Code);
    }

    [Fact]
    public void A_parent_is_active_and_of_the_same_agency()
    {
        var theirs = Location("THEIRS", agency: Guid.NewGuid());
        Assert.Equal(EvidenceStorageLocation.ParentCode, Assert.Throws<DomainException>(() => Location("MINE", theirs)).Code);

        var inactive = Location("OLD");
        inactive.Deactivate(hasActiveChildren: false, holdsItems: false);
        Assert.Equal(EvidenceStorageLocation.ParentInactiveCode, Assert.Throws<DomainException>(() => Location("NEW", inactive)).Code);
    }

    [Fact]
    public void A_move_rewrites_the_subtree_and_is_recorded_on_the_location()
    {
        var room = Location("ROOM", kind: EvidenceLocationKind.Room);
        var vault = Location("VAULT", kind: EvidenceLocationKind.Vault);
        var shelf = Location("SHELF", room);
        var bin = Location("BIN", shelf);

        shelf.MoveTo(vault, [bin], holdsItems: false);

        Assert.Equal(vault.Id, shelf.ParentId);
        Assert.Equal(vault.Path + EvidenceStorageLocation.Segment(shelf.Id), shelf.Path);
        Assert.Equal(shelf.Path + EvidenceStorageLocation.Segment(bin.Id), bin.Path);
        Assert.Equal(3, bin.Depth);
        var moved = Assert.IsType<EvidenceLocationChangedDomainEvent>(Assert.Single(shelf.DomainEvents));
        Assert.Equal((EvidenceLocationChanges.Moved, vault.Id), (moved.Change, moved.ParentId));
        // The parent and the locations beneath record nothing of their own: their rows are written by the save.
        Assert.Empty(vault.DomainEvents);
        Assert.Empty(bin.DomainEvents);

        // To the top.
        shelf.ClearDomainEvents();
        shelf.MoveTo(null, [bin], holdsItems: false);
        Assert.Equal((null, 1, 2), (shelf.ParentId, shelf.Depth, bin.Depth));
    }

    [Fact]
    public void A_move_is_refused_under_itself_while_it_holds_items_and_past_six_levels()
    {
        var room = Location("ROOM");
        var shelf = Location("SHELF", room);
        var bin = Location("BIN", shelf);

        Assert.Equal(EvidenceStorageLocation.CycleCode, Assert.Throws<DomainException>(() => room.MoveTo(bin, [shelf, bin], holdsItems: false)).Code);
        Assert.Equal(EvidenceStorageLocation.CycleCode, Assert.Throws<DomainException>(() => room.MoveTo(room, [shelf, bin], holdsItems: false)).Code);
        Assert.Equal(EvidenceStorageLocation.HoldsItemsCode,
            Assert.Throws<DomainException>(() => shelf.MoveTo(null, [bin], holdsItems: true)).Code);

        // A three-level subtree under a fourth level would make seven.
        EvidenceStorageLocation? deep = null;
        for (var level = 1; level <= 4; level++)
            deep = Location($"D{level}", deep);
        Assert.Equal(EvidenceStorageLocation.DepthCode, Assert.Throws<DomainException>(() => room.MoveTo(deep, [shelf, bin], holdsItems: false)).Code);
        Assert.Null(room.ParentId);
        Assert.Equal(3, bin.Depth);

        // Moving to where it is changes nothing.
        shelf.MoveTo(room, [bin], holdsItems: true);
        Assert.Empty(shelf.DomainEvents);
    }

    [Fact]
    public void Deactivation_waits_for_its_items_and_the_locations_beneath_it_and_reactivation_for_the_one_above()
    {
        var room = Location("ROOM");
        var shelf = Location("SHELF", room);

        Assert.Equal(EvidenceStorageLocation.HoldsItemsCode,
            Assert.Throws<DomainException>(() => shelf.Deactivate(hasActiveChildren: false, holdsItems: true)).Code);
        Assert.Equal(EvidenceStorageLocation.ActiveChildrenCode,
            Assert.Throws<DomainException>(() => room.Deactivate(hasActiveChildren: true, holdsItems: false)).Code);

        shelf.Deactivate(hasActiveChildren: false, holdsItems: false);
        room.Deactivate(hasActiveChildren: false, holdsItems: false);
        Assert.False(shelf.IsActive);
        Assert.Equal(EvidenceLocationChanges.Deactivated, Assert.IsType<EvidenceLocationChangedDomainEvent>(Assert.Single(shelf.DomainEvents)).Change);

        Assert.Equal(EvidenceStorageLocation.ParentInactiveCode, Assert.Throws<DomainException>(() => shelf.Reactivate(room)).Code);
        room.Reactivate(parent: null);
        shelf.Reactivate(room);
        Assert.True(shelf.IsActive);

        // Again changes nothing.
        shelf.ClearDomainEvents();
        shelf.Reactivate(room);
        Assert.Empty(shelf.DomainEvents);
    }

    [Fact]
    public void An_update_names_the_fields_that_changed_and_not_their_values()
    {
        var facility = Location("HQ", kind: EvidenceLocationKind.Facility);

        facility.Update("hq-2", "Headquarters annex", EvidenceLocationKind.Facility, true, "9 Quiet Lane", 4, codeUsed: false);

        var updated = Assert.IsType<EvidenceLocationChangedDomainEvent>(Assert.Single(facility.DomainEvents));
        Assert.Equal((EvidenceLocationChanges.Updated, "HQ-2", "code,name,temporary,address,order", "HQ"),
            (updated.Change, updated.Code, updated.ChangedFields, updated.PreviousCode));
        Assert.DoesNotContain("Quiet", updated.ToString());
        Assert.DoesNotContain("annex", updated.ToString());

        facility.ClearDomainEvents();
        facility.Update("HQ-2", "Headquarters annex", EvidenceLocationKind.Facility, true, " 9 Quiet Lane ", 4, codeUsed: false);
        Assert.Empty(facility.DomainEvents);
    }

    [Fact]
    public void A_used_code_is_fixed_and_everything_else_still_changes()
    {
        // The label on the shelf, a scan of it and the printed history name one place for good (roadmap 1.11 PR 7a).
        var shelf = Location("S1");
        var refused = Assert.Throws<DomainException>(() => shelf.Update("S2", "S1 name", EvidenceLocationKind.Shelf, false, null, 0, codeUsed: true));
        Assert.Equal(EvidenceStorageLocation.CodeUsedCode, refused.Code);
        Assert.Equal("S1", shelf.Code);

        // The same code in another letter case is the same code.
        shelf.Update(" s1 ", "Shelf one", EvidenceLocationKind.Shelf, true, null, 3, codeUsed: true);
        Assert.Equal(("S1", "Shelf one", true, 3), (shelf.Code, shelf.Name, shelf.IsTemporary, shelf.SortOrder));

        // A code that could not be one is refused as that, used or not.
        Assert.Equal(EvidenceStorageLocation.CodeCode, Assert.Throws<DomainException>(() =>
            shelf.Update("S 2", "Shelf one", EvidenceLocationKind.Shelf, true, null, 3, codeUsed: true)).Code);
    }
}
