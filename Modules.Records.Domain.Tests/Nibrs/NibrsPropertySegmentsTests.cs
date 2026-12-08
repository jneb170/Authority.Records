using System.Reflection;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using static Modules.Records.Domain.Tests.Nibrs.NibrsTestIncident;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>
/// The Property Segments derived from the report's property and the offenses' answers (roadmap 1.10N PR 2a,
/// specification "From property entries to Property Segments"): each of decisions D1 to D5, D8 and D9, and the User
/// Manual's worked examples.
/// </summary>
public sealed class NibrsPropertySegmentsTests
{
    private const string Burned = "2";
    private const string Counterfeited = "3";
    private const string Damaged = "4";
    private const string Recovered = "5";
    private const string Seized = "6";
    private const string Stolen = "7";

    private static int _itemNumber;

    /// <summary>A property entry on the incident: its loss type, description code and value as recorded.</summary>
    private static NibrsPropertyEntry Entry(string lossType, string code, long? value = null, bool unknown = false,
        DateOnly? on = null, int? item = null) =>
        new(Guid.NewGuid(), item ?? Interlocked.Increment(ref _itemNumber), lossType, code, code, value, unknown, on);

    private static Incident IncidentWith(params (string Code, string? AttemptedCompleted)[] offenses)
    {
        var incident = Create();
        foreach (var (code, attemptedCompleted) in offenses)
            incident.AddOffense(code, Offense(attemptedCompleted: attemptedCompleted, location: "20"), Context);
        return incident;
    }

    private static Incident Burglary(string attemptedCompleted = "C") => IncidentWith(("220", attemptedCompleted));

    private static IReadOnlyList<NibrsPropertySegment> Build(Incident incident, params NibrsPropertyEntry[] entries) =>
        NibrsPropertySegments.Build(incident, entries, NibrsDrugPriorities.National);

    private static NibrsPropertySegment Only(IReadOnlyList<NibrsPropertySegment> segments, string lossType) =>
        Assert.Single(segments, s => s.LossType == lossType);

    private static IReadOnlyList<(string Code, long? Value)> Values(NibrsPropertySegment segment) =>
        segment.Descriptions.Select(d => (d.Code, d.Value)).ToList();

    // ---------------------------------------------------------------------
    // D1: which entries are reported
    // ---------------------------------------------------------------------

    [Fact]
    public void D1_local_roles_and_none_or_unknown_entries_are_not_reported()
    {
        // Evidence, Found, Lost, Safekeeping and an agency's own roles carry values other than 2 to 7; None and Unknown
        // are never item roles (1.10 D3), so an entry carrying them is left out as well.
        var segments = Build(Burglary(), Entry("EV", "13", 400), Entry("FOUND", "04", 100), Entry("1", "20", 5), Entry("8", "20", 5));

        Assert.Empty(segments);
    }

    [Fact]
    public void D2_each_loss_type_is_one_segment_in_de14_order_and_one_code_is_one_description_with_the_total()
    {
        var incident = IncidentWith(("220", "C"), ("290", "C"), ("200", "C"));

        var segments = Build(incident,
            Entry(Stolen, "04", 300), Entry(Stolen, "04", 150), Entry(Stolen, "20", 40),
            Entry(Damaged, "36", 250), Entry(Burned, "35", 9000));

        Assert.Equal([Burned, Damaged, Stolen], segments.Select(s => s.LossType));
        // DE 16 guidance: two bicycles, $300 and $150, are one 04 at $450.
        Assert.Equal([("04", 450L), ("20", 40L)], Values(Only(segments, Stolen)));
        Assert.All(segments, s => Assert.Empty(s.Drugs));
    }

    // ---------------------------------------------------------------------
    // D2: folding into 77 Other past ten descriptions
    // ---------------------------------------------------------------------

    /// <summary>
    /// The User Manual's 14-item burglary (DE 15 and DE 16): a stamp collection, jewelry and silverware, a computer,
    /// clothes, a TV and a stereo, household goods, cash, office equipment, a firearm, a bicycle, two credit cards and ten
    /// blank checks.
    /// </summary>
    private static NibrsPropertyEntry[] FourteenItemBurglary() =>
    [
        Entry(Stolen, "46", 10_000),
        Entry(Stolen, "17", 4_000), Entry(Stolen, "17", 1_800),
        Entry(Stolen, "07", 1_800),
        Entry(Stolen, "06", 1_500),
        Entry(Stolen, "26", 700), Entry(Stolen, "26", 400),
        Entry(Stolen, "16", 400),
        Entry(Stolen, "20", 350),
        Entry(Stolen, "23", 250),
        Entry(Stolen, "13", 150),
        Entry(Stolen, "04", 100),
        Entry(Stolen, "09", 25), // credit cards: the FBI fixes $0 whatever is recorded
        Entry(Stolen, "22"),     // blank checks: $0
    ];

    [Fact]
    public void D2_the_user_manuals_14_item_burglary_reports_the_nine_most_valuable_and_77_other_at_100()
    {
        var stolen = Only(Build(Burglary(), FourteenItemBurglary()), Stolen);

        Assert.Equal(
            [("06", 1_500L), ("07", 1_800L), ("13", 150L), ("16", 400L), ("17", 5_800L), ("20", 350L), ("23", 250L), ("26", 1_100L),
             ("46", 10_000L), ("77", 100L)],
            Values(stolen));
    }

    [Fact]
    public void D2_recovered_folds_the_codes_stolen_folded_so_the_recovered_bicycle_is_77()
    {
        // Only two descriptions are recovered, but the bicycle's theft was reported as 77, so its recovery is too (072, 084).
        var recoveredOn = new DateOnly(2026, 6, 20);
        var segments = Build(Burglary(), [.. FourteenItemBurglary(), Entry(Recovered, "04", 80, on: recoveredOn), Entry(Recovered, "46", 10_000, on: recoveredOn)]);

        var recovered = Only(segments, Recovered);
        Assert.Equal([("46", 10_000L), ("77", 80L)], Values(recovered));
        Assert.All(recovered.Descriptions, d => Assert.Equal(recoveredOn, d.DateRecovered));
    }

    [Fact]
    public void D2_a_recovered_77_joins_the_codes_stolen_folded_into_one_77()
    {
        // Recovered has only the bicycle Stolen folded and a 77 of its own: one 77 (306 forbids two), with both values and
        // the earlier date.
        var segments = Build(Burglary(), [.. FourteenItemBurglary(),
            Entry(Recovered, "04", 80, on: new DateOnly(2026, 6, 22)), Entry(Recovered, "77", 15, on: new DateOnly(2026, 6, 20))]);

        var other = Assert.Single(Only(segments, Recovered).Descriptions);
        Assert.Equal(("77", 95L, new DateOnly(2026, 6, 20)), (other.Code, other.Value!.Value, other.DateRecovered!.Value));
    }

    [Fact]
    public void D2_an_existing_77_takes_no_slot_and_joins_the_fold_with_its_earliest_date()
    {
        // Eleven codes other than 77, and a 77 of its own: the nine most valuable stay; the other two join the 77.
        var entries = Enumerable.Range(0, 11)
            .Select(i => Entry(Recovered, new[] { "01", "02", "03", "04", "05", "06", "07", "08", "11", "12", "13" }[i], 1_000 - i * 10,
                on: new DateOnly(2026, 6, 10 + i)))
            .Append(Entry(Recovered, "77", 5, on: new DateOnly(2026, 6, 30)))
            .ToArray();

        var recovered = Only(Build(Burglary(), entries), Recovered);

        Assert.Equal(10, recovered.Descriptions.Count);
        Assert.Equal(["01", "02", "03", "04", "05", "06", "07", "08", "11", "77"], recovered.Descriptions.Select(d => d.Code));
        var other = recovered.Descriptions.Single(d => d.Code == "77");
        Assert.Equal(910 + 900 + 5, other.Value); // 12 ($910), 13 ($900) and the 77 ($5)
        Assert.Equal(new DateOnly(2026, 6, 19), other.DateRecovered); // 12's date, the earliest of the three
    }

    [Fact]
    public void D2_ten_descriptions_or_fewer_are_never_folded_and_an_existing_77_stays_as_it_is()
    {
        var codes = new[] { "01", "02", "03", "04", "05", "06", "07", "08", "11", "77" };

        var stolen = Only(Build(Burglary(), codes.Select(c => Entry(Stolen, c, 10)).ToArray()), Stolen);

        Assert.Equal(codes, stolen.Descriptions.Select(d => d.Code));
    }

    [Fact]
    public void D2_ties_keep_the_lower_code_unknown_counts_as_one_and_a_blank_value_as_zero()
    {
        var entries = new[]
        {
            Entry(Stolen, "01", 50), Entry(Stolen, "02", 50), Entry(Stolen, "03", 50), Entry(Stolen, "04", 50),
            Entry(Stolen, "05", 50), Entry(Stolen, "06", 50), Entry(Stolen, "07", 50),
            Entry(Stolen, "08", 50), Entry(Stolen, "11", 50),
            Entry(Stolen, "12", 50), // the tenth at $50: a tie lost on its code
            Entry(Stolen, "13", unknown: true), // $1
            Entry(Stolen, "14"), // blank, $0
        };

        var stolen = Only(Build(Burglary(), entries), Stolen);

        Assert.Equal(["01", "02", "03", "04", "05", "06", "07", "08", "11", "77"], stolen.Descriptions.Select(d => d.Code));
        Assert.Equal(51, stolen.Descriptions.Single(d => d.Code == "77").Value);
    }

    [Fact]
    public void D2_recovered_folds_further_by_value_when_more_than_ten_remain()
    {
        // Stolen folds 13 and 14; Recovered has those two and eleven others: they fold first, then the cheapest others.
        var stolenCodes = new[] { "01", "02", "03", "04", "05", "06", "07", "08", "11", "13", "14" };
        var stolen = stolenCodes.Select((c, i) => Entry(Stolen, c, c is "13" or "14" ? 1 : 100 + i));
        var recoveredCodes = new[] { "01", "02", "03", "04", "05", "06", "07", "08", "11", "12", "15", "13", "14" };
        var recovered = recoveredCodes.Select((c, i) => Entry(Recovered, c, 1_000 - i, on: new DateOnly(2026, 6, 1)));

        var segments = Build(Burglary(), [.. stolen, .. recovered]);

        Assert.Equal(["01", "02", "03", "04", "05", "06", "07", "08", "11", "77"], Only(segments, Stolen).Descriptions.Select(d => d.Code));
        var recoveredSegment = Only(segments, Recovered);
        Assert.Equal(["01", "02", "03", "04", "05", "06", "07", "08", "11", "77"], recoveredSegment.Descriptions.Select(d => d.Code));
        // 77 holds 13 and 14 (Stolen's fold) and 12 and 15, the two cheapest of the eleven left.
        Assert.Equal((1_000 - 9) + (1_000 - 10) + (1_000 - 11) + (1_000 - 12), recoveredSegment.Descriptions.Single(d => d.Code == "77").Value);
    }

    [Fact]
    public void D2_when_recovered_folds_further_the_codes_stolen_reports_are_the_last_to_go()
    {
        // A completed 280 recovers property not stolen in this incident (072's exception) beside a burglary's ten stolen
        // descriptions: the costly codes with no theft here fold before the stolen codes, which keep their own code in
        // both segments (072, 084).
        var incident = IncidentWith(("220", "C"), ("280", "C"));
        var stolenCodes = new[] { "01", "02", "04", "06", "07", "08", "11", "12", "13", "14" };
        var stolen = stolenCodes.Select(c => Entry(Stolen, c, 100));
        var recovered = stolenCodes.Take(9).Select(c => Entry(Recovered, c, 100, on: new DateOnly(2026, 6, 1)))
            .Concat(new[] { "15", "16", "17" }.Select(c => Entry(Recovered, c, 50_000, on: new DateOnly(2026, 6, 1))));

        var segments = Build(incident, [.. stolen, .. recovered]);

        Assert.Equal(stolenCodes, Only(segments, Stolen).Descriptions.Select(d => d.Code));
        var recoveredSegment = Only(segments, Recovered);
        Assert.Equal([.. stolenCodes.Take(9), "77"], recoveredSegment.Descriptions.Select(d => d.Code));
        Assert.Equal(150_000, recoveredSegment.Descriptions.Single(d => d.Code == "77").Value);
    }

    [Fact]
    public void D2_a_stolen_77_reported_as_it_is_stays_77_when_recovered_folds_further()
    {
        // Stolen has ten descriptions, its own 77 among them, so it folds nothing; Recovered has those ten and two costly
        // codes with no theft here (a 280's recovery). The two fold into Recovered's 77 with it; the stolen codes stay.
        var incident = IncidentWith(("220", "C"), ("280", "C"));
        var stolenCodes = new[] { "01", "02", "04", "06", "07", "08", "11", "12", "13", "77" };
        var stolen = stolenCodes.Select(c => Entry(Stolen, c, 100));
        var recovered = stolenCodes.Select(c => Entry(Recovered, c, 90, on: new DateOnly(2026, 6, 1)))
            .Concat(new[] { "15", "16" }.Select(c => Entry(Recovered, c, 50_000, on: new DateOnly(2026, 6, 1))));

        var segments = Build(incident, [.. stolen, .. recovered]);

        Assert.Equal(stolenCodes, Only(segments, Stolen).Descriptions.Select(d => d.Code));
        var recoveredSegment = Only(segments, Recovered);
        Assert.Equal(stolenCodes, recoveredSegment.Descriptions.Select(d => d.Code));
        Assert.Equal(90 + 100_000, recoveredSegment.Descriptions.Single(d => d.Code == "77").Value);
    }

    [Fact]
    public void D2_seized_drugs_in_a_drug_case_are_never_folded_and_take_their_slot_first()
    {
        var incident = IncidentWith(("35A", "C"));
        var entries = new[] { "01", "02", "03", "04", "05", "06", "07", "08", "11", "12", "13" }
            .Select(c => Entry(Seized, c, 5_000))
            .Append(Entry(Seized, "10"))
            .ToArray();

        var seized = Only(Build(incident, entries), Seized);

        Assert.Equal(10, seized.Descriptions.Count);
        Assert.Contains(seized.Descriptions, d => d.Code == "10" && d.Value is null);
        Assert.Equal(["01", "02", "03", "04", "05", "06", "07", "08", "10", "77"], seized.Descriptions.Select(d => d.Code));
        Assert.Equal(15_000, seized.Descriptions.Single(d => d.Code == "77").Value);
    }

    [Fact]
    public void D2_vehicle_codes_are_never_folded_while_de18_counts_them()
    {
        // A cheap trailer (24) among eleven costlier items from a completed 240: it keeps its code, since DE 18 counts it (359).
        var incident = IncidentWith(("240", "C"), ("23H", "C"));
        var entries = new[] { "01", "02", "04", "06", "07", "08", "11", "12", "13", "14", "15" }
            .Select(c => Entry(Stolen, c, 5_000))
            .Append(Entry(Stolen, "24", 10))
            .ToArray();

        var stolen = Only(Build(incident, entries), Stolen);

        Assert.Contains(stolen.Descriptions, d => d.Code == "24" && d.Value == 10);
        Assert.Equal(10, stolen.Descriptions.Count);
        Assert.Equal(1, stolen.StolenVehicles);
    }

    [Fact]
    public void D2_with_a_completed_240_a_vehicle_code_still_folds_in_another_loss_type()
    {
        // DE 18 and DE 19 count only the Stolen and Recovered segments, so a damaged trailer is folded like anything else.
        var incident = IncidentWith(("240", "C"), ("290", "C"));
        var entries = new[] { "01", "02", "04", "06", "07", "08", "11", "12", "13", "14", "15" }
            .Select(c => Entry(Damaged, c, 5_000))
            .Append(Entry(Damaged, "24", 10))
            .ToArray();

        var damaged = Only(Build(incident, entries), Damaged);

        Assert.DoesNotContain(damaged.Descriptions, d => d.Code == "24");
        Assert.Equal(10, damaged.Descriptions.Count);
    }

    [Fact]
    public void D2_without_a_completed_240_a_vehicle_code_folds_like_any_other()
    {
        var incident = IncidentWith(("23H", "C"));
        var entries = new[] { "01", "02", "04", "06", "07", "08", "11", "12", "13", "14", "15" }
            .Select(c => Entry(Stolen, c, 5_000))
            .Append(Entry(Stolen, "24", 10))
            .ToArray();

        var stolen = Only(Build(incident, entries), Stolen);

        Assert.DoesNotContain(stolen.Descriptions, d => d.Code == "24");
        Assert.Null(stolen.StolenVehicles);
    }

    // ---------------------------------------------------------------------
    // D3: values
    // ---------------------------------------------------------------------

    [Fact]
    public void D3_all_unknown_is_one_part_unknown_is_the_known_total_and_none_recorded_is_blank()
    {
        var segments = Build(Burglary(),
            Entry(Stolen, "04", unknown: true), Entry(Stolen, "04", unknown: true),
            Entry(Stolen, "07", 900), Entry(Stolen, "07", unknown: true),
            Entry(Stolen, "17"), Entry(Stolen, "17"),
            Entry(Stolen, "20", unknown: true), Entry(Stolen, "20"));

        Assert.Equal([("04", 1L), ("07", 900L), ("17", null), ("20", 1L)], Values(Only(segments, Stolen)));
    }

    [Theory]
    [InlineData("09", 250L, 0L)]
    [InlineData("22", null, 0L)]
    [InlineData("48", 10L, 0L)]
    [InlineData("65", 30L, 0L)]
    [InlineData("66", null, 0L)]
    [InlineData("88", 12_000L, 1L)]
    public void D3_the_fbis_fixed_values_are_reported_whatever_was_recorded(string code, long? recorded, long reported)
    {
        var stolen = Only(Build(Burglary(), Entry(Stolen, code, recorded)), Stolen);

        Assert.Equal(reported, Assert.Single(stolen.Descriptions).Value);
    }

    [Theory]
    [InlineData("C", null)]
    [InlineData("U", null)] // D21: unfounded counts as completed
    [InlineData("A", 40L)]
    public void D3_seized_drugs_carry_no_value_only_with_a_completed_35a(string attemptedCompleted, long? expected)
    {
        var incident = IncidentWith(("35A", attemptedCompleted));

        var seized = Only(Build(incident, Entry(Seized, "10", 40)), Seized);

        Assert.Equal(expected, Assert.Single(seized.Descriptions).Value);
    }

    [Fact]
    public void D3_drugs_stolen_in_a_burglary_carry_their_value()
    {
        var incident = IncidentWith(("220", "C"), ("35A", "C"));

        var stolen = Only(Build(incident, Entry(Stolen, "10", 600)), Stolen);

        Assert.Equal(600, Assert.Single(stolen.Descriptions).Value);
    }

    // ---------------------------------------------------------------------
    // D4: the date recovered
    // ---------------------------------------------------------------------

    [Fact]
    public void D4_a_recovered_description_reports_its_earliest_date_and_no_other_loss_type_has_one()
    {
        var segments = Build(Burglary(),
            Entry(Stolen, "04", 300, on: new DateOnly(2026, 6, 1)),
            Entry(Recovered, "04", 200, on: new DateOnly(2026, 6, 24)),
            Entry(Recovered, "04", 50, on: new DateOnly(2026, 6, 4)),
            Entry(Recovered, "17", 50));

        Assert.Null(Assert.Single(Only(segments, Stolen).Descriptions).DateRecovered);
        var recovered = Only(segments, Recovered).Descriptions;
        Assert.Equal(new DateOnly(2026, 6, 4), recovered.Single(d => d.Code == "04").DateRecovered);
        Assert.Equal(250, recovered.Single(d => d.Code == "04").Value);
        Assert.Null(recovered.Single(d => d.Code == "17").DateRecovered); // none recorded: 356 or 305 is the check's (PR 4)
    }

    // ---------------------------------------------------------------------
    // D5: stolen and recovered vehicles
    // ---------------------------------------------------------------------

    [Fact]
    public void D5_the_user_manuals_three_cars_two_recovered_on_different_days()
    {
        // DE 17 example: three cars stolen from a used car lot on 28 March 2018; one recovered on 1 April, a second on 24
        // April. DE 17 is 20180401; DE 18 counts three and DE 19 two.
        var incident = IncidentWith(("240", "C"));
        var stolenOn = new DateOnly(2018, 3, 28);

        var segments = Build(incident,
            Entry(Stolen, "03", 18_000, on: stolenOn), Entry(Stolen, "03", 22_000, on: stolenOn), Entry(Stolen, "03", 15_000, on: stolenOn),
            Entry(Recovered, "03", 17_000, on: new DateOnly(2018, 4, 24)), Entry(Recovered, "03", 14_000, on: new DateOnly(2018, 4, 1)));

        var stolen = Only(segments, Stolen);
        Assert.Equal([("03", 55_000L)], Values(stolen));
        Assert.Equal(3, stolen.StolenVehicles);
        Assert.Null(stolen.RecoveredVehicles);

        var recovered = Only(segments, Recovered);
        var cars = Assert.Single(recovered.Descriptions);
        Assert.Equal(("03", 31_000L, new DateOnly(2018, 4, 1)), (cars.Code, cars.Value!.Value, cars.DateRecovered!.Value));
        Assert.Equal(2, recovered.RecoveredVehicles);
        Assert.Null(recovered.StolenVehicles);
    }

    [Fact]
    public void D5_each_vehicle_is_counted_so_neither_count_is_less_than_the_vehicle_codes_reported()
    {
        // Errors 388 and 389 by construction: every vehicle code reported is at least one entry, and each entry is counted.
        var incident = IncidentWith(("240", "C"));

        var segments = Build(incident, Entry(Stolen, "03", 9_000), Entry(Stolen, "37", 20_000),
            Entry(Recovered, "03", 8_000, on: new DateOnly(2026, 6, 2)), Entry(Recovered, "37", 15_000, on: new DateOnly(2026, 6, 3)));

        Assert.Equal((2, 2), (Only(segments, Stolen).StolenVehicles, Only(segments, Recovered).RecoveredVehicles));
        Assert.Equal(2, Only(segments, Recovered).Descriptions.Count(d => NibrsCodes.MotorVehicleDescriptions.Contains(d.Code)));
    }

    [Theory]
    [InlineData("A", null)]
    [InlineData("C", 2)]
    [InlineData("U", 2)] // D21
    public void D5_vehicles_are_counted_only_with_a_completed_240(string attemptedCompleted, int? expected)
    {
        var incident = IncidentWith(("240", attemptedCompleted), ("220", "C"));

        var stolen = Only(Build(incident, Entry(Stolen, "03", 9_000), Entry(Stolen, "37", 20_000), Entry(Stolen, "38", 300)), Stolen);

        Assert.Equal(expected, stolen.StolenVehicles);
    }

    [Theory]
    [InlineData("A", null)]
    [InlineData("C", 1)]
    [InlineData("U", 1)] // D21
    public void D5_recovered_vehicles_are_counted_only_with_a_completed_240(string attemptedCompleted, int? expected)
    {
        var incident = IncidentWith(("240", attemptedCompleted), ("220", "C"));

        var recovered = Only(Build(incident, Entry(Stolen, "03", 9_000), Entry(Recovered, "03", 8_000, on: new DateOnly(2026, 6, 2)),
            Entry(Recovered, "38", 100, on: new DateOnly(2026, 6, 2))), Recovered);

        Assert.Equal(expected, recovered.RecoveredVehicles);
        Assert.Null(recovered.StolenVehicles);
    }

    [Fact]
    public void D5_a_completed_240_with_no_stolen_vehicle_leaves_de18_blank_never_00()
    {
        // Error 358 is the check's (PR 4); the projection never invents 00 = Unknown.
        var incident = IncidentWith(("240", "C"));

        var segments = Build(incident, Entry(Stolen, "38", 300), Entry(Recovered, "38", 200, on: new DateOnly(2026, 6, 2)));

        Assert.Null(Only(segments, Stolen).StolenVehicles);
        Assert.Null(Only(segments, Recovered).RecoveredVehicles);
    }

    [Fact]
    public void D5_vehicles_in_other_loss_types_are_never_counted()
    {
        var incident = IncidentWith(("240", "C"), ("290", "C"));

        var damaged = Only(Build(incident, Entry(Damaged, "03", 2_000)), Damaged);

        Assert.Null(damaged.StolenVehicles);
        Assert.Null(damaged.RecoveredVehicles);
    }

    // ---------------------------------------------------------------------
    // D8: the offenses' answers
    // ---------------------------------------------------------------------

    [Fact]
    public void D8_each_answer_adds_a_none_or_an_unknown_segment_one_of_each_at_most()
    {
        var incident = IncidentWith(("220", "C"), ("23H", "A"), ("120", "A"));
        var offenses = incident.Offenses.ToDictionary(o => o.OffenseCode);
        incident.SetOffensePropertyLoss(offenses["220"].Id, "1", null, Context);
        incident.SetOffensePropertyLoss(offenses["23H"].Id, "8", null, Context);
        incident.SetOffensePropertyLoss(offenses["120"].Id, "8", null, Context);

        var segments = Build(incident, Entry(Counterfeited, "22", 0));

        Assert.Equal(["1", Counterfeited, "8"], segments.Select(s => s.LossType));
        Assert.All(segments.Where(s => s.LossType is "1" or "8"), s =>
        {
            Assert.Empty(s.Descriptions);
            Assert.Null(s.StolenVehicles);
            Assert.Null(s.RecoveredVehicles);
            Assert.Empty(s.Drugs);
        });
    }

    [Fact]
    public void D8_an_answer_on_an_offense_that_does_not_use_property_is_ignored()
    {
        // No command writes one (the save refuses it and reclassifying clears it); the derivation ignores any all the same.
        var incident = IncidentWith(("13B", "C"));
        typeof(IncidentOffense).GetProperty(nameof(IncidentOffense.PropertyLoss))!
            .SetValue(incident.Offenses.Single(), "1", BindingFlags.NonPublic | BindingFlags.Instance, null, null, null);

        Assert.Empty(Build(incident));
    }

    // ---------------------------------------------------------------------
    // D9: the derived None of an all-attempted incident
    // ---------------------------------------------------------------------

    [Fact]
    public void D9_property_offenses_all_attempted_with_nothing_recorded_report_one_none_segment()
    {
        var incident = IncidentWith(("220", "A"), ("23F", "A"), ("13A", "C"));

        var segment = Assert.Single(Build(incident));

        Assert.Equal("1", segment.LossType);
        Assert.Empty(segment.Descriptions);
    }

    [Fact]
    public void D9_an_explicit_answer_replaces_the_derived_none()
    {
        var incident = IncidentWith(("220", "A"));
        incident.SetOffensePropertyLoss(incident.Offenses.Single().Id, "8", null, Context);

        Assert.Equal(["8"], Build(incident).Select(s => s.LossType));
    }

    [Fact]
    public void D9_a_reported_entry_replaces_the_derived_none()
    {
        // 077 flags a stolen item beside an attempted burglary (PR 4); the projection reports what the record holds.
        var incident = IncidentWith(("220", "A"));

        Assert.Equal([Stolen], Build(incident, Entry(Stolen, "04", 100)).Select(s => s.LossType));
    }

    [Theory]
    [InlineData("C")]
    [InlineData("U")]
    [InlineData(null)]
    public void D9_no_none_is_derived_unless_every_property_offense_is_attempted(string? other)
    {
        var incident = IncidentWith(("220", "A"), ("23H", other));

        Assert.Empty(Build(incident));
    }

    [Fact]
    public void D9_an_incident_with_no_property_offense_reports_no_property()
    {
        // 13B must be completed (256), but the derivation reads only the property offenses: no segment either way.
        var incident = IncidentWith(("13B", "C"), ("13C", "A"));

        Assert.Empty(Build(incident));
    }

    // ---------------------------------------------------------------------
    // The views' helpers (1.10N PR 3): what Build derived, and from which entries
    // ---------------------------------------------------------------------

    [Fact]
    public void DerivesNone_agrees_with_the_none_segment_build_derives()
    {
        var attempted = IncidentWith(("220", "A"), ("23H", "A"));
        Assert.True(NibrsPropertySegments.DerivesNone(attempted, []));
        Assert.Equal("1", Assert.Single(Build(attempted)).LossType);

        // A local role is no property reported, so the None is still derived.
        Assert.True(NibrsPropertySegments.DerivesNone(attempted, [Entry("EV", "13", 10)]));

        // An item reported, an answer given, or a completed property offense: not derived.
        Assert.False(NibrsPropertySegments.DerivesNone(attempted, [Entry(Stolen, "13", 10)]));
        var answered = IncidentWith(("220", "A"));
        answered.SetOffensePropertyLoss(answered.Offenses.Single().Id, "8", null, Context);
        Assert.False(NibrsPropertySegments.DerivesNone(answered, []));
        Assert.False(NibrsPropertySegments.DerivesNone(IncidentWith(("220", "A"), ("23H", "C")), []));
        Assert.False(NibrsPropertySegments.DerivesNone(IncidentWith(("13B", "A")), []));
    }

    [Fact]
    public void EntriesOf_names_the_items_of_each_description_and_those_folded_into_77()
    {
        // The User Manual's 14-item burglary: nine descriptions kept and the rest folded into 77 Other.
        var entries = FourteenItemBurglary();
        var stolen = Only(Build(Burglary(), entries), Stolen);
        var reported = stolen.Descriptions.Select(d => d.Code).ToHashSet();

        var all = new List<NibrsPropertyEntry>();
        foreach (var description in stolen.Descriptions)
        {
            var of = NibrsPropertySegments.EntriesOf(stolen, description, entries);
            Assert.NotEmpty(of);
            Assert.All(of, e => Assert.True(e.DescriptionCode == description.Code
                                            || (description.Code == "77" && !reported.Contains(e.DescriptionCode))));
            Assert.Equal(of.OrderBy(e => e.ItemNumber), of);
            all.AddRange(of);
        }

        // Every stolen item is under exactly one description.
        Assert.Equal(entries.Where(e => e.LossType == Stolen).Select(e => e.InvolvementId).Order(), all.Select(e => e.InvolvementId).Order());
    }

    [Fact]
    public void EntriesOf_reads_only_the_segments_own_loss_type()
    {
        var entries = new[] { Entry(Stolen, "13", 100), Entry(Recovered, "13", 100, on: new DateOnly(2026, 6, 2)), Entry("EV", "13", 5) };
        var segments = Build(Burglary(), entries);
        var recovered = Only(segments, Recovered);

        var of = NibrsPropertySegments.EntriesOf(recovered, Assert.Single(recovered.Descriptions), entries);

        Assert.Equal(entries[1].InvolvementId, Assert.Single(of).InvolvementId);
    }

    [Fact]
    public void SeizedDrugEntries_are_the_seized_drugs_of_a_drug_case_only()
    {
        NibrsPropertyEntry Drugs(string lossType, params NibrsPropertyDrugLine[] lines) =>
            new(Guid.NewGuid(), Interlocked.Increment(ref _itemNumber), lossType, "10", "10", null, false, null, lines);
        var entries = new[]
        {
            Drugs(Seized, new NibrsPropertyDrugLine("E", 2.125m, "LB")),
            Drugs(Seized, new NibrsPropertyDrugLine("A", 1.5m, "KG")),
            // Drugs held as evidence, or stolen, are kept on the record and not reported (D6).
            Drugs("EV", new NibrsPropertyDrugLine("H", 1m, "GM")),
            Drugs(Stolen, new NibrsPropertyDrugLine("D", 1m, "GM")),
        };

        var drugCase = IncidentWith(("35A", "C"));
        Assert.Equal(["A", "E"], NibrsPropertySegments.SeizedDrugEntries(drugCase, entries).Select(d => d.DrugType).Order());
        Assert.Empty(NibrsPropertySegments.SeizedDrugEntries(IncidentWith(("35A", "A")), entries));
        Assert.Empty(NibrsPropertySegments.SeizedDrugEntries(Burglary(), entries));
    }
}
