using Modules.Records.Application.History;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.History;

/// <summary>What a name shows once an order has taken, given, closed or opened some of its facts (roadmap 1.29, D12).</summary>
public sealed class NameFieldsShownTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid(), Record = Guid.NewGuid(), Merge = Guid.NewGuid();
    private static readonly SourceReport Arrest = new(InvolvementOwnerTypes.Arrest, Guid.NewGuid()), Citation = new(InvolvementOwnerTypes.Citation, Guid.NewGuid());

    [Fact]
    public void What_the_removed_report_gave_goes_and_the_newest_that_is_left_comes_back()
    {
        var of = Given("180", 2026, Arrest);
        Assert.Equal([("WeightLbs", "160")], After("180", [Own("150"), Given("160", 2024, Citation), of], of));
    }

    [Fact]
    public void Where_nothing_is_left_the_field_is_emptied()
    {
        var of = Given("180", 2026, Arrest);
        Assert.Equal([("WeightLbs", null)], After("180", [of], of));
    }

    [Fact]
    public void A_value_that_something_else_says_stays_as_it_is()
    {
        var of = Given("180", 2024, Arrest);
        Assert.Empty(After("180", [Own("150"), of, Given("160", 2025, null), Given("180", 2026, null)], of)); // typed since
        Assert.Empty(After("180", [Own("150"), of, Given("180", 2025, Citation)], of)); // seen again
        Assert.Empty(After("175", [Own("150"), of], of)); // by nothing the history knows
    }

    [Fact]
    public void A_record_that_shows_less_than_its_newest_fact_is_not_filled_in()
    {
        var (late, later) = (Given("170", 2025, Citation, shown: false), Given("180", 2026, Arrest, shown: false));
        Assert.Empty(After("150", [Own("150"), late, later], later));
        Assert.Empty(After(null, [late, later], later));
    }

    [Fact]
    public void A_value_of_an_older_day_goes_too_and_the_newest_that_is_left_takes_its_place()
    {
        var of = Given("180", 2024, Arrest);
        Assert.Equal([("WeightLbs", "170")], After("180", [Own("150"), of, Given("170", 2025, Citation, shown: false)], of));
    }

    [Fact]
    public void What_a_sealed_report_gave_does_not_come_back_and_goes_where_the_name_shows_it_still()
    {
        var (of, closed) = (Given("180", 2026, Arrest), Given("170", 2025, Citation));
        Assert.Equal([("WeightLbs", "150")], After("180", [Own("150"), closed, of], of, sealedReport: Citation.OwnerId));
        Assert.Equal([("WeightLbs", "150")], After("180", [Own("150"), of], of, sealedReport: Arrest.OwnerId));
    }

    [Fact]
    public void What_an_undone_merge_gave_back_is_the_records_own_unless_its_report_goes()
    {
        var back = Fact("weight", "150", IndexFactKinds.Unmerged, IndexFactDate.SeenOn(new DateOnly(2024, 5, 1)), 2026, Arrest, IndexFactOrigin.Unmerge(Merge));
        Assert.Empty(After("150", [Own("140"), back], back, onlyForItsMerge: true));
        Assert.Equal([("WeightLbs", "140")], After("150", [Own("140"), back], back));
    }

    [Fact]
    public void Of_a_value_of_two_parts_only_what_differs_is_written()
    {
        var field = IndexFactCatalog.Find(MasterIndexTypes.Name, "primary-phone")!;
        string Phone(string number, string? extension) =>
            field.ValueOf(p => p == nameof(Name.PrimaryPhone) ? number : extension).Value!;
        var of = Given(Phone("555-0100", "12"), 2026, Arrest, field: field.Key);

        var again = NameFieldsShown.AfterRemoval(
            p => p switch { nameof(Name.PrimaryPhone) => "555-0100", nameof(Name.PrimaryPhoneExtension) => "12", _ => null },
            [Own(Phone("555-0100", null), field.Key), of], new HashSet<Guid> { of.Id }, new HashSet<Guid>(), NoProposals, new HashSet<Guid>(), IndexFactDays.OfNobody);

        Assert.Equal([KeyValuePair.Create(nameof(Name.PrimaryPhoneExtension), (string?)null)], again);
    }

    /// <summary>A fact names the proposal that said one part of it. The state goes and stays with its number, and the parts of a name each by itself.</summary>
    [Theory]
    [InlineData("N1", true, null, null)] // the number that was proposed
    [InlineData("N2", true, "N2", true)] // another, typed since beside the same state
    [InlineData(null, true, null, null)] // the state alone
    public void Of_a_license_that_goes_with_a_proposal_the_number_says_whose_it_is(string? number, bool state, string? kept, bool? keepsState)
    {
        var (field, texas) = (IndexFactCatalog.Find(MasterIndexTypes.Name, "drivers-license")!, Guid.NewGuid());
        object? Shows(string property) => property == nameof(Name.DriversLicenseNumber) ? number : property == nameof(Name.DriversLicenseStateId) && state ? texas : null;
        var of = Given(field.ValueOf(Shows).Value!, 2026, null, field: field.Key);

        var again = Proposed(Shows, [of], of, new NameProposedValues { DriversLicenseNumber = "N1", DriversLicenseStateId = texas });

        Assert.Equal((kept, keepsState is true ? texas.ToString() : null),
            (again.TryGetValue(nameof(Name.DriversLicenseNumber), out var n) ? n : number, again.TryGetValue(nameof(Name.DriversLicenseStateId), out var s) ? s : texas.ToString()));
    }

    [Fact]
    public void Of_a_name_that_goes_with_a_proposal_what_somebody_typed_beside_it_stays()
    {
        var field = IndexFactCatalog.Find(MasterIndexTypes.Name, "name")!;
        static Func<string, object?> Called(string last, string? middle) =>
            p => p switch { nameof(Name.LastOrBusinessName) => last, nameof(Name.FirstName) => "Dale", nameof(Name.MiddleName) => middle, _ => null };
        IndexFact Said(Func<string, object?> name, int year) => Given(field.ValueOf(name).Value!, year, null, field: field.Key);
        var (proposed, typed) = (Said(Called("Vance", "Lee"), 2025), Said(Called("Harbour", "Lee"), 2026));
        var own = Said(Called("Vance", null), 2024);

        Assert.Equal([KeyValuePair.Create(nameof(Name.MiddleName), (string?)null)],
            Proposed(Called("Harbour", "Lee"), [own, proposed, typed], typed, new NameProposedValues { MiddleName = "Lee" }, proposed));
    }

    /// <summary>Every property that an edit is checked for duplicates by is one that they are matched again for.</summary>
    [Fact]
    public void Whatever_an_edit_is_matched_on_an_order_is_too() => Assert.Contains(nameof(Name.SexId), NameFieldsShown.MatchedOn);

    [Fact]
    public void A_record_keeps_a_last_name_where_nothing_else_is_left()
    {
        var field = IndexFactCatalog.Find(MasterIndexTypes.Name, "name")!;
        object? Shows(string property) => property switch { nameof(Name.LastOrBusinessName) => "Vance", nameof(Name.FirstName) => "Dale", _ => null };
        var of = Given(field.ValueOf(Shows).Value!, 2026, Arrest, field: field.Key);

        Assert.Empty(NameFieldsShown.AfterRemoval(
            Shows, [of], new HashSet<Guid> { of.Id }, new HashSet<Guid>(), NoProposals, new HashSet<Guid>(), IndexFactDays.OfNobody));
    }

    [Fact]
    public void A_value_that_the_record_was_given_is_shown_where_it_is_the_newest_and_the_record_showed_the_newest_before_it()
    {
        var (given, older) = (Given("180", 2026, Arrest, shown: false), Given("180", 2019, Arrest, shown: false));
        Assert.Equal([("WeightLbs", "180")], Given("150", [Own("150"), given], given));
        Assert.Equal([("WeightLbs", "180")], Given(null, [given], given));
        Assert.Empty(Given("150", [Own("150"), older], older)); // theirs is newer
        Assert.Empty(Given("180", [Own("180"), given], given)); // it shows that
        Assert.Empty(Given("150", [Own("150"), Given("170", 2025, Citation, shown: false), given], given)); // it shows less than it could already
        Assert.Empty(Given("150", [Own("150"), given], given, sealedReport: Arrest.OwnerId));
    }

    [Fact]
    public void A_seal_takes_what_its_report_gave_and_the_lift_gives_it_back()
    {
        var facts = new[] { Own("150"), Given("160", 2024, Citation), Given("180", 2026, Arrest) };
        var (none, arrest) = (new HashSet<Guid>(), new HashSet<Guid> { Arrest.OwnerId });
        Assert.Equal([("WeightLbs", "160")], Seals("180", facts, none, arrest));
        Assert.Equal([("WeightLbs", "180")], Seals("160", facts, arrest, none));
        Assert.Equal([("WeightLbs", null)], Seals("180", [facts[2]], none, arrest));
    }

    [Fact]
    public void A_seal_of_another_report_leaves_what_the_record_shows()
    {
        var facts = new[] { Own("150"), Given("160", 2024, Citation), Given("180", 2026, Arrest) };
        Assert.Empty(Seals("180", facts, [], [Citation.OwnerId]));
        Assert.Empty(Seals("175", facts, [], [Citation.OwnerId])); // by nothing the history knows
        // What only the sealed report says goes, also where the record never showed what is newer.
        Assert.Equal([("WeightLbs", "180")], Seals("160", facts, [], [Citation.OwnerId]));
    }

    [Theory]
    [InlineData("fbi-number", nameof(Name.FbiNumber))]
    [InlineData("local-number", nameof(Name.LocalNumber))]
    [InlineData("fingerprint-class", nameof(Name.FingerprintClassification))]
    [InlineData("modus-operandi", nameof(Name.ModusOperandi))]
    public void A_seal_leaves_the_four_fields_that_a_custodian_decides(string field, string property)
    {
        var of = Given("730114KB6", 2026, Arrest, field: field);
        Assert.Empty(NameFieldsShown.AfterSeals(p => p == property ? "730114KB6" : null, [of], new HashSet<Guid>(), new HashSet<Guid> { Arrest.OwnerId }, IndexFactDays.OfNobody));
        Assert.Empty(new[] { of }.AsQueryable().OfSeals());
    }

    /// <summary>A value that something else says as well is nobody's to forget.</summary>
    [Fact]
    public void What_only_goes_said_is_found_by_property()
    {
        IndexFact[] facts =
        [
            Given("180", 2024, Arrest), Given("170", 2025, Arrest), Given("170", 2026, null), Given("""{"last":"Harbour","first":"Odette"}""", 2025, Arrest, field: "name"),
            Own("""{"last":"Harbinger","first":"Odette"}""", "name"),
        ];
        Assert.Equal([("LastOrBusinessName", "Harbour"), ("WeightLbs", "180")],
            NameFieldsShown.OnlyOfWhatGoes(facts, (f, _) => f.SourceOwnerId == Arrest.OwnerId).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (g.Key, Assert.Single(g.Value))));
        Assert.Empty(NameFieldsShown.OnlyOfWhatGoes(facts, (f, property) => f.SourceOwnerId == Arrest.OwnerId && property == nameof(Name.FirstName)));
        // What an undone merge had brought was never the record's own, so it says nothing beside what goes.
        var undone = Given("180", 2023, null);
        undone.MarkUndone(new DateTime(2023, 6, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Contains("WeightLbs", NameFieldsShown.OnlyOfWhatGoes([.. facts, undone], (f, _) => f.SourceOwnerId == Arrest.OwnerId).Keys);
    }

    [Fact]
    public void A_seals_line_keeps_what_the_name_would_have_shown_without_the_value_that_goes()
    {
        var of = Number("L-9", 2025, Arrest);
        Assert.Equal("L-5", Kept(Own("L-4", "local-number"), Number("L-5", 2024, null), of, Number("L-7", 2026, null))); // the last was typed since the seal
        Assert.Null(Kept(Number("L-5", 2023, null), Emptied(2024), of));
        Assert.Equal("L-4", Kept(Own("L-4", "local-number"), Number("L-5", 2024, Citation), of));
        Assert.Null(Kept(of));

        static string? Kept(params IndexFact[] facts) => NameFieldsShown.KeptInstead(nameof(Name.LocalNumber), "L-9", facts, (f, _) => f.SourceOwnerId == Arrest.OwnerId, Guid.NewGuid(),
            new HashSet<Guid> { Citation.OwnerId }, IndexFactDays.OfNobody);
        static IndexFact Number(string value, int year, SourceReport? source) => Given(value, year, source, field: "local-number");
        static IndexFact Emptied(int year) => Fact("local-number", null, IndexFactKinds.Emptied, IndexFactDate.RecordedOn(new DateOnly(year, 5, 1)), year, null, IndexFactOrigin.Edit);
    }

    /// <summary>Undoing a merge puts back what it noted, where the record still shows what the merge gave.</summary>
    [Theory]
    [InlineData(nameof(Name.WeightLbs), "180", "160", null, "160")]
    [InlineData(nameof(Name.WeightLbs), "160", "180", null, null)]
    [InlineData(nameof(Name.WeightLbs), "160", "170", "160", "170")]
    [InlineData(nameof(Name.LastOrBusinessName), "Harbour", "Harbinger", "Harbinger", "Harbinger")]
    [InlineData(nameof(Name.IsCitizen), "true", "false", null, "false")]
    [InlineData(nameof(Name.PrimaryPhone), "180", "160", "180", "160")]
    public void A_merge_no_longer_notes_what_goes(string property, string previous, string merged, string? thenPrevious, string? thenMerged)
    {
        var gone = new Dictionary<string, IReadOnlySet<string>>
        {
            [nameof(Name.WeightLbs)] = new HashSet<string> { "180" }, [nameof(Name.LastOrBusinessName)] = new HashSet<string> { "Harbour" }, [nameof(Name.IsCitizen)] = new HashSet<string> { "true" },
        };
        Assert.Equal((thenPrevious, thenMerged), NameFieldsShown.NotedByMerge(property, previous, merged, gone) ?? (previous, merged));
    }

    private static List<(string, string?)> Given(string? weight, IndexFact[] facts, IndexFact given, Guid? sealedReport = null) =>
        [.. NameFieldsShown.AfterGiven(Weighing(weight), facts, new HashSet<Guid> { given.Id }, sealedReport is { } id ? new HashSet<Guid> { id } : new HashSet<Guid>(), IndexFactDays.OfNobody)
            .Select(x => (x.Key, x.Value))];

    private static List<(string, string?)> Seals(string? weight, IndexFact[] facts, HashSet<Guid> before, HashSet<Guid> now) =>
        [.. NameFieldsShown.AfterSeals(Weighing(weight), facts, before, now, IndexFactDays.OfNobody).Select(x => (x.Key, x.Value))];

    private static Func<string, object?> Weighing(string? weight) =>
        p => p == nameof(Name.WeightLbs) && weight is not null ? int.Parse(weight, System.Globalization.CultureInfo.InvariantCulture) : null;

    private static readonly IReadOnlyDictionary<Guid, IReadOnlySet<string>> NoProposals = new Dictionary<Guid, IReadOnlySet<string>>();

    private static IReadOnlyDictionary<string, string?> Proposed(
        Func<string, object?> shows, IndexFact[] facts, IndexFact shown, NameProposedValues values, params IndexFact[] also) =>
        NameFieldsShown.AfterRemoval(shows, facts, also.Append(shown).Select(f => f.Id).ToHashSet(), new HashSet<Guid>(),
            also.Append(shown).ToDictionary(f => f.Id, f => NameFieldsShown.ProposedParts(f, [values])), new HashSet<Guid>(), IndexFactDays.OfNobody);

    private static List<(string, string?)> After(string? weight, IndexFact[] facts, IndexFact taken, bool onlyForItsMerge = false, Guid? sealedReport = null)
    {
        var gone = new HashSet<Guid> { taken.Id };
        return [.. NameFieldsShown.AfterRemoval(
            Weighing(weight), facts, gone, onlyForItsMerge ? gone : new HashSet<Guid>(), NoProposals, sealedReport is { } id ? new HashSet<Guid> { id } : new HashSet<Guid>(), IndexFactDays.OfNobody)
            .Select(x => (x.Key, x.Value))];
    }

    private static IndexFact Own(string value, string field = "weight") =>
        Fact(field, value, IndexFactKinds.First, IndexFactDate.RecordedOn(new DateOnly(2020, 5, 1)), 2020, null, IndexFactOrigin.Edit);

    private static IndexFact Given(string value, int year, SourceReport? source, bool shown = true, string field = "weight") =>
        Fact(field, value, IndexFactKinds.Changed, IndexFactDate.SeenOn(new DateOnly(year, 5, 1)), year, source, source is null ? IndexFactOrigin.Edit : IndexFactOrigin.Report, shown);

    private static IndexFact Fact(
        string field, string? value, string kind, IndexFactDate date, int recorded, SourceReport? source, IndexFactOrigin origin, bool shown = true)
    {
        var at = new DateTime(recorded, 5, 1, 18, 0, 0, DateTimeKind.Utc);
        return new IndexFact(new IndexFactSubject(Jurisdiction, MasterIndexTypes.Name, Record), field, new IndexFactValue(value), date, kind, IndexFactSaidBy.Default,
            new IndexFactRecording(at, null, null, shown ? at : null), origin, source);
    }
}
