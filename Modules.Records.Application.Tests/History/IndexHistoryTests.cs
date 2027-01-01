using System.Text.Json;
using Modules.Records.Application.History;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;

namespace Modules.Records.Application.Tests.History;

/// <summary>
/// What the facts of a field come to (roadmap 1.29): the seven rules of what was true on a day (D10), what the record showed (D11), and that what is hidden from a
/// reader leaves nothing behind (D15): each pair of a record with a hidden fact and one where it was never recorded is compared as text.
/// </summary>
public sealed class IndexHistoryTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid(), Record = Guid.NewGuid(), Row = Guid.NewGuid(), User = Guid.NewGuid();
    private static readonly SourceReport One = new(InvolvementOwnerTypes.Incident, Guid.NewGuid()), Other = new(InvolvementOwnerTypes.Arrest, Guid.NewGuid());
    private static readonly DateOnly Made = new(2020, 2, 3);

    private static readonly IndexFactField
        Number = Field("fbi-number"), BirthDate = Field("birth-date"), Email = Field("email"), Race = Field("race");

    private static IndexFactField Field(string key) => IndexFactCatalog.Find(MasterIndexTypes.Name, key)!;

    // ---- What was true on a day ----

    [Fact]
    public void The_newest_by_that_day_is_named_and_the_next_one_after_it()
    {
        var field = History(Number, "C", First("A"), Edit("B", D(2022, 6, 1)), Edit("C", D(2024, 1, 9)));

        Assert.Equal(("B", "C"), Said(field.AsOf(D(2023, 1, 1))));
        Assert.Equal(("C", null), Said(field.AsOf(D(2024, 1, 9)))); // the day itself is by then
        Assert.Equal(("B", "C"), Said(field.AsOf(D(2024, 1, 8))));
        Assert.Empty(field.AsOf(D(2023, 1, 1)).MayHave);
    }

    [Fact]
    public void Before_the_first_there_is_nothing_but_the_first()
    {
        var answer = History(Number, "B", First("A"), Edit("B", D(2022, 6, 1))).AsOf(D(2019, 12, 31));

        Assert.Equal((null, "A"), Said(answer));
        Assert.Equal(Made, answer.Next!.Date.CountsFrom);
    }

    /// <summary>A record that never changed has no fact, and an answer all the same.</summary>
    [Fact]
    public void A_field_that_never_changed_answers_with_what_it_holds_since_the_record_was_made()
    {
        var field = History(Number, "A");

        var entry = Assert.Single(field.Entries);
        Assert.Equal((IndexFactKinds.First, (DateOnly?)Made, (Guid?)User), (entry.Kind, entry.Date.EarliestOn, entry.RecordedByUserId));
        Assert.Equal(("A", null), Said(field.AsOf(D(2026, 1, 1))));
        Assert.Equal((null, "A"), Said(field.AsOf(D(2020, 2, 2))));
        Assert.False(field.HasHistory);
    }

    [Fact]
    public void A_stretch_that_holds_the_day_is_named_as_such_and_a_real_day_in_it_is_newer()
    {
        var field = History(Number, "B", Import("2019", D(2019, 1, 1), D(2019, 12, 31)), First("B"));
        Assert.Equal(["2019"], field.AsOf(D(2019, 6, 1)).MayHave.Select(e => e.Value));
        Assert.Equal((null, "B"), Said(field.AsOf(D(2019, 6, 1))));
        Assert.Equal(("2019", "B"), Said(field.AsOf(D(2019, 12, 31))));

        field = History(Number, "B", Import("2019", D(2019, 1, 1), D(2019, 12, 31)), Import("1 May", D(2019, 5, 1), D(2019, 5, 1)), First("B"));
        Assert.Equal(("1 May", "B"), Said(field.AsOf(D(2020, 1, 1))));

        // "On or before" holds every day until then.
        field = History(Number, "B", Import("old", null, D(2016, 3, 9)), First("B"));
        Assert.Equal(["old"], field.AsOf(D(2001, 1, 1)).MayHave.Select(e => e.Value));
        Assert.Equal(("old", "B"), Said(field.AsOf(D(2016, 3, 9))));
    }

    [Fact]
    public void What_has_no_date_is_listed_and_answers_nothing()
    {
        var field = History(Number, "B", Import("lost", null, null), First("B"));

        var answer = field.AsOf(D(2021, 1, 1));
        Assert.Equal(("B", null), Said(answer));
        Assert.Equal(["lost"], answer.Undated.Select(e => e.Value));
        Assert.Equal("lost", field.Entries[^1].Value); // at the end of the list
        Assert.Empty(answer.MayHave);
    }

    [Fact]
    public void One_known_to_have_ended_is_the_last_known_with_its_end()
    {
        var ended = Import("B", D(2015, 1, 1), D(2015, 12, 31));
        Set(ended, nameof(IndexFact.EndEarliestOn), D(2018, 1, 1));
        Set(ended, nameof(IndexFact.EndLatestOn), D(2018, 12, 31));
        var field = History(Number, null, ended);

        var answer = field.AsOf(D(2019, 1, 1));
        Assert.Equal("B", answer.LastKnown!.Value);
        Assert.True(answer.LastKnown.HadEndedBefore(answer.Day));
        Assert.False(answer.LastKnown.HadEndedBefore(D(2018, 6, 1)));
    }

    [Fact]
    public void Where_it_was_taken_off_the_value_before_it_is_named_and_the_day()
    {
        var field = History(Number, "C", First("A"), Edit("B", D(2021, 5, 5)), Edit(null, D(2022, 6, 1)), Edit("C", D(2024, 1, 9)));

        var answer = field.AsOf(D(2023, 1, 1));
        Assert.Equal(("B", "C"), Said(answer));
        Assert.Equal(D(2022, 6, 1), answer.TakenOffOn);
        Assert.Null(field.AsOf(D(2022, 5, 31)).TakenOffOn);
        Assert.Equal([IndexFactKinds.First, IndexFactKinds.Changed, IndexFactKinds.Emptied, IndexFactKinds.Filled], field.Entries.Select(e => e.Kind));
    }

    [Fact]
    public void A_field_that_is_true_all_along_answers_with_every_value_whatever_the_day()
    {
        var wrong = Edit("1991-04-12", D(2021, 5, 5));
        var field = History(BirthDate, "1988-04-12", First("1988-12-04"), wrong, Correct("1988-04-12", wrong, D(2022, 6, 1)), Edit("1988-04-12", D(2023, 1, 1), One));

        var answer = field.AsOf(D(1999, 1, 1));
        Assert.Equal(["1988-12-04", "1988-04-12"], answer.Always.Select(e => e.Value));
        Assert.Equal(2022, answer.Always[1].RecordedAtUtc!.Value.Year); // once, with when it was first recorded
        Assert.Null(answer.LastKnown);
    }

    [Fact]
    public void Of_two_on_one_day_the_later_recorded_is_the_newest()
    {
        var day = D(2022, 6, 1);
        var field = History(Number, "C", First("A"), Edit("B", day, at: 15), Edit("C", day, at: 16));

        Assert.Equal(("C", null), Said(field.AsOf(day)));
    }

    /// <summary>Brown was wrong, and so was the black it was corrected to. Both corrections are of the day of the first.</summary>
    [Fact]
    public void A_correction_of_a_correction_takes_the_date_of_the_first()
    {
        var seen = D(2021, 3, 4);
        var brown = Edit("brown", seen, One);
        var black = Correct("black", brown, D(2023, 1, 1), One);
        var facts = new[] { First("red"), brown, black, Correct("blond", black, D(2024, 1, 1), One) };

        var field = History(Race, "blond", facts);
        Assert.Equal(("blond", null), Said(field.AsOf(D(2022, 1, 1))));
        Assert.Equal(["red", "brown", "black", "blond"], field.Entries.Select(e => e.Value));
        Assert.Equal([false, true, true, false], field.Entries.Select(e => e.InError));
        Assert.Equal(IndexFactKinds.Corrected, field.Entries[^1].Kind);

        // Whoever may not know that something was wrong is told of an entry like any other.
        field = History(Race, "blond", tellsErrors: false, facts);
        Assert.Equal([("red", IndexFactKinds.First), ("blond", IndexFactKinds.Changed)], field.Entries.Select(e => (e.Value!, e.Kind)));
        Assert.Equal((DateOnly?)seen, field.Entries[^1].Date.EarliestOn);
    }

    // ---- The clock ----

    [Fact]
    public void There_is_history_where_something_else_was_said_or_the_same_on_two_days()
    {
        Assert.False(History(Number, "A", First("A")).HasHistory);
        Assert.False(History(Number, "B", Edit("B", D(2022, 6, 1))).HasHistory); // blank until then, which says nothing
        Assert.True(History(Number, "B", First("A"), Edit("B", D(2022, 6, 1))).HasHistory);
        Assert.True(History(Number, null, First("A"), Edit(null, D(2022, 6, 1))).HasHistory);
        Assert.True(History(Email, "A", First("A", Other), Edit("A", D(2022, 6, 1), One)).HasHistory);
    }

    // ---- Hidden leaves nothing ----

    public static TheoryData<string> Hidden => new(Pairs.Keys);

    private sealed record Pair(IndexFactField Field, string? Held, IndexFact[] Seen, IndexFact[] Hidden, IndexFact[] NeverRecorded, int? MadeIn = null);

    private static readonly IReadOnlyDictionary<string, Pair> Pairs = new Dictionary<string, Pair>
    {
        ["the only change"] = new(Number, "A", [First("A")], [Edit("X", D(2022, 6, 1), One)], []),
        ["the words of a picklist item renamed since"] = new(Race, "A", [First("A", label: "Before")], [Edit("X", D(2022, 6, 1), One)], []),
        ["one between two"] = new(
            Number, "C", [First("A"), Edit("C", D(2024, 1, 9))], [Edit("X", D(2022, 6, 1), One)], [First("A"), Edit("C", D(2024, 1, 9))]),
        ["what filled a blank"] = new(
            Number, "C", [Kind(Edit("C", D(2024, 1, 9)), IndexFactKinds.Changed)], [Edit("X", D(2022, 6, 1), One)], [Edit("C", D(2024, 1, 9))]),
        ["what was taken off again"] = new(Number, null, [Edit(null, D(2024, 1, 9))], [Edit("X", D(2022, 6, 1), One)], []),
        ["what was typed back"] = new(Number, "A", [First("A"), Edit("A", D(2024, 1, 9))], [Edit("X", D(2022, 6, 1), One)], []),
        ["what was taken off twice"] = new(
            Number, null, [First("A"), Edit(null, D(2021, 1, 9)), Edit(null, D(2024, 1, 9))], [Edit("X", D(2022, 6, 1), One)], [First("A"), Edit(null, D(2021, 1, 9))]),
        ["a correction, and with it that anything was wrong"] = new(
            Number, "B", [First("A"), Wrong(Edit("B", D(2021, 1, 9)), ById)], [Corrects("X", ById, D(2022, 6, 1), One)], [First("A"), Edit("B", D(2021, 1, 9))]),
        ["what a detail row said first"] = new(
            Email, "B", [Edit("B", D(2022, 6, 1), Other)], [First("X", One)], [], MadeIn: 2022),
        ["another report that said the same of a detail row"] = new(
            Email, "A", [First("A", Other), Edit("A", D(2024, 1, 9), Other)], [Edit("A", D(2022, 6, 1), One)], [], MadeIn: 2020),
        ["what a merge gave that was undone"] = new(
            Number, "AB", [First("A"), Kind(Edit("AB", D(2024, 1, 9)), IndexFactKinds.Unmerged, of: Guid.NewGuid())], [Undone(Edit("X", D(2022, 6, 1)), 2024)],
            [First("A"), Edit("AB", D(2024, 1, 9))]),
        // Theirs is the agency in the later zone: an edit by another was moved to its day.
        ["a day that moved the next one"] = new(
            Number, "C", [First("A"), Dated(Edit("C", D(2022, 6, 1), at: 20), D(2022, 6, 2))], [Dated(Edit("X", D(2022, 6, 1), One, at: 19), D(2022, 6, 2))],
            [First("A"), Edit("C", D(2022, 6, 1), at: 20)]),
        ["a day that moved the next two"] = new(
            Number, "E", [First("A"), Dated(Edit("C", D(2022, 6, 1), at: 20), D(2022, 6, 2)), Dated(Edit("E", D(2022, 6, 1), at: 21), D(2022, 6, 2))],
            [Dated(Edit("X", D(2022, 6, 1), One, at: 19), D(2022, 6, 2))], [First("A"), Edit("C", D(2022, 6, 1), at: 20), Edit("E", D(2022, 6, 1), at: 21)]),
        // The store began while the two were one: all that it has of the field is that the merge was undone.
        ["a merge older than the store"] = new(
            Number, "A", [Dated(Kind(Edit("A", D(2024, 1, 9)), IndexFactKinds.Unmerged, of: Guid.NewGuid()), Made)], [Undone(First("X"), 2024)], []),
        ["a merge older than the store, and an edit since"] = new(
            Number, "C", [Dated(Kind(Edit("A", D(2024, 1, 9)), IndexFactKinds.Unmerged, of: Guid.NewGuid()), Made), Edit("C", D(2024, 5, 1))], [Undone(First("X"), 2024)],
            [First("A"), Edit("C", D(2024, 5, 1))]),
    };

    private static readonly Guid ById = Guid.NewGuid();

    [Theory]
    [MemberData(nameof(Hidden))]
    public void What_is_hidden_leaves_no_trace(string what)
    {
        var pair = Pairs[what];
        foreach (var tellsErrors in new[] { true, false })
        {
            var (with, without) = (Text(pair.Seen, pair.Hidden), Text(pair.NeverRecorded, []));
            Assert.Equal(without, with);
            Assert.DoesNotContain("\"X\"", with, StringComparison.Ordinal);

            string Text(IndexFact[] seen, IndexFact[] hidden)
            {
                var held = Held(pair.Field, pair.Held, pair.MadeIn is { } year ? new DateTime(year, pair.MadeIn == 2022 ? 6 : 2, pair.MadeIn == 2022 ? 1 : 3, 18, 0, 0, DateTimeKind.Utc) : null,
                    pair.Field.IsOfItem ? Other : null);
                var field = Of(held, tellsErrors, seen, hidden);
                var days = new[] { D(2019, 1, 1), D(2021, 6, 1), D(2022, 6, 1), D(2023, 1, 1), D(2025, 1, 1) };
                return JsonSerializer.Serialize(new
                {
                    field?.Entries, field?.HasHistory, Answers = days.Select(d => field?.AsOf(d)),
                    Shown = tellsErrors ? days.Select(d => Trail(held, seen, hidden).At(End(d))).Select(r => new { r.Showed, Values = r.Values.Select(v => (v.Field.Key, v.ItemId, v.Entry)) }) : null,
                });
            }
        }
    }

    /// <summary>The one case that can't be made so: what the record still shows everybody has to be explained to everybody.</summary>
    [Fact]
    public void What_the_record_still_shows_everybody_is_told_as_an_edit_with_no_report()
    {
        var day = D(2022, 6, 1);
        var given = Edit("B", D(2016, 1, 1), One);
        Set(given, nameof(IndexFact.RecordedAtUtc), At(day));
        Set(given, nameof(IndexFact.ShownFromUtc), At(day));
        Set(given, nameof(IndexFact.DateBasis), IndexFactDateBases.Seen);

        var entry = Of(Held(Number, "B"), false, [First("A")], [given])!.Entries[^1];

        Assert.Equal(("B", IndexFactKinds.Changed, (DateOnly?)day, IndexFactDateBases.Recorded, (SourceReport?)null), (entry.Value, entry.Kind, entry.Date.EarliestOn, entry.Date.Basis, entry.Source));
        Assert.DoesNotContain(One.OwnerId.ToString(), JsonSerializer.Serialize(entry), StringComparison.Ordinal);
    }

    /// <summary>A merge with a record the reader may not open gave it: the date it has is that record's.</summary>
    [Fact]
    public void What_a_merge_with_a_closed_record_gave_is_an_edit_of_the_day_it_was_recorded()
    {
        var (day, merge) = (D(2022, 6, 1), Guid.NewGuid());
        var given = Dated(Kind(Edit("B", day), IndexFactKinds.Merged, of: merge), D(2016, 1, 1));
        var held = Held(Number, "B");

        IndexHistoryEntry Entry(params Guid[] mergesTold) => IndexFieldHistory.Of(held,
            new IndexHistoryEntries(IndexFactDays.OfNobody, new HashSet<Guid>(), mergesTold.ToHashSet(), new Dictionary<Guid, Guid>(), tellsErrors: true)
                .Of(held, [First("A"), given], [], asShown: false))!.Entries.Single(e => e.Value == "B");

        Assert.Equal((IndexFactKinds.Changed, (DateOnly?)day), (Entry().Kind, Entry().Date.EarliestOn));
        Assert.Equal((IndexFactKinds.Merged, (DateOnly?)D(2016, 1, 1)), (Entry(merge).Kind, Entry(merge).Date.EarliestOn));
    }

    /// <summary>The previous version of the software saved it while it was back, and kept no fact of it.</summary>
    [Fact]
    public void What_the_record_shows_and_nothing_explains_has_no_date()
    {
        var field = History(Number, "C", First("A"), Edit("B", D(2022, 6, 1)));

        Assert.Equal(["A", "B", "C"], field.Entries.Select(e => e.Value));
        Assert.Equal(("B", null), Said(field.AsOf(D(2025, 1, 1))));
        Assert.Equal(["C"], field.AsOf(D(2025, 1, 1)).Undated.Select(e => e.Value));
    }

    // ---- What the record showed ----

    [Fact]
    public void What_the_record_showed_goes_by_when_it_began_to_show_it_and_has_what_was_wrong_and_what_was_undone()
    {
        var wrong = Wrong(Edit("B", D(2021, 5, 5)), ById);
        var backdated = Import("old", D(2015, 1, 1), D(2015, 12, 31));
        var merged = Undone(Kind(Edit("M", D(2016, 1, 1)), IndexFactKinds.Merged), 2023);
        Set(merged, nameof(IndexFact.RecordedAtUtc), At(D(2022, 9, 1)));
        Set(merged, nameof(IndexFact.ShownFromUtc), At(D(2022, 9, 1)));
        var trail = Trail(Held(Number, "C"), [backdated, First("A"), wrong, Corrects("C", ById, D(2022, 6, 1)), merged, Kind(Edit("C", D(2023, 1, 1)), IndexFactKinds.Unmerged)], []);

        IndexHistoryEntry On(DateOnly day) => Assert.Single(trail.At(End(day)).Values).Entry;
        Assert.Equal("A", On(Made).Value);
        Assert.Equal(("B", true), (On(D(2021, 12, 31)).Value, On(D(2021, 12, 31)).InError));
        Assert.Equal("C", On(D(2022, 6, 1)).Value);
        Assert.Equal(("M", true), (On(D(2022, 12, 31)).Value, On(D(2022, 12, 31)).Undone));
        Assert.Equal(("C", false), (On(D(2023, 1, 1)).Value, On(D(2023, 1, 1)).Undone));
    }

    [Fact]
    public void Before_it_was_made_there_was_no_record_and_before_the_store_nobody_knows()
    {
        var held = Held(Number, "A");
        var trail = Trail(held, [], []);
        Assert.Equal(IndexRecordShowed.NotMade, trail.At(End(D(2020, 2, 2))).Showed);
        Assert.Equal(IndexRecordShowed.Values, trail.At(End(Made)).Showed);

        var (began, day) = (At(D(2026, 12, 31)), D(2026, 12, 31));
        trail = trail with { BeganAtUtc = began, BeganOn = day };
        Assert.Equal((IndexRecordShowed.NotKept, (DateOnly?)day, 0), (trail.At(End(D(2024, 1, 1))).Showed, trail.At(End(D(2024, 1, 1))).BeganOn, trail.At(End(D(2024, 1, 1))).Values.Count));
        Assert.Equal(IndexRecordShowed.Values, trail.At(End(day)).Showed);
        Assert.Equal(IndexRecordShowed.NotMade, trail.At(End(D(2020, 2, 2))).Showed);
    }

    /// <summary>A row that went to another record and on to a third, and came back from both.</summary>
    [Fact]
    public void A_detail_row_was_on_whichever_record_the_merges_had_it_on()
    {
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (first, second) = (new IndexMergeSpan(Y(2021), Y(2024), a, b), new IndexMergeSpan(Y(2022), Y(2023), b, c));
        var row = new IndexRowTrail(Row, a, null, [first, second], [], []);

        Assert.Equal([a, b, c, b, a], new[] { 2020, 2021, 2022, 2023, 2024 }.Select(year => row.HolderAt(Y(year).AddMonths(6))));

        // Merged again, and for good.
        row = row with { NameId = b, Moves = [first, second, new IndexMergeSpan(Y(2025), null, a, b)] };
        Assert.Equal([b, a, b], new[] { 2023, 2024, 2025 }.Select(year => row.HolderAt(Y(year).AddMonths(6))));

        // Taken off by a merge, and put back with its undoing.
        row = row with { Gaps = [first] };
        Assert.Equal([true, false, true], new[] { 2020, 2022, 2024 }.Select(year => row.IsShownAt(Y(year).AddMonths(6))));
    }

    [Fact]
    public void A_detail_row_counts_until_it_was_removed()
    {
        var row = History(Email, "A", First("A")) with { RemovedOn = D(2022, 6, 1) };
        Assert.Equal((DateOnly?)null, row.AsOf(D(2022, 5, 31)).TakenOffOn);
        Assert.Equal(("A", (DateOnly?)D(2022, 6, 1)), (row.AsOf(D(2023, 1, 1)).LastKnown!.Value, row.AsOf(D(2023, 1, 1)).TakenOffOn));

        // A birth date is true all along, but not once somebody has removed it.
        var other = History(Field("other-birth-date"), "1988-04-12") with { RemovedOn = D(2022, 6, 1) };
        Assert.Equal([1, 1, 0], new[] { D(1999, 1, 1), D(2022, 6, 1), D(2022, 6, 2) }.Select(d => other.AsOf(d).Always.Count));
    }

    // ---- Facts ----

    private static DateOnly D(int year, int month, int day) => new(year, month, day);
    private static DateTime Y(int year) => new(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static DateTime At(DateOnly day, int hour = 18) => day.ToDateTime(new TimeOnly(hour, 0), DateTimeKind.Utc);
    private static DateTime End(DateOnly day) => IndexFactDays.OfNobody.EndOf(Jurisdiction, null, day);

    private static (string?, string?) Said(IndexAnswer answer) => (answer.LastKnown?.Value, answer.Next?.Value);

    private static IndexFact Fact(string? value, string kind, IndexFactDate date, DateTime at, DateTime? shownFrom, SourceReport? source, string? label = null, Guid? merge = null) => new(
        new IndexFactSubject(Jurisdiction, MasterIndexTypes.Name, Record), "any", value is null ? IndexFactValue.Blank : new IndexFactValue(value, Label: label), date,
        value is null ? IndexFactKinds.Emptied : kind, kind == IndexFactKinds.Changed ? IndexFactSaidBy.Nobody : IndexFactSaidBy.Default,
        new IndexFactRecording(at, User, null, shownFrom), merge is { } id ? IndexFactOrigin.Merge(id) : IndexFactOrigin.Edit, source);

    private static IndexFact First(string value, SourceReport? source = null, string? label = null) =>
        Fact(value, IndexFactKinds.First, IndexFactDate.RecordedOn(Made), At(Made), At(Made), source, label);

    /// <summary>Typed that day. The save would have called it what it is among all facts.</summary>
    private static IndexFact Edit(string? value, DateOnly day, SourceReport? source = null, int at = 18) =>
        Fact(value, IndexFactKinds.Changed, IndexFactDate.RecordedOn(day), At(day, at), At(day, at), source);

    /// <summary>From an old system, beside a record that somebody else keeps.</summary>
    private static IndexFact Import(string value, DateOnly? earliest, DateOnly? latest)
    {
        var fact = Fact(value, IndexFactKinds.Imported, IndexFactDate.NotKnown, At(D(2026, 1, 1)), shownFrom: null, source: null);
        Set(fact, nameof(IndexFact.EarliestOn), earliest);
        Set(fact, nameof(IndexFact.LatestOn), latest);
        Set(fact, nameof(IndexFact.BesideOnly), true);
        return fact;
    }

    private static IndexFact Correct(string value, IndexFact wrong, DateOnly on, SourceReport? source = null)
    {
        Wrong(wrong, wrong.Id);
        var fact = Corrects(value, wrong.Id, on, source);
        Set(fact, nameof(IndexFact.EarliestOn), wrong.EarliestOn);
        Set(fact, nameof(IndexFact.LatestOn), wrong.LatestOn);
        return fact;
    }

    private static IndexFact Corrects(string value, Guid wrong, DateOnly on, SourceReport? source = null)
    {
        var fact = Kind(Edit(value, on, source), IndexFactKinds.Corrected);
        Set(fact, nameof(IndexFact.CorrectsFactId), wrong);
        return fact;
    }

    private static IndexFact Wrong(IndexFact fact, Guid id)
    {
        Set(fact, nameof(IndexFact.Id), id);
        Set(fact, nameof(IndexFact.InErrorAtUtc), At(D(2022, 6, 1)));
        return fact;
    }

    private static IndexFact Undone(IndexFact fact, int year)
    {
        fact.MarkUndone(Y(year));
        return fact;
    }

    private static IndexFact Dated(IndexFact fact, DateOnly day)
    {
        Set(fact, nameof(IndexFact.EarliestOn), day);
        Set(fact, nameof(IndexFact.LatestOn), day);
        return fact;
    }

    private static IndexFact Kind(IndexFact fact, string kind, Guid? of = null)
    {
        Set(fact, nameof(IndexFact.Kind), kind);
        Set(fact, nameof(IndexFact.MergeId), of);
        return fact;
    }

    private static void Set(IndexFact fact, string property, object? value)
    {
        var type = typeof(IndexFact);
        while (type!.GetProperty(property, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly) is null)
            type = type.BaseType;
        type.GetProperty(property)!.SetValue(fact, value);
    }

    private static IndexHeld Held(IndexFactField field, string? value, DateTime? made = null, SourceReport? source = null) => new(
        Record, field.IsOfItem ? Row : null, field, value is null ? IndexFactValue.Blank : new IndexFactValue(value, Label: field == Race ? "Today" : null),
        new IndexFactMaking(made ?? At(Made), User, null, null, Jurisdiction, Older: false), source);

    private static IndexFieldHistory History(IndexFactField field, string? held, params IndexFact[] facts) => Of(Held(field, held), true, facts, [])!;

    private static IndexFieldHistory History(IndexFactField field, string? held, bool tellsErrors, IndexFact[] facts) => Of(Held(field, held), tellsErrors, facts, [])!;

    private static IndexHistoryEntries Entries(bool tellsErrors) => new(IndexFactDays.OfNobody, new HashSet<Guid>(), new HashSet<Guid>(), new Dictionary<Guid, Guid>(), tellsErrors);

    private static IndexFieldHistory? Of(IndexHeld held, bool tellsErrors, IndexFact[] seen, IndexFact[] hidden) =>
        IndexFieldHistory.Of(held, Entries(tellsErrors).Of(held, seen, hidden, asShown: false));

    private static IndexRecordTrail Trail(IndexHeld held, IndexFact[] seen, IndexFact[] hidden) => new(
        Record, At(Made), DateTime.MinValue, null, [], [(held.Field, Entries(true).Of(held, seen, hidden, asShown: true))], []);
}
