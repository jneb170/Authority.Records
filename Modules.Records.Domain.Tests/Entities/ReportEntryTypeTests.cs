using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>An agency's "What happened?" types (roadmap 4.13, entry by type, E1 to E4): what a type may say inside its pattern.</summary>
public sealed class ReportEntryTypeTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();

    private static EntryTypeContent Content(
        string name = "Shoplifting", string pattern = EntryPatterns.Theft, string? kind = null, string[]? parts = null, string? hint = "At a shop",
        string? group = null) =>
        EntryTypeContent.Of(name, hint, group, pattern, kind, parts, sentencesStartNarrative: true);

    private static ReportEntryType New(EntryTypeContent? content = null, IEnumerable<Guid>? charges = null) =>
        ReportEntryType.Create(Jurisdiction, Agency, "own-1", content ?? Content(), 3, charges ?? []);

    [Fact]
    public void The_patterns_are_the_twelve_of_the_specification_each_named_once()
    {
        Assert.Equal(
            [
                "Theft", "VehicleBurglary", "Assault", "Vandalism", "Burglary", "StolenVehicle", "DrugsOrWeapon", "Fraud",
                "MissingPerson", "FoundProperty", "WelfareCheck", "Information",
            ],
            EntryPatterns.All.Select(p => p.Name));
        Assert.All(EntryPatterns.All, p => Assert.True(p.Name.Length <= EntryPatterns.NameMaxLength));
        // A kind files a code of its own pattern, and the four that are no crime file none.
        Assert.All(EntryPatterns.All, p => Assert.All(p.Kinds, k => Assert.Contains(k.OffenseCode, p.OffenseCodes)));
        Assert.All(EntryPatterns.All.Where(p => p.Group == EntryTypeGroups.NoCrime), p => Assert.False(p.FilesAnOffense));
        Assert.Equal(4, EntryPatterns.All.Count(p => p.Group == EntryTypeGroups.NoCrime));
        // A vehicle burglary is a theft from a motor vehicle for the state report, never a burglary (220).
        Assert.Equal(["23F", "23G"], EntryPatterns.Get(EntryPatterns.VehicleBurglary).OffenseCodes);
        // A stolen trailer, tractor, boat or aircraft is no motor vehicle: it is a theft. The motor vehicle's own offense goes first.
        Assert.Equal(["240", "23H"], EntryPatterns.Get(EntryPatterns.StolenVehicle).OffenseCodes);
    }

    [Fact]
    public void Create_keeps_what_was_chosen_in_stored_form_and_says_so_once_with_its_charges()
    {
        var charge = Guid.NewGuid();
        var type = New(Content("  Shoplifting  ", kind: "shoplifting", parts: ["witness", " SuspectVehicle "], hint: "  At a shop "), [charge, charge]);

        Assert.Equal(("Shoplifting", "At a shop", EntryTypeGroups.Crime, EntryPatterns.Theft, "Shoplifting"),
            (type.Name, type.Hint, type.Group, type.Pattern, type.Kind));
        // The pattern's own names, in the pattern's order.
        Assert.Equal([EntryParts.SuspectVehicle, EntryParts.Witness], type.OpenPartList);
        Assert.Equal([charge], type.ChargeIdList);
        Assert.False(type.FollowsStateCharges);
        Assert.True(type.IsActive);
        var saved = Assert.IsType<ReportEntryTypeSavedDomainEvent>(Assert.Single(type.DomainEvents));
        Assert.Equal((true, "Shoplifting", EntryPatterns.Theft), (saved.Created, saved.EntryTypeName, saved.Pattern));
        // A type with one charge puts it on reports by itself, so the event says which it is.
        Assert.Equal([charge], saved.ChargeIds!);
        Assert.Empty(saved.Changed);
    }

    [Fact]
    public void A_default_follows_its_states_charges_and_raises_nothing()
    {
        var type = ReportEntryType.Default(Guid.NewGuid(), Jurisdiction, Agency, "theft", Content("Theft"), 0);

        Assert.True(type.FollowsStateCharges);
        Assert.Empty(type.ChargeIdList);
        Assert.Empty(type.DomainEvents);
    }

    [Theory]
    [InlineData("", EntryPatterns.Theft, null, null, "entry-type.name")]
    [InlineData("Two\nlines", EntryPatterns.Theft, null, null, "entry-type.name")]
    [InlineData("Robbery", "Robbery", null, null, "entry-type.pattern")]
    // A kind of another pattern, and a kind on a pattern that has none.
    [InlineData("Card fraud", EntryPatterns.Theft, "CardOrCashMachine", null, "entry-type.kind")]
    [InlineData("Burglary", EntryPatterns.Burglary, "Shoplifting", null, "entry-type.kind")]
    // A part the pattern does not have.
    [InlineData("Stolen car", EntryPatterns.StolenVehicle, null, EntryParts.VictimVehicle, "entry-type.parts")]
    [InlineData("Welfare", EntryPatterns.WelfareCheck, null, EntryParts.Witness, "entry-type.parts")]
    public void What_is_outside_the_pattern_is_refused(string name, string pattern, string? kind, string? part, string code)
    {
        var refused = Assert.Throws<DomainException>(() => Content(name, pattern, kind, part is null ? null : [part]));

        Assert.Equal(code, refused.Code);
    }

    [Fact]
    public void A_name_a_hint_and_a_group_are_held_to_their_limits()
    {
        Assert.Equal("entry-type.name", Assert.Throws<DomainException>(() => Content(new string('n', ReportEntryTypes.NameMaxLength + 1))).Code);
        Assert.Equal("entry-type.hint", Assert.Throws<DomainException>(() => Content(hint: new string('h', ReportEntryTypes.HintMaxLength + 1))).Code);
        Assert.Equal("entry-type.group", Assert.Throws<DomainException>(() => Content(group: "Traffic")).Code);
        // An agency may move a type between the two groups.
        Assert.Equal(EntryTypeGroups.NoCrime, Content(group: "nocrime").Group);
    }

    [Fact]
    public void At_most_forty_types_are_on_at_once()
    {
        ReportEntryTypes.EnsureRoomForAnotherActive(ReportEntryTypes.MaxActive - 1);

        var refused = Assert.Throws<DomainException>(() => ReportEntryTypes.EnsureRoomForAnotherActive(ReportEntryTypes.MaxActive));

        Assert.Equal(40, ReportEntryTypes.MaxActive);
        Assert.Equal("entry-type.too-many-active", refused.Code);
    }

    [Fact]
    public void Update_never_changes_the_pattern_and_records_only_a_change()
    {
        var type = New();
        type.ClearDomainEvents();
        var before = type.Version;

        type.Update(Content(), []);
        Assert.Empty(type.DomainEvents);
        Assert.Equal(before, type.Version);

        Assert.Equal("entry-type.pattern-fixed",
            Assert.Throws<DomainException>(() => type.Update(Content(pattern: EntryPatterns.Fraud), [])).Code);

        Guid[] two = [Guid.NewGuid(), Guid.NewGuid()];
        type.Update(Content("Shop theft"), two);
        var saved = Assert.IsType<ReportEntryTypeSavedDomainEvent>(Assert.Single(type.DomainEvents));
        Assert.Equal((false, "Shop theft", "Shoplifting"), (saved.Created, saved.EntryTypeName, saved.PreviousEntryTypeName));
        Assert.Equal([ReportEntryTypeParts.Name, ReportEntryTypeParts.Charges], saved.Changed);
        Assert.Equal(two, saved.ChargeIds!);
        Assert.Empty(saved.PreviousChargeIds!);
        Assert.Equal(before + 1, type.Version);

        // The next change names only what it changed: the charges as they were are not told as changed.
        type.ClearDomainEvents();
        type.Update(Content("Shop theft", kind: "Shoplifting", hint: "In a shop"), two);
        saved = Assert.IsType<ReportEntryTypeSavedDomainEvent>(Assert.Single(type.DomainEvents));
        Assert.Equal([ReportEntryTypeParts.Hint, ReportEntryTypeParts.Kind], saved.Changed);
        Assert.Null(saved.PreviousEntryTypeName);
        Assert.Null(saved.PreviousChargeIds);

        // One of the two swapped for another is a change of charges, though the count is the same.
        type.ClearDomainEvents();
        type.Update(Content("Shop theft", kind: "Shoplifting", hint: "In a shop"), [two[0], Guid.NewGuid()]);
        saved = Assert.IsType<ReportEntryTypeSavedDomainEvent>(Assert.Single(type.DomainEvents));
        Assert.Equal([ReportEntryTypeParts.Charges], saved.Changed);
        Assert.Equal(two, saved.PreviousChargeIds!);
    }

    [Fact]
    public void A_types_place_is_held_to_its_limit()
    {
        var type = New();

        Assert.True(type.MoveTo(ReportEntryTypes.MaxSortOrder));
        Assert.Equal("entry-type.order", Assert.Throws<DomainException>(() => type.MoveTo(ReportEntryTypes.MaxSortOrder + 1)).Code);
        Assert.Equal("entry-type.order", Assert.Throws<DomainException>(() => type.MoveTo(-1)).Code);
        Assert.Equal("entry-type.order", Assert.Throws<DomainException>(
            () => ReportEntryType.Create(Jurisdiction, Agency, "own-2", Content(), int.MaxValue, [])).Code);
        Assert.Equal(ReportEntryTypes.MaxSortOrder, type.SortOrder);
    }

    [Fact]
    public void A_type_names_at_most_twenty_charges_and_no_empty_one()
    {
        Assert.Equal("entry-type.charges",
            Assert.Throws<DomainException>(() => New(charges: Enumerable.Range(0, ReportEntryTypes.MaxCharges + 1).Select(_ => Guid.NewGuid()))).Code);
        Assert.Equal("entry-type.charges", Assert.Throws<DomainException>(() => New(charges: [Guid.Empty])).Code);
    }

    [Fact]
    public void Switching_off_and_on_says_so_once_and_a_reorder_leaves_the_edition_as_it_was()
    {
        var type = New();
        type.ClearDomainEvents();

        type.SetActive(true);
        Assert.Empty(type.DomainEvents);
        type.SetActive(false);
        Assert.False(Assert.IsType<ReportEntryTypeActiveChangedDomainEvent>(Assert.Single(type.DomainEvents)).IsActive);

        type.ClearDomainEvents();
        var edition = type.Version;
        Assert.False(type.MoveTo(3));
        Assert.True(type.MoveTo(0));
        type.NoteReordered(2);
        Assert.Equal(2, Assert.IsType<ReportEntryTypesReorderedDomainEvent>(Assert.Single(type.DomainEvents)).Moved);
        // What the type says did not change, so whoever has it open may still save it.
        Assert.Equal(edition, type.Version);
    }

    [Theory]
    [InlineData("theft", true)]
    [InlineData("own-3f9a", true)]
    [InlineData("Theft", false)]
    [InlineData("two words", false)]
    [InlineData("", false)]
    public void A_key_is_lower_case_letters_digits_and_hyphens(string key, bool isOne) => Assert.Equal(isOne, ReportEntryType.IsAKey(key));

    [Fact]
    public void Only_a_state_with_the_DPS_list_gives_a_default_its_charge_codes()
    {
        var texas = StateProfile.FromConfigValue("TX");
        var oklahoma = StateProfile.FromConfigValue("OK");

        Assert.Equal(7, texas.EntryTypeChargeCodes(EntryPatterns.Theft).Count);
        Assert.Equal(["22990011"], texas.EntryTypeChargeCodes(EntryPatterns.VehicleBurglary));
        Assert.Empty(texas.EntryTypeChargeCodes(EntryPatterns.DrugsOrWeapon));
        Assert.Empty(texas.EntryTypeChargeCodes(EntryPatterns.Information));
        // No Texas code reaches another state's agency through a default (E4).
        Assert.All(EntryPatterns.All, p => Assert.Empty(oklahoma.EntryTypeChargeCodes(p.Name)));
        Assert.All(EntryPatterns.All, p => Assert.Empty(StateProfile.Unknown.EntryTypeChargeCodes(p.Name)));
        Assert.All(EntryPatterns.All, p => Assert.All(texas.EntryTypeChargeCodes(p.Name), code => Assert.Matches(@"^\d{8}$", code)));
    }
}
