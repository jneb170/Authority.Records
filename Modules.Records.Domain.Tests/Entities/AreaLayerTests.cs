using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// An agency's area layers and the versions of their boundaries (roadmap 1.12, D14; the owner, 22 December 2026): what a layer refuses, which
/// version is in force on a day, and that nothing already put in force is changed or taken away.
/// </summary>
public sealed class AreaLayerTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 24, 15, 0, 0, DateTimeKind.Utc);

    private static AreaLayer Layer(string name = "Patrol beats", string kind = AreaLayerKinds.Beat, AreaLayer? within = null, params AreaLayer[] others) =>
        AreaLayer.Create(Jurisdiction, Agency, kind, name, within?.Id, false, within is null ? others : [within, .. others]);

    private static AreaLayerVersion Draft(AreaLayer layer, string effectiveOn, int areas = 2) => AreaLayerVersion.Load(
        layer, DateOnly.Parse(effectiveOn), new(AreaFileFormats.GeoJson, "beats.geojson", 1200, new string('a', 64)),
        [.. Enumerable.Range(1, areas).Select(n => new AreaContent($"1{n:00}", $"Beat 1{n:00}", "D1", "{}", new AreaBox(33, -97 + n, 33.1, -96.9 + n)))],
        [], 1, User, Now);

    private static AreaLayerVersion Activated(AreaLayer layer, string effectiveOn, List<AreaLayerVersion> versions, Guid? replaces = null)
    {
        var version = Draft(layer, effectiveOn);
        versions.Add(version);
        version.Activate(layer, versions, replaces, User, Now);
        return version;
    }

    private static string Refused(Action act) => Assert.Throws<DomainException>(act).Code;

    [Fact]
    public void A_new_layer_says_once_what_it_is()
    {
        var layer = AreaLayer.Create(Jurisdiction, Agency, "beat", "  Patrol  beats ", null, true, []);

        Assert.Equal((AreaLayerKinds.Beat, "Patrol  beats", "PATROL BEATS", true), (layer.Kind, layer.Name, layer.FoldedName, layer.UsableInPublicOutputs));
        var saved = Assert.IsType<AreaLayerSavedDomainEvent>(Assert.Single(layer.DomainEvents));
        Assert.Equal((layer.Id, Agency, true, null, null), (saved.AreaLayerId, saved.AgencyId, saved.Created, saved.PreviousLayerName, saved.ChangedFields));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("Two\nlines")]
    [InlineData("Hidden\u202Eorder")]
    public void A_name_that_is_empty_or_holds_what_the_audit_log_cannot_is_refused(string name) =>
        Assert.Equal(AreaLayer.NameCode, Refused(() => Layer(name)));

    [Fact]
    public void A_name_has_a_longest_length_and_a_kind_is_one_of_the_list()
    {
        Assert.Equal(AreaLayer.NameCode, Refused(() => Layer(new string('n', AreaLayer.NameMaxLength + 1))));
        Assert.Equal(AreaLayer.KindCode, Refused(() => Layer(kind: "Patrol")));
        // The longest name folds into its column, whatever letters it is written in.
        Assert.True(Layer(new string('ŉ', AreaLayer.NameMaxLength)).FoldedName.Length <= AreaLayer.FoldedNameMaxLength);
    }

    [Fact]
    public void A_layer_is_never_within_itself_however_far_down()
    {
        var sectors = Layer("Sectors", AreaLayerKinds.Sector);
        var districts = Layer("Districts", AreaLayerKinds.District, within: sectors);
        var beats = Layer("Beats", within: districts, others: sectors);
        AreaLayer[] all = [sectors, districts, beats];

        foreach (var parent in all)
            Assert.Equal(AreaLayer.ParentCode, Refused(() => sectors.Update(sectors.Kind, sectors.Name, parent.Id, false, all)));
        Assert.Null(sectors.ParentLayerId);
        // Beats straight within sectors is no loop.
        beats.Update(beats.Kind, beats.Name, sectors.Id, false, all);
        Assert.Equal(sectors.Id, beats.ParentLayerId);
    }

    [Fact]
    public void A_layer_is_within_a_layer_of_its_own_agency_only()
    {
        var theirs = AreaLayer.Create(Jurisdiction, Guid.NewGuid(), AreaLayerKinds.District, "Districts", null, false, []);

        Assert.Equal(AreaLayer.ParentCode, Refused(() => Layer(within: theirs)));
        Assert.Equal(AreaLayer.ParentCode, Refused(() => AreaLayer.Create(Jurisdiction, Agency, AreaLayerKinds.Beat, "Beats", Guid.NewGuid(), false, [])));
    }

    [Fact]
    public void A_change_says_what_changed_and_one_that_changes_nothing_says_nothing()
    {
        var layer = Layer();
        layer.ClearDomainEvents();

        layer.Update("BEAT", " Patrol beats ", null, false, [layer]);
        Assert.Empty(layer.DomainEvents);

        layer.Update(AreaLayerKinds.Zone, "Zones", null, true, [layer]);
        var saved = Assert.IsType<AreaLayerSavedDomainEvent>(Assert.Single(layer.DomainEvents));
        Assert.Equal(("Zones", "Patrol beats", "kind,name,public outputs", false), (saved.LayerName, saved.PreviousLayerName, saved.ChangedFields, saved.Created));
        Assert.Null(saved.ParentLayerName);

        // Moved under another, it says which.
        var districts = AreaLayer.Create(Jurisdiction, Agency, AreaLayerKinds.District, "Districts", null, false, []);
        layer.ClearDomainEvents();
        layer.Update(AreaLayerKinds.Zone, "Zones", districts.Id, true, [layer, districts]);
        saved = Assert.IsType<AreaLayerSavedDomainEvent>(Assert.Single(layer.DomainEvents));
        Assert.Equal(("parent", "Districts"), (saved.ChangedFields, saved.ParentLayerName));
    }

    [Fact]
    public void A_load_is_a_draft_with_the_box_around_its_areas_and_in_force_on_no_day()
    {
        var version = Draft(Layer(), "2026-01-01", areas: 3);

        Assert.Equal((AreaVersionStatuses.Draft, 3, 1), (version.Status, version.AreaCount, version.RefusedCount));
        Assert.Equal((33d, -96d, 33.1, -93.9), (version.South!.Value, version.West!.Value, version.North!.Value, Math.Round(version.East!.Value, 6)));
        Assert.All(version.Areas, a => Assert.Equal((version.Id, Agency, Jurisdiction), (a.VersionId, a.AgencyId, a.JurisdictionId)));
        Assert.Null(AreaLayerVersion.InForceOn([version], new(2030, 1, 1)));
        var loaded = Assert.IsType<AreaVersionChangedDomainEvent>(Assert.Single(version.DomainEvents));
        Assert.Equal((AreaVersionChanges.Loaded, "Patrol beats", "beats.geojson", version.FileBytes, 3, 1), (loaded.Change, loaded.LayerName, loaded.FileName, loaded.FileBytes, loaded.AreaCount, loaded.RefusedCount));
        Assert.NotEqual(0, loaded.FileBytes);
    }

    [Theory]
    [InlineData("1899-12-31")]
    [InlineData("2101-01-01")]
    public void A_mistyped_year_is_refused(string date) => Assert.Equal(AreaLayerVersion.DateCode, Refused(() => Draft(Layer(), date)));

    [Fact]
    public void An_address_range_belongs_to_an_area_of_the_version_and_a_code_is_one_areas()
    {
        var layer = Layer();
        AreaFile file = new(AreaFileFormats.AddressRanges, "ranges.csv", 10, new string('b', 64));
        AreaContent area = new("101", null, null, null, null);
        AddressRangeContent elsewhere = new(null, "Main", "St", null, "|MAIN|ST|", 1, 99, AddressRangeSides.Both, null, null, "75074", "102");

        Assert.Equal("area.version-codes", Refused(() => AreaLayerVersion.Load(layer, new(2026, 1, 1), file, [area], [elsewhere], 0, User, Now)));
        Assert.Equal("area.version-codes", Refused(() => AreaLayerVersion.Load(layer, new(2026, 1, 1), file, [area, area with { }], [], 0, User, Now)));
        Assert.Equal("area.version-areas", Refused(() => AreaLayerVersion.Load(layer, new(2026, 1, 1), file, [], [], 0, User, Now)));
        // An area with no name goes by its code.
        Assert.Equal("101", Assert.Single(AreaLayerVersion.Load(layer, new(2026, 1, 1), file, [area], [elsewhere with { AreaCode = "101" }], 0, User, Now).Areas).Name);
    }

    [Fact]
    public void The_version_in_force_on_a_day_is_the_latest_one_not_after_it_in_whatever_order_they_were_activated()
    {
        var layer = Layer();
        var versions = new List<AreaLayerVersion>();
        var second = Activated(layer, "2026-06-01", versions);
        var third = Activated(layer, "2027-01-01", versions);
        // The owner, 22 December 2026: any date, before the others too.
        var first = Activated(layer, "2025-01-01", versions);

        Assert.Equal(
            [null, first, first, second, second, third],
            new[] { "2024-12-31", "2025-01-01", "2026-05-31", "2026-06-01", "2026-12-31", "2030-01-01" }
                .Select(day => AreaLayerVersion.InForceOn(versions, DateOnly.Parse(day))));
        Assert.Equal((new DateOnly(2026, 5, 31), new DateOnly(2026, 12, 31), null),
            (first.InForceThrough(versions), second.InForceThrough(versions), third.InForceThrough(versions)));
        Assert.Equal([AreaVersionStatuses.Superseded, AreaVersionStatuses.Superseded, AreaVersionStatuses.Active], new[] { first, second, third }.Select(v => v.Status));
    }

    [Fact]
    public void A_second_version_of_a_date_is_put_in_force_only_in_the_firsts_place_which_is_kept_and_in_force_on_no_day()
    {
        var layer = Layer();
        var versions = new List<AreaLayerVersion>();
        var wrong = Activated(layer, "2026-06-01", versions);
        var other = Activated(layer, "2025-01-01", versions);
        var right = Draft(layer, "2026-06-01");
        versions.Add(right);

        Assert.Equal(AreaLayerVersion.DateTakenCode, Refused(() => right.Activate(layer, versions, null, User, Now)));
        Assert.Equal(AreaLayerVersion.ReplacesCode, Refused(() => right.Activate(layer, versions, other.Id, User, Now)));
        Assert.Equal(AreaVersionStatuses.Draft, right.Status);
        right.ClearDomainEvents();
        right.Activate(layer, versions, wrong.Id, User, Now);

        Assert.Equal((AreaVersionStatuses.Superseded, right.Id, false), (wrong.Status, wrong.ReplacedByVersionId, wrong.Counts));
        Assert.Equal((AreaVersionStatuses.Active, User, Now), (right.Status, right.ActivatedByUserId!.Value, right.ActivatedAtUtc!.Value));
        Assert.Same(right, AreaLayerVersion.InForceOn(versions, new(2026, 6, 1)));
        Assert.Equal(new DateOnly(2026, 5, 31), other.InForceThrough(versions));
        Assert.Equal(wrong.Id, Assert.IsType<AreaVersionChangedDomainEvent>(Assert.Single(right.DomainEvents)).ReplacedVersionId);
        // A date nothing takes effect on has nothing to replace.
        var later = Draft(layer, "2027-06-01");
        Assert.Equal(AreaLayerVersion.ReplacesCode, Refused(() => later.Activate(layer, versions, right.Id, User, Now)));
    }

    [Fact]
    public void Only_a_draft_is_activated_or_deleted()
    {
        var layer = Layer();
        var versions = new List<AreaLayerVersion>();
        var version = Activated(layer, "2026-06-01", versions);

        Assert.Equal(AreaLayerVersion.NotDraftCode, Refused(() => version.Activate(layer, versions, null, User, Now)));
        Assert.Equal(AreaLayerVersion.NotDraftCode, Refused(() => version.MarkDeleted(layer)));
        var draft = Draft(layer, "2026-07-01");
        draft.ClearDomainEvents();
        draft.MarkDeleted(layer);
        Assert.Equal(AreaVersionChanges.Deleted, Assert.IsType<AreaVersionChangedDomainEvent>(Assert.Single(draft.DomainEvents)).Change);
    }
}
