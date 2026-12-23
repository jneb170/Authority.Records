using Modules.Records.Application.Picklists.Region;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Picklists;

/// <summary>
/// Roadmap 3.11 PR 12, D31: what copying a region's list into an agency's own does, item by item. Each test applies the plan
/// to a list held here and plans again, which must then find nothing left to do.
/// </summary>
public sealed class RegionPicklistPlanTests
{
    private static readonly (string Value, string Label)[] Defaults = [("Jail", "Jail"), ("Hospital", "Hospital"), ("Other", "Other")];
    private readonly Agency _agency = new(("Jail", "Jail", true), ("Hospital", "Hospital", true), ("Other", "Other", true));

    [Fact]
    public void An_item_the_agency_lacks_is_added_and_one_the_region_has_off_is_not()
    {
        var plan = _agency.Take(Open(("Jail", "Jail", true), ("Hospital", "Hospital", true), ("Other", "Other", true), ("Annex", "County annex", true), ("Old", "Old jail", false)));

        Assert.Equal(["Annex"], plan.Added.Select(i => i.Value));
        Assert.Equal(["County annex"], plan.Effect.Added);
        Assert.Equal(["Jail", "Hospital", "Other", "County annex"], _agency.Offered);
    }

    [Fact]
    public void Codes_match_in_any_letter_case_and_the_agency_keeps_its_own_spelling()
    {
        var plan = _agency.Take(Open(("JAIL", "County jail", true)));
        Assert.Empty(plan.Added);
        Assert.Equal(("Jail", "County jail"), (_agency["Jail"].Value, _agency["Jail"].Label));
    }

    [Fact]
    public void A_label_and_place_the_agency_has_not_changed_follow_the_region_and_its_own_stay()
    {
        _agency.Edit("Hospital", label: "Medical Center");
        var plan = _agency.Take(Open(("Hospital", "Regional hospital", true), ("Jail", "County jail", true), ("Other", "Other", true)));
        Assert.Equal(["Medical Center", "County jail", "Other"], _agency.Offered);
        Assert.Equal(["Regional hospital"], plan.Effect.KeepsOwnLabel);

        // Judged against what the region last published: "County jail" was the region's, so it follows again.
        _agency.Take(Open(("Hospital", "Hospital, any", true), ("Jail", "Central jail", true), ("Other", "Other", true)));
        Assert.Equal(["Medical Center", "Central jail", "Other"], _agency.Offered);
    }

    [Fact]
    public void An_agency_that_types_the_regions_label_itself_follows_the_region_again()
    {
        _agency.Edit("Jail", label: "Our jail");
        _agency.Take(Open(("Jail", "County jail", true)));
        Assert.Equal("Our jail", _agency["Jail"].Label);

        _agency.Edit("Jail", label: "County jail");
        _agency.Take(Open(("Jail", "Central jail", true)));
        Assert.Equal("Central jail", _agency["Jail"].Label);
    }

    [Fact]
    public void Unlocked_an_item_the_region_switches_off_is_left_on_and_reported()
    {
        var plan = _agency.Take(Open(("Jail", "Jail", true), ("Hospital", "Hospital", false), ("Other", "Other", true)));
        Assert.True(_agency["Hospital"].IsActive);
        Assert.Equal(["Hospital"], plan.Effect.StillOffered);
        Assert.Empty(plan.Effect.SwitchedOff);
    }

    [Fact]
    public void Unlocked_an_item_the_agency_switched_off_stays_off_and_one_both_had_off_comes_back()
    {
        _agency.Edit("Hospital", isActive: false);
        var plan = _agency.Take(Open(("Jail", "Jail", true), ("Hospital", "Hospital", true), ("Other", "Other", false)));
        Assert.False(_agency["Hospital"].IsActive);
        Assert.Equal(["Hospital"], plan.Effect.KeptOff);

        // The agency follows the region and switches Other off; the region offers it again.
        _agency.Edit("Other", isActive: false);
        _agency.Take(Open(("Jail", "Jail", true), ("Hospital", "Hospital", true), ("Other", "Other", true)));
        Assert.True(_agency["Other"].IsActive);
    }

    [Fact]
    public void A_lock_makes_the_list_the_regions_and_lifting_it_gives_back_what_the_agency_had()
    {
        _agency.Edit("Jail", label: "Our jail");
        _agency.Edit("Hospital", isActive: false);
        _agency.Create("Lobby", "Station lobby");
        _agency.Create("Unused", "Unused", isActive: false);
        var before = _agency.Snapshot();

        (string, string, bool)[] list = [("Other", "Other", false), ("Jail", "County jail", true), ("Hospital", "Hospital", true)];
        var locked = _agency.Take(Locked(list));
        Assert.Equal(["County jail", "Hospital"], _agency.Offered);
        Assert.Equal((0, 1, 0), (locked.Effect.OwnItems, locked.Effect.OwnItemsStop, locked.Effect.OwnResumes));
        Assert.Equal(["Other"], locked.Effect.SwitchedOff);
        Assert.Equal((true, false), (locked.OwnStops, locked.OwnReturns));
        Assert.Equal(["County jail", "Hospital"], locked.Effect.OwnStops.Order(StringComparer.Ordinal));

        // Another publish under the lock keeps what was put aside.
        _agency.Take(Locked(("Other", "Other", false), ("Jail", "Central jail", true), ("Hospital", "Hospital", true)));
        Assert.Equal(["Central jail", "Hospital"], _agency.Offered);

        var lifted = _agency.Take(Open(("Other", "Other", false), ("Jail", "Central jail", true), ("Hospital", "Hospital", true)));
        Assert.Equal((1, 4), (lifted.Effect.OwnItems, lifted.Effect.OwnResumes));
        Assert.Equal((false, true), (lifted.OwnStops, lifted.OwnReturns));
        // What goes back to the agency's own does not come to match the region's.
        Assert.Empty(lifted.Effect.Changed);
        Assert.Equal(["Hospital"], lifted.Effect.SwitchedOff);
        Assert.Equal(["Central jail"], lifted.Effect.KeepsOwnLabel);
        Assert.Equal(["Other"], lifted.Effect.StillOffered);
        Assert.Equal(
            before.Select(i => (i.Value, i.Label, i.IsActive)).Order(), _agency.Snapshot().Select(i => (i.Value, i.Label, i.IsActive)).Order());
        // It never chose an order, so it has the region's, as it would have with no lock.
        Assert.Equal(["Other", "Jail", "Hospital", "Lobby", "Unused"], _agency.Snapshot().Select(i => i.Value));
    }

    [Fact]
    public void Withdrawing_a_locked_list_gives_back_what_the_agency_had_and_takes_nothing_away()
    {
        _agency.Edit("Jail", label: "Our jail");
        _agency.Create("Lobby", "Station lobby");
        _agency.Take(Locked(("Jail", "County jail", true), ("Annex", "Annex", true)));
        Assert.Equal(["County jail", "Annex"], _agency.Offered.Order(StringComparer.Ordinal).Reverse());

        Assert.Equal(0, _agency.Take(RegionList.None).Effect.OwnItems);
        Assert.Equal(["Annex", "Hospital", "Other", "Our jail", "Station lobby"], _agency.Offered.Order(StringComparer.Ordinal));
    }

    /// <summary>The audit row counts the agencies whose own choices a lock stops and gives back, and offering what the region gave is not one.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_item_the_agency_only_offered_is_none_of_its_own_when_a_lock_stops_it_or_gives_it_back(bool withdrawn)
    {
        (string, string, bool)[] list = [("Jail", "Jail", true), ("Hospital", "Hospital", false), ("Other", "Other", true)];
        var locked = _agency.Take(Locked(list));
        Assert.Equal((false, false), (locked.OwnStops, locked.OwnReturns));
        Assert.False(_agency["Hospital"].IsActive);

        var lifted = _agency.Take(withdrawn ? RegionList.None : Open(list));
        Assert.Equal((false, false), (lifted.OwnStops, lifted.OwnReturns));
        Assert.Equal(1, lifted.Effect.OwnResumes);
        Assert.True(_agency["Hospital"].IsActive);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_item_the_agency_switched_off_or_added_is_its_own_when_a_lock_stops_it_and_gives_it_back(bool switchedOff)
    {
        if (switchedOff)
            _agency.Edit("Hospital", isActive: false);
        else
            _agency.Create("Lobby", "Station lobby");
        (string, string, bool)[] list = [("Jail", "Jail", true), ("Hospital", "Hospital", true), ("Other", "Other", true)];
        Assert.Equal((true, false), Own(_agency.Take(Locked(list))));
        var withdrawn = _agency.Take(RegionList.None);
        Assert.Equal((false, true), Own(withdrawn));
        Assert.Equal((0, 1), (withdrawn.Effect.OwnItemsStop, withdrawn.Effect.OwnResumes));

        static (bool, bool) Own(RegionPicklistPlan plan) => (plan.OwnStops, plan.OwnReturns);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("Medical center", true)]
    public void A_product_default_the_regions_list_leaves_out_is_the_agencys_own_only_where_it_changed_it(string? relabelled, bool isOwn)
    {
        if (relabelled is not null)
            _agency.Edit("Hospital", label: relabelled);
        var locked = _agency.Take(Locked(("Jail", "Jail", true), ("Other", "Other", true)));
        Assert.Equal((1, isOwn, false), (locked.Effect.OwnItemsStop, locked.OwnStops, locked.OwnReturns));

        var withdrawn = _agency.Take(RegionList.None);
        Assert.Equal((1, false, isOwn), (withdrawn.Effect.OwnResumes, withdrawn.OwnStops, withdrawn.OwnReturns));
        Assert.True(_agency["Hospital"].IsActive);
    }

    [Fact]
    public void The_first_copy_of_a_list_the_agency_has_as_it_is_changes_no_item()
    {
        var list = Open(("Jail", "Jail", true), ("Hospital", "Hospital", true), ("Other", "Other", true));
        var plan = _agency.Take(list);
        Assert.Equal((false, false, true, 3), (plan.IsDone, plan.ChangesItems, plan.Effect.HasList, plan.Changed.Count));
        Assert.True(_agency.Take(Open(("Jail", "County jail", true))).ChangesItems);
        Assert.True(_agency.Take(Open(("Annex", "Annex", true))).ChangesItems);
    }

    /// <summary>An agency could edit a locked list while an older version of the application ran: the region's page then says so, and a publish puts it right.</summary>
    [Fact]
    public void A_change_made_under_a_lock_is_put_aside_by_the_next_publish()
    {
        var list = Locked(("Jail", "County jail", true), ("Hospital", "Hospital", true), ("Other", "Other", true));
        _agency.Take(list);
        _agency.Edit("Jail", label: "Our jail");
        _agency.Create("Lobby", "Station lobby");
        Assert.False(_agency.Plan(list).IsDone);

        _agency.Take(list);
        Assert.Equal(["County jail", "Hospital", "Other"], _agency.Offered);
        Assert.Equal("Our jail", _agency.CopyOf("Jail").OwnLabel);
    }

    [Fact]
    public void An_item_that_can_never_be_switched_off_stays_on_under_a_lock()
    {
        _agency.Create("Fixed", "Fixed", cannotBeSwitchedOff: true);
        var plan = _agency.Take(Locked(("Jail", "Jail", true)));
        Assert.True(_agency["Fixed"].IsActive);
        Assert.Equal((1, 2), (plan.Effect.OwnItems, plan.Effect.OwnItemsStop));
    }

    /// <summary>As an address type or a loss role switched off before the rule was made may be stored.</summary>
    [Fact]
    public void An_item_that_can_never_be_switched_off_and_was_found_off_stays_on_when_the_lock_that_switched_it_on_is_lifted()
    {
        _agency.Create("Fixed", "Fixed", isActive: false, cannotBeSwitchedOff: true);
        (string, string, bool)[] list = [("Jail", "Jail", true), ("Fixed", "Fixed", true)];
        _agency.Take(Open(list));
        Assert.False(_agency["Fixed"].IsActive);

        _agency.Take(Locked(list));
        _agency.Take(Open(list));
        Assert.True(_agency["Fixed"].IsActive);
        _agency.Take(RegionList.None);
        Assert.True(_agency["Fixed"].IsActive);
    }

    /// <summary>Its record of what it was given is written by the next publish: until then the region's page has nothing to ask for.</summary>
    [Fact]
    public void An_agency_that_adds_an_item_the_region_has_switched_off_still_has_the_list()
    {
        var list = Open(("Jail", "Jail", true), ("Hospital", "Hospital", true), ("Other", "Other", true), ("Old", "Old jail", false));
        _agency.Take(list);
        _agency.Create("Old", "Our old jail");

        var plan = _agency.Plan(list);
        Assert.Equal((false, false, true), (plan.IsDone, plan.ChangesItems, plan.Effect.HasList));
        _agency.Take(list);
        Assert.Equal("Our old jail", _agency["Old"].Label);
    }

    [Fact]
    public void An_item_marked_for_another_state_is_never_given_to_the_agency()
    {
        var list = Open(("Jail", "Jail", true), ("TX:Magistrate", "Magistrate's order", true));
        Assert.Equal(["TX:Magistrate"], _agency.Plan(list, "TX").Added.Select(i => i.Value));

        var plan = _agency.Take(list, "OK");
        Assert.Empty(plan.Added);
        Assert.Equal(["Magistrate's order"], plan.Effect.NotForItsState);
    }

    /// <summary>The effect is shown to the region, which may count an agency's own items and labels but never read them.</summary>
    [Fact]
    public void The_effect_never_carries_a_label_of_the_agencys_own()
    {
        _agency.Edit("Jail", label: "Our own words");
        _agency.Create("Lobby", "Our own place");
        foreach (var list in new[] { Open(("Jail", "County jail", true)), Locked(("Jail", "County jail", true)), RegionList.None })
            Assert.DoesNotContain("Our own", System.Text.Json.JsonSerializer.Serialize(_agency.Take(list).Effect), StringComparison.Ordinal);
    }

    private static RegionList Open(params (string Value, string Label, bool On)[] items) => List(false, items);
    private static RegionList Locked(params (string Value, string Label, bool On)[] items) => List(true, items);
    private static RegionList List(bool locked, (string Value, string Label, bool On)[] items) =>
        new([.. items.Select((i, place) => new RegionListItem(i.Value, i.Label, place, i.On))], locked);

    /// <summary>An agency's list and its copies, changed as <c>CopyRegionPicklistHandler</c> changes the stored rows.</summary>
    private sealed class Agency
    {
        private readonly List<AgencyListItem> _items = [];
        private readonly Dictionary<Guid, PicklistCopyState> _copies = [];

        public Agency(params (string Value, string Label, bool On)[] items)
        {
            foreach (var (value, label, on) in items)
                Create(value, label, on);
        }

        public AgencyListItem this[string value] => _items.Single(i => i.Value == value);
        public IEnumerable<string> Offered => Snapshot().Where(i => i.IsActive).Select(i => i.Label);
        public IReadOnlyList<AgencyListItem> Snapshot() => [.. _items.OrderBy(i => i.SortOrder)];
        public PicklistCopyState CopyOf(string value) => _copies[this[value].Id];

        public void Create(string value, string label, bool isActive = true, bool cannotBeSwitchedOff = false) =>
            _items.Add(new AgencyListItem(Guid.NewGuid(), value, label, _items.Count, isActive, cannotBeSwitchedOff));

        public void Edit(string value, string? label = null, bool? isActive = null)
        {
            var item = this[value];
            _items[_items.IndexOf(item)] = item with { Label = label ?? item.Label, IsActive = isActive ?? item.IsActive };
        }

        public RegionPicklistPlan Plan(RegionList list, string state = "TX") =>
            RegionPicklistPlan.For(
                list, value => PicklistDefaults.IsForState(PicklistTypes.BookingFacility, value, StateProfile.FromConfigValue(state)), Defaults, Snapshot(), _copies);

        public RegionPicklistPlan Take(RegionList list, string state = "TX")
        {
            var plan = Plan(list, state);
            foreach (var change in plan.Changed)
            {
                _items[_items.FindIndex(i => i.Id == change.Item.Id)] =
                    change.Item with { Label = change.Label, SortOrder = change.SortOrder, IsActive = change.IsActive };
                _copies[change.Item.Id] = change.Copy;
            }
            foreach (var added in plan.Added)
            {
                var item = new AgencyListItem(Guid.NewGuid(), added.Value, added.Label, added.SortOrder, true, false);
                _items.Add(item);
                _copies[item.Id] = new PicklistCopyState(added.Label, added.SortOrder, added.IsActive);
            }
            Assert.True(Plan(list, state).IsDone, "Applying a plan leaves nothing for the next one.");
            return plan;
        }
    }
}
