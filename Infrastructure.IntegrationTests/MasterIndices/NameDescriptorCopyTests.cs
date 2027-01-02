using Infrastructure.IntegrationTests.CourtOrderRegister;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.History;
using Modules.Records.Application.Names.Commands.RecordNameDescriptors;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Queries.GetNameProfile;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The step that copies the old list of descriptions into the facts at each start (roadmap 1.29, PR 2b-1): each value as the report's that gave it and no other's,
/// once, and nothing of what an order took or a sealed report gave under another name.
/// </summary>
public class NameDescriptorCopyTests : CourtOrderSealHarness
{
    private static readonly DateTime Made = DateTime.UtcNow.Date.AddDays(-90).AddHours(18);
    private static readonly UserOfThen Typist = new(Guid.NewGuid());

    private sealed record UserOfThen(Guid Id);

    private Guid _brown, _red, _gray;

    private static DateTime On(int day) => Made.AddDays(day);

    private static SourceReport Arrest(Guid id) => new(InvolvementOwnerTypes.Arrest, id);
    private static SourceReport Incident(Guid id) => new(InvolvementOwnerTypes.Incident, id);

    private static NameDescriptors Says(int? height = null, int? weight = null, Guid? hair = null) => new(height, weight, hair, null, null);

    private async Task ColorsAsync()
    {
        _brown = await RoleAsync(PicklistTypes.HairColor, "BRO");
        _red = await RoleAsync(PicklistTypes.HairColor, "RED");
        _gray = await RoleAsync(PicklistTypes.HairColor, "GRY");
    }

    /// <summary>A name made ninety days ago, by the release before, with the list it kept.</summary>
    private async Task<(Guid Name, OldDescriptionList List)> OldNameAsync(string last = "Harbinger", Guid? name = null, NameDescriptors? first = null)
    {
        var id = name ?? await CreateNameAsync(last, "Odalys", new DateTime(1971, 2, 3));
        await using var db = CreateDb();
        await db.Names.Where(n => n.Id == id).ExecuteUpdateAsync(s => s.SetProperty(n => n.CreatedAt, Made));
        var list = new OldDescriptionList((day, at, said, source) => PlantOldDescriptionAsync(id, day, at, said, source, Typist.Id));
        if (first is not null)
            await list.FirstAsync(Made, first);
        return (id, list);
    }

    private async Task ShowAsync(Guid nameId, NameDescriptors shown)
    {
        await using var db = CreateDb();
        await db.Names.Where(n => n.Id == nameId).ExecuteUpdateAsync(s => s
            .SetProperty(n => n.HeightInches, shown.HeightInches).SetProperty(n => n.WeightLbs, shown.WeightLbs).SetProperty(n => n.HairColorId, shown.HairColorId));
    }

    private async Task<List<IndexFact>> FactsAsync(params Guid[] names)
    {
        await using var db = CreateDb();
        return [.. (await db.IndexFacts.IgnoreQueryFilters().AsNoTracking().OfDescriptions().Where(f => names.Contains(f.SubjectId)).ToListAsync())
            .OrderBy(f => f.Field, StringComparer.Ordinal).ThenBy(f => f.RecordedAtUtc)];
    }

    private async Task<List<string>> SaidAsync(Guid nameId, params (SourceReport Report, string Called)[] reports) =>
        [.. (await FactsAsync(nameId)).Select(f => Say(f, reports))];

    private string Say(IndexFact f, params (SourceReport Report, string Called)[] reports) =>
        $"{f.Field} {(f.Value is null ? "-" : f.Value == _brown.ToString("D") ? "brown" : f.Value == _red.ToString("D") ? "red" : f.Value == _gray.ToString("D") ? "gray" : f.Value)} "
        + $"{f.Kind} {(f.Source is null ? "nobody" : reports.FirstOrDefault(r => r.Report == f.Source).Called ?? "another")} {f.DateBasis} "
        + $"{f.EarliestOn!.Value.DayNumber - DateOnly.FromDateTime(Made).DayNumber}{(f.ShownFromUtc is null ? " never shown" : "")}";

    /// <summary>An order sealed the record that day, and not just now. Before the old list is written: one carried out now copies the lists that name the record itself.</summary>
    private async Task<Guid> SealedOnAsync(DateTime at, string type, Guid record)
    {
        var order = await SealedAsync((type, record));
        await using var db = CreateDb();
        await db.CourtOrders.Where(o => o.Id == order).ExecuteUpdateAsync(s => s.SetProperty(o => o.CarriedOutAtUtc, at));
        return order;
    }

    [Fact]
    public async Task Each_value_is_the_reports_that_gave_it_and_a_second_start_writes_nothing()
    {
        await ColorsAsync();
        var (weighed, backdated) = (Incident(await CreateIncidentAsync()), Incident(await CreateIncidentAsync()));
        var (name, list) = await OldNameAsync(first: Says(70, hair: _brown));
        await list.ReportAsync(On(20), On(21), Says(weight: 170), weighed);
        await list.EditAsync(On(30), d => d with { HairColorId = _gray });
        await list.ReportAsync(On(10), On(40), Says(69), backdated);
        await list.EditAsync(On(50), d => d with { WeightLbs = null });
        await ShowAsync(name, list.Shown);

        Assert.Equal(6, await CopyOldDescriptionsAsync());

        Assert.Equal(
            [
                "hair brown First nobody Recorded 0", "hair gray Changed nobody Recorded 30",
                "height 70 First nobody Recorded 0", "height 69 Changed the backdated one Seen 10 never shown",
                "weight 170 Filled the weighing one Seen 20", "weight - Emptied nobody Recorded 50",
            ], await SaidAsync(name, (weighed, "the weighing one"), (backdated, "the backdated one")));
        var facts = await FactsAsync(name);
        Assert.Equal(["Brown", "Gray or partially gray"], facts.Take(2).Select(f => f.Label));
        // Who made the name is known of its first values, and of the others who recorded them; the agency only of the first.
        Assert.All(facts, f => Assert.Equal(f.Kind == IndexFactKinds.First ? (UserA, AgencyA) : (Typist.Id, (Guid?)null), (f.RecordedByUserId!.Value, f.RecordedByAgencyId)));
        Assert.Equal(On(40), facts[3].RecordedAtUtc);

        Assert.Equal(0, await CopyOldDescriptionsAsync());
        Assert.Equal(6, (await FactsAsync(name)).Count);
        await using var db = CreateDb();
        Assert.Equal(5, await db.Names.Where(n => n.Id == name).SelectMany(n => n.DescriptorHistory).CountAsync()); // for the release before
        var page = (await Send(new GetNameProfileQuery(name)))!.DescriptorHistory;
        Assert.Equal([50, 30, 20, 10, 0], page.Select(d => (d.EffectiveDate - Made.Date).Days));
    }

    private async Task<List<string>> PageAsync(Guid nameId) =>
        [.. (await Send(new GetNameProfileQuery(nameId)))!.DescriptorHistory.Select(d =>
            $"{(d.EffectiveDate - Made.Date).Days}{(d.IsCurrent ? " current" : "")}: {d.HeightInches} {d.WeightLbs?.ToString() ?? "-"} {(d.HairColorId == _brown ? "brown" : d.HairColorId == _red ? "red" : "-")}")];

    private async Task<NameDescriptors> ShownAsync(Guid nameId)
    {
        await using var db = CreateDb();
        return (await db.Names.AsNoTracking().SingleAsync(n => n.Id == nameId)).CurrentDescriptors;
    }

    [Fact]
    public async Task A_description_of_a_day_before_the_record_was_made_is_not_current_where_the_record_never_showed_it()
    {
        await ColorsAsync();
        var (name, list) = await OldNameAsync(first: Says(70, hair: _brown));
        await list.ReportAsync(On(-10), On(1), Says(weight: 170), Incident(await CreateIncidentAsync()));
        Assert.Null(list.Shown.WeightLbs); // the day alone decided, in the release before
        await ShowAsync(name, list.Shown);
        Assert.Equal(3, await CopyOldDescriptionsAsync());

        Assert.Equal(["0 current: 70 - brown", "-10:  170 -"], await PageAsync(name));
        Assert.Equal(list.Shown, await ShownAsync(name));

        // Typed on the record, it is what the record shows, though the history knew it.
        Assert.NotNull(await Send(new RecordNameDescriptorsCommand(name, On(60), null, 170, null, null, null)));
        Assert.Equal(170, (await ShownAsync(name)).WeightLbs);
        Assert.Equal(["60 current: 70 170 brown", "0: 70 170 brown", "-10:  170 -"], await PageAsync(name));
        // And once more says nothing new.
        Assert.Null(await Send(new RecordNameDescriptorsCommand(name, On(61), null, 170, null, null, null)));
    }

    [Fact]
    public async Task A_late_report_for_a_day_before_the_newest_row_is_not_current_where_the_record_shows_what_was_said_before_it()
    {
        await ColorsAsync();
        var (name, list) = await OldNameAsync(first: Says(70, hair: _brown));
        await list.ReportAsync(On(20), On(21), Says(weight: 170), Incident(await CreateIncidentAsync()));
        await list.ReportAsync(On(10), On(40), Says(hair: _red), Incident(await CreateIncidentAsync()));
        await ShowAsync(name, list.Shown);
        Assert.Equal(4, await CopyOldDescriptionsAsync());

        Assert.Equal(["20 current: 70 170 brown", "10: 70 - red", "0: 70 - brown"], await PageAsync(name));

        // A report after both that says nothing of the hair changes nothing of it.
        var later = Incident(await CreateIncidentAsync());
        await Send(new RecordNameDescriptorsCommand(name, On(60), null, 180, null, null, null, later.OwnerType, later.OwnerId));
        Assert.Equal(["60 current: 70 180 brown", "20: 70 170 brown", "10: 70 - red", "0: 70 - brown"], await PageAsync(name));
        Assert.Equal((180, (Guid?)_brown), ((await ShownAsync(name)).WeightLbs!.Value, (await ShownAsync(name)).HairColorId));
    }

    [Fact]
    public async Task What_the_release_before_wrote_after_a_rollback_is_copied_at_the_next_start_without_what_the_facts_say_already()
    {
        await ColorsAsync();
        var (report, later) = (Incident(await CreateIncidentAsync()), Incident(await CreateIncidentAsync()));
        var (name, list) = await OldNameAsync(first: Says(70, 150, _brown));
        await ShowAsync(name, list.Shown);
        Assert.Equal(3, await CopyOldDescriptionsAsync());
        // This release: a report gives a weight, which the old list never hears of.
        await Send(new RecordNameDescriptorsCommand(name, On(60), null, 200, null, null, null, report.OwnerType, report.OwnerId));

        // The release before: the form shows that weight, and is saved with another height; then a report gives the hair.
        await list.EditAsync(DateTime.UtcNow.AddHours(1), d => d with { HeightInches = 71, WeightLbs = 200 });
        await list.ReportAsync(AgencyToday, DateTime.UtcNow.AddHours(2), Says(hair: _gray), later);
        Assert.Equal(2, await CopyOldDescriptionsAsync());

        var facts = await FactsAsync(name);
        Assert.Equal(
            [("hair", _brown.ToString("D"), null), ("hair", _gray.ToString("D"), later.OwnerId), ("height", "70", null), ("height", "71", null), ("weight", "150", null), ("weight", "200", report.OwnerId)],
            facts.Select(f => (f.Field, f.Value!, f.SourceOwnerId)));
        Assert.Equal(0, await CopyOldDescriptionsAsync());

        // A name without a list gets one from that release as of the day it was made, which is not what it said then.
        var (other, otherList) = await OldNameAsync("Quillon");
        await Send(new RecordNameDescriptorsCommand(other, On(60), null, 200, null, null, null, report.OwnerType, report.OwnerId));
        await otherList.FirstAsync(Made, Says(weight: 200));
        await otherList.ReportAsync(AgencyToday, DateTime.UtcNow.AddHours(2), Says(72), later);
        Assert.Equal(1, await CopyOldDescriptionsAsync());
        Assert.Equal([("height", "72", later.OwnerId), ("weight", "200", report.OwnerId)], (await FactsAsync(other)).Select(f => (f.Field, f.Value!, f.SourceOwnerId!.Value)));
    }

    [Fact]
    public async Task The_list_of_a_deleted_name_is_copied_too()
    {
        var (name, list) = await OldNameAsync(first: Says(70));
        await list.ReportAsync(On(10), On(10), Says(weight: 150), Incident(await CreateIncidentAsync()));
        await using (var db = CreateDb())
            await db.Names.Where(n => n.Id == name).ExecuteUpdateAsync(s => s.SetProperty(n => n.IsDeleted, true));

        Assert.Equal(2, await CopyOldDescriptionsAsync());
    }

    /// <summary>The row of the report that stays holds the hair color that the expunged arrest gave.</summary>
    [Fact]
    public async Task Nothing_of_an_expunged_arrest_comes_back_at_the_next_start()
    {
        await ColorsAsync();
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var stays = Incident(await CreateIncidentAsync());
        var (name, list) = await OldNameAsync(first: Says(70, hair: _brown));
        await list.ReportAsync(On(20), On(20), Says(weight: 170, hair: _red), Arrest(r.ArrestId));
        await list.ReportAsync(On(30), On(30), Says(71), stays);
        await ShowAsync(name, list.Shown);
        await CopyOldDescriptionsAsync();

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));
        Assert.Equal(0, await CopyOldDescriptionsAsync());

        Assert.Equal(["hair brown First nobody Recorded 0", "height 70 First nobody Recorded 0", "height 71 Changed the other one Seen 30"], await SaidAsync(name, (stays, "the other one")));
        await using var db = CreateDb();
        Assert.Equal(0, await db.Names.Where(n => n.Id == name).SelectMany(n => n.DescriptorHistory).CountAsync());
    }

    [Fact]
    public async Task An_order_waits_for_the_copy_of_the_list_it_would_destroy()
    {
        await ColorsAsync();
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var stays = Incident(await CreateIncidentAsync());
        var (name, list) = await OldNameAsync(first: Says(70));
        await list.ReportAsync(On(20), On(20), Says(weight: 170), Arrest(r.ArrestId));
        await list.ReportAsync(On(30), On(30), Says(71), stays);
        var order = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        // The copy failed at the last start: what the other report gave is nowhere but in the list.
        Assert.Contains(CourtOrderRemoval.DescriptionsNotCopied, (await RefusedAsync(order)).Message, StringComparison.Ordinal);
        await using (var db = CreateDb())
            Assert.Equal((3, 1), (await db.Names.Where(n => n.Id == name).SelectMany(n => n.DescriptorHistory).CountAsync(), await db.Arrests.CountAsync(a => a.Id == r.ArrestId)));
        Assert.Empty(await FactsAsync(name));

        Assert.Equal(3, await CopyOldDescriptionsAsync());
        await CarryOutAsync(order);
        Assert.Equal(["height 70 First nobody Recorded 0", "height 71 Changed the other one Seen 30"], await SaidAsync(name, (stays, "the other one")));
    }

    [Fact]
    public async Task A_seal_copies_what_the_start_could_not_so_that_the_name_stops_showing_it()
    {
        await ColorsAsync();
        var r = await ArrestAsync();
        var (name, list) = await OldNameAsync(name: r.NameId, first: Says(70, hair: _brown));
        await list.ReportAsync(On(20), On(20), Says(hair: _red), Arrest(r.ArrestId));
        await ShowAsync(name, list.Shown);

        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        await using var db = CreateDb();
        Assert.Equal((_brown, 70), await db.Names.Where(n => n.Id == name).Select(n => new ValueTuple<Guid?, int?>(n.HairColorId, n.HeightInches)).SingleAsync());
        Assert.Equal(["hair brown First nobody Recorded 0", "hair red Changed the arrest Seen 20", "height 70 First nobody Recorded 0"], await SaidAsync(name, (Arrest(r.ArrestId), "the arrest")));
        Assert.Equal(0, await CopyOldDescriptionsAsync());
    }

    /// <summary>The arrest's color is what the record shows, though the history has a newer one: of a late report, which the record never showed.</summary>
    [Fact]
    public async Task A_seal_takes_off_what_the_record_shows_of_a_sealed_report_also_where_a_value_it_never_showed_is_newer()
    {
        await ColorsAsync();
        var r = await ArrestAsync();
        var (name, list) = await OldNameAsync(name: r.NameId, first: Says(70));
        await list.ReportAsync(On(5), On(5), Says(hair: _red), Arrest(r.ArrestId));
        await list.ReportAsync(On(20), On(21), Says(weight: 170), Incident(await CreateIncidentAsync()));
        await list.ReportAsync(On(10), On(40), Says(hair: _brown), Incident(await CreateIncidentAsync()));
        await ShowAsync(name, list.Shown);
        Assert.Equal((Guid?)_red, list.Shown.HairColorId);
        await CopyOldDescriptionsAsync();

        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        var shown = await ShownAsync(name);
        Assert.Equal((70, 170, (Guid?)_brown), (shown.HeightInches!.Value, shown.WeightLbs!.Value, shown.HairColorId));
    }

    /// <summary>Somebody types the color again once the arrest is sealed and the record shows none: that is theirs, as a save would write it.</summary>
    [Fact]
    public async Task What_somebody_typed_after_a_seal_is_copied_though_the_sealed_report_had_said_the_same()
    {
        await ColorsAsync();
        var r = await ArrestAsync();
        var arrest = Arrest(r.ArrestId);
        await SealedOnAsync(On(10), CourtOrders.ArrestRecord, r.ArrestId);
        var (name, list) = await OldNameAsync(name: r.NameId, first: Says(70));
        await list.ReportAsync(On(5), On(5), Says(hair: _red), arrest);
        list.Sealed.Add(r.ArrestId);
        list.ShowAgain();
        await list.EditAsync(On(20), d => d with { HairColorId = _red });
        await ShowAsync(name, list.Shown);

        await CopyOldDescriptionsAsync();

        Assert.Equal(["hair red Filled the arrest Seen 5", "hair red Filled nobody Recorded 20", "height 70 First nobody Recorded 0"], await SaidAsync(name, (arrest, "the arrest")));
    }

    /// <summary>The person was linked to another name since: this one is not on the arrest any more, and only its old list says that the arrest described it.</summary>
    [Fact]
    public async Task A_seal_finds_a_name_that_only_its_old_list_says_the_record_described()
    {
        await ColorsAsync();
        var r = await ArrestAsync();
        var (name, list) = await OldNameAsync(first: Says(70, hair: _brown));
        await list.ReportAsync(On(20), On(20), Says(hair: _red), Arrest(r.ArrestId));
        await ShowAsync(name, list.Shown);

        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        Assert.Equal(_brown, (await NameAsync(name)).HairColorId);
    }

    /// <summary>
    /// A name that took the color the arrest gave from another one, with a merge that the release before made after a rollback, and that the next start could not copy.
    /// Its row names no report: only the merge leads to the arrest.
    /// </summary>
    private async Task<(Guid Survivor, Guid Retired)> MergedAndNotCopiedAsync(Record r)
    {
        await ColorsAsync();
        var (retired, theirs) = await OldNameAsync("Harbingr", first: Says(72));
        await theirs.ReportAsync(On(20), On(20), Says(hair: _red), Arrest(r.ArrestId));
        await ShowAsync(retired, theirs.Shown);
        Assert.Equal(2, await CopyOldDescriptionsAsync());
        var (survivor, list) = await OldNameAsync(first: Says(70, hair: _brown));
        await ShowAsync(survivor, list.Shown);
        var merged = await Send(new MergeNamesCommand(survivor, retired, [NameMergeFields.HairColorId], "Same person: fingerprints match"));
        await DeliverOutboxAsync();
        await using var db = CreateDb();
        await db.IndexFacts.Where(f => f.SubjectId == survivor).ExecuteDeleteAsync();
        var merge = await db.NameMerges.SingleAsync(m => m.Id == merged.MergeId);
        await list.EditAsync(merge.MergedAtUtc.AddMilliseconds(-3), d => d with { HairColorId = _red });
        return (survivor, retired);
    }

    [Fact]
    public async Task An_order_waits_for_the_copy_of_a_name_that_a_merge_gave_what_it_removes()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var (survivor, _) = await MergedAndNotCopiedAsync(r);
        var order = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        Assert.Contains(CourtOrderRemoval.DescriptionsNotCopied, (await RefusedAsync(order)).Message, StringComparison.Ordinal);

        await CopyOldDescriptionsAsync();
        await ReadTextsAsync(order);
        await CarryOutAsync(order);
        Assert.Equal(0, await CopyOldDescriptionsAsync());
        Assert.Equal(["hair brown First nobody Recorded 0", "height 70 First nobody Recorded 0"], await SaidAsync(survivor));
    }

    [Fact]
    public async Task A_seal_copies_a_name_that_a_merge_gave_what_it_closes()
    {
        var r = await ArrestAsync();
        var (survivor, _) = await MergedAndNotCopiedAsync(r);

        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        Assert.Equal(_brown, (await NameAsync(survivor)).HairColorId);
        Assert.Equal(Arrest(r.ArrestId), (await FactsAsync(survivor)).Single(f => f.Value == _red.ToString("D")).Source);
    }

    /// <summary>What a report carried on from one that was open then, and is sealed now, is not its own; what it gave while the other was sealed is.</summary>
    [Fact]
    public async Task What_a_sealed_report_gave_is_named_as_no_others()
    {
        await ColorsAsync();
        var (first, second) = (await ArrestAsync(), await ArrestAsync("AR-26-CO2", "Sorrel", "Tamsin"));
        var (carries, between, after) = (Incident(await CreateIncidentAsync()), Incident(await CreateIncidentAsync()), Incident(await CreateIncidentAsync()));
        await SealedOnAsync(On(25), CourtOrders.ArrestRecord, first.ArrestId);
        await SealedOnAsync(On(15), CourtOrders.ArrestRecord, second.ArrestId);
        var (name, list) = await OldNameAsync(first: Says(70, hair: _brown));
        await list.ReportAsync(On(10), On(10), Says(hair: _red), Arrest(first.ArrestId));
        await list.ReportAsync(On(12), On(12), Says(weight: 150), Arrest(second.ArrestId)); // holds red
        list.Sealed.Add(second.ArrestId); // on day 15
        await list.ReportAsync(On(20), On(20), Says(71), between);                            // holds red, and not the weight
        list.Sealed.Add(first.ArrestId); // on day 25
        list.ShowAgain();
        await list.ReportAsync(On(30), On(30), Says(weight: 160), carries);                   // on the row before, so red as well
        await list.EditAsync(On(35), d => d with { HairColorId = _gray });
        await list.ReportAsync(On(40), On(40), Says(weight: 150, hair: _red), after);         // gives both itself
        await ShowAsync(name, list.Shown);

        await CopyOldDescriptionsAsync();

        var reports = new[] { (Arrest(first.ArrestId), "sealed"), (Arrest(second.ArrestId), "sealed too"), (carries, "carries"), (between, "between"), (after, "after") };
        Assert.Equal(
            [
                "hair brown First nobody Recorded 0", "hair red Changed sealed Seen 10", "hair gray Changed nobody Recorded 35", "hair red Changed after Seen 40",
                "height 70 First nobody Recorded 0", "height 71 Changed between Seen 20",
                "weight 150 Filled sealed too Seen 12", "weight 160 Filled carries Seen 30", "weight 150 Changed after Seen 40",
            ], await SaidAsync(name, reports));

        // Who may not read the two sees none of what they gave.
        AsClerk();
        var page = (await Send(new GetNameProfileQuery(name)))!.DescriptorHistory;
        Assert.Equal([40, 35, 30, 20, 0], page.Select(d => (d.EffectiveDate - Made.Date).Days));
        Assert.Equal(["Brown", "Brown"], page.Where(d => (d.EffectiveDate - Made.Date).Days is 20 or 30).Select(d => d.HairColorLabel));
    }

    /// <summary>The seal is there, and nothing says since when; or the row was written as the order was carried out. Then it is the sealed report's alone.</summary>
    [Theory]
    [InlineData(null, false)]
    [InlineData(5, false)]
    [InlineData(5, true)]
    public async Task Where_it_is_not_sure_when_a_report_was_sealed_its_value_is_named_as_no_others(int? minutesAfter, bool isLiftedSince)
    {
        await ColorsAsync();
        var (r, other) = (await ArrestAsync(), Incident(await CreateIncidentAsync()));
        var order = minutesAfter is { } minutes ? await SealedOnAsync(On(20).AddMinutes(-minutes), CourtOrders.ArrestRecord, r.ArrestId) : Guid.Empty;
        if (isLiftedSince)
            await LiftSealAsync(order);
        else if (order == Guid.Empty)
            await SealAsync(RestrictableRecordTypes.Arrest, r.ArrestId);
        var (name, list) = await OldNameAsync(first: Says(70, hair: _brown));
        await list.ReportAsync(On(10), On(10), Says(hair: _red), Arrest(r.ArrestId));
        await list.ReportAsync(On(20), On(20), Says(weight: 150), other); // it did carry the color on

        await CopyOldDescriptionsAsync();

        Assert.Equal(
            ["hair brown First nobody Recorded 0", $"hair red Changed sealed Seen 10{(minutesAfter is null ? " never shown" : "")}", "height 70 First nobody Recorded 0", "weight 150 Filled another Seen 20"],
            await SaidAsync(name, (Arrest(r.ArrestId), "sealed")));
    }

    [Fact]
    public async Task A_report_recorded_while_another_was_sealed_gives_nothing_of_its_own_once_the_seal_is_lifted()
    {
        await ColorsAsync();
        var (r, other) = (await ArrestAsync(), Incident(await CreateIncidentAsync()));
        await LiftSealAsync(await SealedOnAsync(On(15), CourtOrders.ArrestRecord, r.ArrestId));
        var (name, list) = await OldNameAsync(first: Says(70, hair: _brown));
        await list.ReportAsync(On(10), On(10), Says(hair: _red), Arrest(r.ArrestId));
        list.Sealed.Add(r.ArrestId);
        list.ShowAgain();
        await list.ReportAsync(On(20), On(20), Says(weight: 150), other); // brown, as the red was hidden

        await CopyOldDescriptionsAsync();

        Assert.Equal(
            ["hair brown First nobody Recorded 0", "hair red Changed the arrest Seen 10", "height 70 First nobody Recorded 0", "weight 150 Filled another Seen 20"],
            await SaidAsync(name, (Arrest(r.ArrestId), "the arrest")));
    }

    /// <summary>The same merge, undone or not, as this release writes it itself and as the copy finds it in the rows of the release before.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_a_merge_gave_is_copied_as_a_save_would_write_it(bool undone)
    {
        await ColorsAsync();
        var (gave, later) = (Incident(await CreateIncidentAsync()), Incident(await CreateIncidentAsync()));
        var (survivor, list) = await OldNameAsync(first: Says(70, hair: _brown));
        var (retired, theirs) = await OldNameAsync("Harbingr", first: Says(72));
        await ShowAsync(survivor, Says(70, hair: _brown));
        await ShowAsync(retired, Says(72));
        await Send(new RecordNameDescriptorsCommand(retired, On(10), null, null, _red, null, null, gave.OwnerType, gave.OwnerId));
        var merged = await Send(new MergeNamesCommand(survivor, retired, [NameMergeFields.HairColorId, NameMergeFields.HeightInches], "Same person: fingerprints match"));
        await Send(new RecordNameDescriptorsCommand(survivor, AgencyToday, null, 190, null, null, null, later.OwnerType, later.OwnerId));
        if (undone)
            await Send(new UnmergeNameCommand(merged.MergeId, "Two people"));
        var (ours, of) = (await FactsAsync(survivor), await FactsAsync(retired));

        // The same as rows, each just before the merge notes its own time; the facts as if none had been written.
        await using (var db = CreateDb())
        {
            await db.IndexFacts.Where(f => f.SubjectId == survivor || f.SubjectId == retired).ExecuteDeleteAsync();
            var merge = await db.NameMerges.SingleAsync(m => m.Id == merged.MergeId);
            await theirs.ReportAsync(On(10), of.Single(f => f.Field == "hair").RecordedAtUtc, Says(hair: _red), gave);
            await list.EditAsync(merge.MergedAtUtc.AddMilliseconds(-3), d => d with { HairColorId = _red, HeightInches = 72 });
            await list.ReportAsync(AgencyToday, ours.Single(f => f.Value == "190").RecordedAtUtc, Says(weight: 190), later);
            if (undone)
                await list.EditAsync(merge.UnmergedAtUtc!.Value.AddMilliseconds(-3), d => d with { HairColorId = _brown, HeightInches = 70 });
        }
        await CopyOldDescriptionsAsync();

        Assert.Equal(undone ? 7 : 5, ours.Count);
        Assert.Equal(ours.Select(Whole), (await FactsAsync(survivor)).Select(Whole));
        // The height too, which has been the same since the record was made: the old list had it as the first row, which the report's save copied before it wrote its own.
        Assert.Equal(of.Select(Whole), (await FactsAsync(retired)).Select(Whole));
        Assert.Equal(0, await CopyOldDescriptionsAsync());

        // The color is the report's on the record it was merged into as well, and goes with it.
        Assert.All((await FactsAsync(survivor)).Where(f => f.Value == _red.ToString("D")), f => Assert.Equal((gave, merged.MergeId, undone), (f.Source, f.MergeId, f.UndoneAtUtc is not null)));

        string Whole(IndexFact f) => $"{Say(f, (gave, "gave"), (later, "later"))} {f.Origin} {f.MergeId} {f.RefersToNameId} {f.UndoneAtUtc:O} {f.LatestOn} {f.Label}";
    }

    /// <summary>
    /// The start could not copy the list, and somebody changes the name before the next one: what it shows is not written as its own first value, which would stay, and be
    /// shown, after the arrest that gave it is expunged.
    /// </summary>
    [Theory]
    [InlineData("typed")]
    [InlineData("a report")]
    public async Task What_changes_a_name_before_the_next_start_copies_its_list_first(string by)
    {
        await ColorsAsync();
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var stays = Incident(await CreateIncidentAsync());
        var (name, list) = await OldNameAsync(name: r.NameId, first: Says(70));
        await list.ReportAsync(On(20), On(20), Says(hair: _red), Arrest(r.ArrestId));
        await ShowAsync(name, list.Shown);

        if (by == "typed")
            await EditNameAsync(name, c => c with { HairColorId = _brown });
        else
            await Send(new RecordNameDescriptorsCommand(name, On(5), null, null, _brown, null, null, stays.OwnerType, stays.OwnerId));

        // The report's day is before the arrest's, so the name goes on showing red.
        Assert.Equal(by == "typed" ? _brown : _red, (await NameAsync(name)).HairColorId);
        var (reports, others) = (new[] { (Arrest(r.ArrestId), "the arrest"), (stays, "the other one") },
            new[] { by == "typed" ? $"hair brown Changed nobody Recorded {(AgencyToday - Made.Date).Days}" : "hair brown Filled the other one Seen 5 never shown", "height 70 First nobody Recorded 0" });
        Assert.Equal(["hair red Filled the arrest Seen 20", .. others], await SaidAsync(name, reports));
        Assert.Equal(0, await CopyOldDescriptionsAsync());

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));
        Assert.Equal(others, await SaidAsync(name, reports));
    }

    /// <summary>The same where the name is merged into another: the color keeps the arrest it came from, and is closed or goes with it there as well.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_merge_before_the_next_start_copies_the_lists_first(bool isExpunged)
    {
        await ColorsAsync();
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var (retired, theirs) = await OldNameAsync("Harbingr", first: Says(72));
        await theirs.ReportAsync(On(20), On(20), Says(hair: _red), Arrest(r.ArrestId));
        await ShowAsync(retired, theirs.Shown);
        var (survivor, list) = await OldNameAsync(first: Says(70, hair: _brown));
        await ShowAsync(survivor, list.Shown);

        await Send(new MergeNamesCommand(survivor, retired, [NameMergeFields.HairColorId], "Same person: fingerprints match"));
        await DeliverOutboxAsync();

        string[] own = ["hair brown First nobody Recorded 0", "height 70 First nobody Recorded 0"];
        Assert.Equal([own[0], "hair red Merged the arrest Seen 20", own[1]], await SaidAsync(survivor, (Arrest(r.ArrestId), "the arrest")));
        Assert.Equal(0, await CopyOldDescriptionsAsync());

        if (isExpunged)
        {
            var order = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
            await ReadTextsAsync(order);
            await CarryOutAsync(order);
            Assert.Equal(own, await SaidAsync(survivor));
        }
        else
        {
            await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
            Assert.Equal(_brown, (await NameAsync(survivor)).HairColorId);
        }
    }

    /// <summary>The merge was made by the release before, and its row was not copied when it is undone: the color is not left open on the record that loses it.</summary>
    [Fact]
    public async Task Undoing_a_merge_before_the_next_start_copies_the_lists_first()
    {
        var r = await ArrestAsync();
        var (survivor, _) = await MergedAndNotCopiedAsync(r);
        Guid merge;
        await using (var db = CreateDb())
            merge = (await db.NameMerges.SingleAsync(m => m.SurvivorNameId == survivor)).Id;

        await Send(new UnmergeNameCommand(merge, "Two people"));

        Assert.Equal(_brown, (await NameAsync(survivor)).HairColorId);
        var red = (await FactsAsync(survivor)).Single(f => f.Value == _red.ToString("D"));
        Assert.Equal((Arrest(r.ArrestId), true), (red.Source, red.UndoneAtUtc is not null));
        Assert.Equal(0, await CopyOldDescriptionsAsync());
    }

    [Fact]
    public async Task A_name_whose_rows_cannot_be_read_stops_no_other_and_neither_does_it_stop_the_start()
    {
        await ColorsAsync();
        var report = Incident(await CreateIncidentAsync());
        var (good, list) = await OldNameAsync(first: Says(70));
        await list.ReportAsync(On(10), On(10), Says(weight: 150), report);
        var (bad, badList) = await OldNameAsync("Quillon", first: Says(70));
        await badList.ReportAsync(On(10), On(10), Says(weight: 150), report);
        await SourceTypeAsync("Planet");
        var errors = new Errors();

        Assert.Equal(2, await CopyOldDescriptionsAsync(errors));

        Assert.Equal(2, (await FactsAsync(good)).Count);
        Assert.Empty(await FactsAsync(bad));
        Assert.Contains(bad.ToString(), Assert.Single(errors.Said), StringComparison.Ordinal);
        await SourceTypeAsync(InvolvementOwnerTypes.Incident);
        Assert.Equal(2, await CopyOldDescriptionsAsync()); // the next start

        async Task SourceTypeAsync(string type)
        {
            await using var db = CreateDb();
            await db.Database.ExecuteSqlAsync($"UPDATE \"NameDescriptorHistory\" SET \"SourceOwnerType\" = {type} WHERE \"SubjectId\" = {bad} AND \"SourceOwnerId\" IS NOT NULL");
        }
    }

    private sealed class Errors : ILogger
    {
        public List<string> Said { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error)
                Said.Add(formatter(state, exception));
        }
    }
}
