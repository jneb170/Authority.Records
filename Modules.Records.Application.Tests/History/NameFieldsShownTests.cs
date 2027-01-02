using Modules.Records.Application.History;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.History;

/// <summary>What a name shows once an order has taken some of its facts (roadmap 1.29, D12).</summary>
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
            [Own(Phone("555-0100", null), field.Key), of], new HashSet<Guid> { of.Id }, new HashSet<Guid>(), new HashSet<Guid>(), IndexFactDays.OfNobody);

        Assert.Equal([KeyValuePair.Create(nameof(Name.PrimaryPhoneExtension), (string?)null)], again);
    }

    [Fact]
    public void A_record_keeps_a_last_name_where_nothing_else_is_left()
    {
        var field = IndexFactCatalog.Find(MasterIndexTypes.Name, "name")!;
        object? Shows(string property) => property switch { nameof(Name.LastOrBusinessName) => "Vance", nameof(Name.FirstName) => "Dale", _ => null };
        var of = Given(field.ValueOf(Shows).Value!, 2026, Arrest, field: field.Key);

        Assert.Empty(NameFieldsShown.AfterRemoval(
            Shows, [of], new HashSet<Guid> { of.Id }, new HashSet<Guid>(), new HashSet<Guid>(), IndexFactDays.OfNobody));
    }

    private static List<(string, string?)> After(string? weight, IndexFact[] facts, IndexFact taken, bool onlyForItsMerge = false, Guid? sealedReport = null)
    {
        var gone = new HashSet<Guid> { taken.Id };
        return [.. NameFieldsShown.AfterRemoval(
            p => p == nameof(Name.WeightLbs) && weight is not null ? int.Parse(weight, System.Globalization.CultureInfo.InvariantCulture) : null, facts, gone,
            onlyForItsMerge ? gone : new HashSet<Guid>(), sealedReport is { } id ? new HashSet<Guid> { id } : new HashSet<Guid>(), IndexFactDays.OfNobody)
            .Select(x => (x.Key, x.Value))];
    }

    private static IndexFact Own(string value, string field = "weight") =>
        Fact(field, value, IndexFactKinds.First, IndexFactDate.RecordedOn(new DateOnly(2020, 5, 1)), 2020, null, IndexFactOrigin.Edit);

    private static IndexFact Given(string value, int year, SourceReport? source, bool shown = true, string field = "weight") =>
        Fact(field, value, IndexFactKinds.Changed, IndexFactDate.SeenOn(new DateOnly(year, 5, 1)), year, source, source is null ? IndexFactOrigin.Edit : IndexFactOrigin.Report, shown);

    private static IndexFact Fact(
        string field, string value, string kind, IndexFactDate date, int recorded, SourceReport? source, IndexFactOrigin origin, bool shown = true)
    {
        var at = new DateTime(recorded, 5, 1, 18, 0, 0, DateTimeKind.Utc);
        return new IndexFact(new IndexFactSubject(Jurisdiction, MasterIndexTypes.Name, Record), field, new IndexFactValue(value), date, kind, IndexFactSaidBy.Default,
            new IndexFactRecording(at, null, null, shown ? at : null), origin, source);
    }
}
