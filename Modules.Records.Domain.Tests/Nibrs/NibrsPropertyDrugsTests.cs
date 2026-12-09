using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using static Modules.Records.Domain.Tests.Nibrs.NibrsTestIncident;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>
/// The drug entries of the Property Segments (roadmap 1.10N PR 2b, specification "Drugs"): decisions D6, D7 and D10, the
/// agency's drug order and its defaults, and the worked examples the specification lists.
/// </summary>
public sealed class NibrsPropertyDrugsTests
{
    private const string Seized = "6";
    private const string Stolen = "7";

    private static int _itemNumber;

    private static NibrsPropertyDrugLine Line(string drugType, decimal? quantity, string measurement) => new(drugType, quantity, measurement);

    /// <summary>A seized drugs entry (10) holding <paramref name="lines"/>.</summary>
    private static NibrsPropertyEntry Drugs(params NibrsPropertyDrugLine[] lines) => Drugs(Seized, lines);

    private static NibrsPropertyEntry Drugs(string lossType, params NibrsPropertyDrugLine[] lines) =>
        new(Guid.NewGuid(), Interlocked.Increment(ref _itemNumber), lossType, "10", "10", null, false, null, lines);

    private static Incident IncidentWith(params (string Code, string? AttemptedCompleted)[] offenses)
    {
        var incident = Create();
        foreach (var (code, attemptedCompleted) in offenses)
            incident.AddOffense(code, Offense(attemptedCompleted: attemptedCompleted, location: "20"), Context);
        return incident;
    }

    private static Incident DrugCase() => IncidentWith(("35A", "C"));

    private static IReadOnlyList<NibrsPropertySegment> Build(Incident incident, IReadOnlyList<string>? priority, params NibrsPropertyEntry[] entries) =>
        NibrsPropertySegments.Build(incident, entries, priority ?? NibrsDrugPriorities.National);

    private static IReadOnlyList<NibrsDrugEntry> SeizedDrugs(Incident incident, params NibrsPropertyEntry[] entries) =>
        Assert.Single(Build(incident, null, entries), s => s.LossType == Seized).Drugs;

    private static string Show(IEnumerable<NibrsDrugEntry> entries) =>
        string.Join(" | ", entries.Select(e => $"{e.DrugType} {e.Quantity?.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) ?? "-"} {e.Measurement ?? "-"}"));

    // ---------------------------------------------------------------------
    // D6: one entry per drug type and measurement category
    // ---------------------------------------------------------------------

    [Theory]
    [InlineData("1.5 KG", "500 GM", "E 2.000 KG")]          // the kilogram line is the larger
    [InlineData("1 LB", "1 OZ", "E 1.063 LB")]               // 1.0625 lb exactly: half away from zero, not to even
    [InlineData("0.6 OZ", "10 GM", "E 0.953 OZ")]            // the specification's example: 10 g is 0.3527 oz
    [InlineData("10 GM", "0.6 OZ", "E 0.953 OZ")]            // the order of the lines does not matter
    [InlineData("1 KG", "1000 GM", "E 2.000 KG")]            // equal amounts: the larger unit
    [InlineData("1 GL", "1 FO", "E 1.008 GL")]               // 1 + 1/128 gallon
    [InlineData("1 LT", "500 ML", "E 1.500 LT")]
    [InlineData("2 FO", "100 ML", "E 159.147 ML")]           // 2 fl oz is 59.147059125 ml, less than 100 ml
    [InlineData("0.5 LB", "0.5 LB", "E 1.000 LB")]           // the same unit is summed exactly
    public void D6_lines_of_one_category_are_converted_into_the_unit_of_the_largest_line_and_summed(string first, string second, string expected)
    {
        static NibrsPropertyDrugLine Parse(string text)
        {
            var parts = text.Split(' ');
            return Line("E", decimal.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), parts[1]);
        }

        Assert.Equal(expected, Show(NibrsPropertyDrugs.Entries([Parse(first), Parse(second)])));
    }

    [Fact]
    public void D6_lines_on_two_items_are_one_entry()
    {
        var drugs = SeizedDrugs(DrugCase(), Drugs(Line("E", 0.6m, "OZ")), Drugs(Line("E", 10m, "GM")));

        Assert.Equal("E 0.953 OZ", Show(drugs));
    }

    [Fact]
    public void D6_a_positive_total_that_rounds_to_zero_is_a_trace()
    {
        // The property save keeps three decimals, so only a finer quantity reaches this guard: never reported as 0 (T-848).
        Assert.Equal("E 0.001 GM", Show(NibrsPropertyDrugs.Entries([Line("E", 0.0004m, "GM")])));
    }

    [Fact]
    public void D6_weight_capacity_and_units_of_one_drug_type_are_separate_entries_in_that_order()
    {
        // The specification's 15 plants and 5 lb of marijuana: two categories, two entries (306 allows them).
        Assert.Equal("E 5.000 LB | E 15.000 NP", Show(NibrsPropertyDrugs.Entries([Line("E", 15m, "NP"), Line("E", 5m, "LB")])));
        Assert.Equal("H 2.000 GM | H 3.000 ML | H 10.000 DU",
            Show(NibrsPropertyDrugs.Entries([Line("H", 10m, "DU"), Line("H", 3m, "ML"), Line("H", 2m, "GM")])));
    }

    [Fact]
    public void D6_dosage_units_and_plants_of_one_drug_type_are_never_combined()
    {
        // Two items, one counted in dosage units and one in plants: both are reported and the check reports 306 (PR 4).
        var entries = NibrsPropertyDrugs.Entries([Line("E", 4m, "NP"), Line("E", 20m, "DU"), Line("E", 2m, "NP")]);

        Assert.Equal("E 20.000 DU | E 6.000 NP", Show(entries));
    }

    [Fact]
    public void D6_a_drug_sent_to_the_lab_is_reported_as_one_xx_only_while_none_of_it_is_measured()
    {
        // The specification's bag of white powder sent to the lab.
        Assert.Equal("U 1.000 XX", Show(NibrsPropertyDrugs.Entries([Line("U", null, "XX")])));
        // Two items waiting for the lab are still one entry, quantity 1 (384).
        Assert.Equal("U 1.000 XX", Show(NibrsPropertyDrugs.Entries([Line("U", null, "XX"), Line("U", null, "XX")])));
        // Beside a measured line of the same drug the measured one is reported (RMS-018 says so, PR 4).
        Assert.Equal("B 3.000 GM", Show(NibrsPropertyDrugs.Entries([Line("B", null, "XX"), Line("B", 3m, "GM")])));
        // Another drug type's measured line does not hide it.
        Assert.Equal("B 3.000 GM | U 1.000 XX", Show(NibrsPropertyDrugs.Entries([Line("U", null, "XX"), Line("B", 3m, "GM")])));
    }

    [Fact]
    public void D6_lines_the_property_save_never_stores_are_left_out()
    {
        var entries = NibrsPropertyDrugs.Entries(
        [
            Line("X", 1m, "GM"),    // X is the projection's (1.10 refuses it)
            Line("Z", 1m, "GM"),    // not a DE 20 code
            Line("A", 1m, "TON"),   // not a DE 22 code
            Line("A", null, "GM"),  // a measured line with no quantity
            Line("A", 0m, "GM"),
            Line("C", 2m, "GM"),
        ]);

        Assert.Equal("C 2.000 GM", Show(entries));
    }

    [Fact]
    public void D6_up_to_three_entries_are_reported_in_code_order_whatever_the_priority()
    {
        // Ordering three or fewer by code keeps the projection independent of a setting that changes nothing reported.
        var incident = DrugCase();
        incident.SetNibrsDrugPriority(["L"], Context);
        NibrsPropertyEntry[] entries = [Drugs(Line("L", 2m, "GM"), Line("A", 1m, "GM")), Drugs(Line("E", 3m, "OZ"))];

        var national = Assert.Single(Build(incident, NibrsDrugPriorities.National, entries)).Drugs;
        var texas = Assert.Single(Build(incident, NibrsDrugPriorities.Texas, entries)).Drugs;

        Assert.Equal("A 1.000 GM | E 3.000 OZ | L 2.000 GM", Show(national));
        Assert.Equal(national, texas);
    }

    [Fact]
    public void D6_drug_lines_are_reported_only_on_seized_drugs_in_a_drug_case()
    {
        var line = Line("E", 1m, "OZ");

        // Seized drugs with no completed 35A carry their value, not drug entries (382).
        Assert.Empty(SeizedDrugs(IncidentWith(("35A", "A")), Drugs(line)));
        // Drugs stolen in a burglary beside a drug case are reported by value.
        var burglary = Build(IncidentWith(("220", "C"), ("35A", "C")), null, Drugs(Stolen, line), Drugs(line));
        Assert.Empty(Assert.Single(burglary, s => s.LossType == Stolen).Drugs);
        Assert.Equal("E 1.000 OZ", Show(Assert.Single(burglary, s => s.LossType == Seized).Drugs));
        // A drug line on an entry not described as drugs (no save stores one) is left out.
        var notDrugs = new NibrsPropertyEntry(Guid.NewGuid(), 99, Seized, "11", "11", 5, false, null, [line]);
        Assert.Equal("E 1.000 OZ", Show(SeizedDrugs(DrugCase(), notDrugs, Drugs(line))));
    }

    // ---------------------------------------------------------------------
    // D7: past three entries, the two reported first and X
    // ---------------------------------------------------------------------

    /// <summary>The User Manual's DE 20 to 22 example: crack, marijuana, morphine and Valium.</summary>
    private static NibrsPropertyEntry[] FourDrugSeizure() =>
    [
        Drugs(Line("A", 1.5m, "KG")),
        Drugs(Line("E", 2.125m, "LB")),
        Drugs(Line("F", 2.0m, "FO"), Line("P", 500m, "DU")),
    ];

    [Fact]
    public void D7_the_user_manuals_four_drug_seizure_reports_the_incidents_choice_and_x()
    {
        var incident = DrugCase();
        incident.SetNibrsDrugPriority(["A", "E"], Context);

        var drugs = Assert.Single(Build(incident, NibrsDrugPriorities.Texas, FourDrugSeizure())).Drugs;

        Assert.Equal("A 1.500 KG | E 2.125 LB | X - -", Show(drugs));
    }

    [Theory]
    [InlineData("TX", "A E P F")] // DPS lists fentanyl under P, so Texas ranks it third
    [InlineData("OK", "A E F P")]
    public void D7_the_entries_after_the_two_follow_the_agencys_order(string state, string expected)
    {
        // Texas Segment 8 carries the entries after the first two, picked in this order and written in code order (D19, PR 5).
        var priority = NibrsDrugPriorities.Effective(["A", "E"], new StateProfile(state).DefaultNibrsDrugPriority);

        var ranked = NibrsPropertyDrugs.Ranked(NibrsPropertyDrugs.Entries(FourDrugSeizure().SelectMany(e => e.DrugLineList)), priority);

        Assert.Equal(expected, string.Join(" ", ranked.Select(e => e.DrugType)));
    }

    [Theory]
    [InlineData("TX", "A 1.500 KG | P 500.000 DU | X - -")]  // D, H, P, A: the two are written in code order
    [InlineData("OK", "A 1.500 KG | F 2.000 FO | X - -")]
    public void D7_without_a_choice_the_agencys_order_decides(string state, string expected)
    {
        var drugs = Assert.Single(Build(DrugCase(), new StateProfile(state).DefaultNibrsDrugPriority, FourDrugSeizure())).Drugs;

        Assert.Equal(expected, Show(drugs));
    }

    [Fact]
    public void D7_one_chosen_drug_type_goes_first_and_the_agencys_order_fills_the_second()
    {
        var incident = DrugCase();
        incident.SetNibrsDrugPriority(["F"], Context);

        var drugs = Assert.Single(Build(incident, NibrsDrugPriorities.National, FourDrugSeizure())).Drugs;

        Assert.Equal("A 1.500 KG | F 2.000 FO | X - -", Show(drugs));
    }

    [Fact]
    public void D6_two_drug_types_in_four_entries_also_report_x()
    {
        // Past three entries X is reported whatever the number of drug types: one drug in weight, capacity and units and
        // another in weight cannot fit three occurrences either (the reading of open question 5, put to DPS with it).
        NibrsPropertyEntry[] entries = [Drugs(Line("A", 1m, "GM"), Line("A", 2m, "ML"), Line("A", 3m, "DU")), Drugs(Line("B", 4m, "GM"))];

        Assert.Equal("A 1.000 GM | A 2.000 ML | X - -", Show(Assert.Single(Build(DrugCase(), NibrsDrugPriorities.National, entries)).Drugs));
    }

    [Fact]
    public void D7_a_chosen_drug_type_with_two_entries_takes_both_places_weight_first()
    {
        // Three drug types in four entries (marijuana in plants and in pounds): three occurrences cannot hold four entries,
        // so X is reported (D6, the owner's decision of 6 December 2026).
        NibrsPropertyEntry[] entries = [Drugs(Line("E", 15m, "NP"), Line("E", 5m, "LB")), Drugs(Line("A", 1m, "GM"), Line("B", 2m, "GM"))];
        var incident = DrugCase();

        Assert.Equal("A 1.000 GM | B 2.000 GM | X - -", Show(Assert.Single(Build(incident, NibrsDrugPriorities.National, entries)).Drugs));

        incident.SetNibrsDrugPriority(["E"], Context);
        Assert.Equal("E 5.000 LB | E 15.000 NP | X - -", Show(Assert.Single(Build(incident, NibrsDrugPriorities.National, entries)).Drugs));
    }

    [Fact]
    public void D7_lab_pending_entries_rank_by_their_drug_type_like_any_other()
    {
        // Two drugs waiting for the lab beside two measured ones: XX entries take their drug type's place, so the agency's
        // order still decides (national: D before A), and a type's measured entry would come before its XX one.
        NibrsPropertyEntry[] entries = [Drugs(Line("A", 1m, "GM"), Line("D", null, "XX")), Drugs(Line("U", null, "XX"), Line("E", 2m, "OZ"))];

        var drugs = Assert.Single(Build(DrugCase(), NibrsDrugPriorities.National, entries)).Drugs;

        Assert.Equal("A 1.000 GM | D 1.000 XX | X - -", Show(drugs));
        Assert.Equal("D A E U", string.Join(" ", NibrsPropertyDrugs.Ranked(NibrsPropertyDrugs.Entries(entries.SelectMany(e => e.DrugLineList)), NibrsDrugPriorities.National).Select(e => e.DrugType)));
    }

    [Fact]
    public void D7_the_same_two_drug_types_reported_first_in_another_order_report_the_same()
    {
        // The order decides which two are reported, not how they are written: the clerk's E then A and A then E, or an
        // agency order that swaps them, project the same, so no accepted report is marked changed for nothing.
        var first = DrugCase();
        first.SetNibrsDrugPriority(["E", "A"], Context);
        var second = DrugCase();
        second.SetNibrsDrugPriority(["A", "E"], Context);

        Assert.Equal(Show(Assert.Single(Build(first, null, FourDrugSeizure())).Drugs), Show(Assert.Single(Build(second, null, FourDrugSeizure())).Drugs));
        Assert.Equal("A 1.500 KG | E 2.125 LB | X - -", Show(Assert.Single(Build(first, null, FourDrugSeizure())).Drugs));

        string[] swapped = ["A", "D", .. NibrsDrugPriorities.National.Where(c => c is not ("A" or "D"))];
        Assert.Equal(
            Show(Assert.Single(Build(DrugCase(), NibrsDrugPriorities.National, FourDrugSeizure())).Drugs),
            Show(Assert.Single(Build(DrugCase(), swapped, FourDrugSeizure())).Drugs));
    }

    [Fact]
    public void D7_a_chosen_drug_type_that_was_not_seized_changes_nothing()
    {
        var incident = DrugCase();
        incident.SetNibrsDrugPriority(["D", "J"], Context);

        var drugs = Assert.Single(Build(incident, NibrsDrugPriorities.National, FourDrugSeizure())).Drugs;

        Assert.Equal("A 1.500 KG | F 2.000 FO | X - -", Show(drugs));
    }

    // ---------------------------------------------------------------------
    // D10: drug types not seized on the None segment
    // ---------------------------------------------------------------------

    [Fact]
    public void D10_a_35a_answered_none_reports_the_drug_types_not_seized_in_code_order()
    {
        var incident = IncidentWith(("35A", "C"));
        incident.SetOffensePropertyLoss(incident.Offenses.Single().Id, "1", ["X", "E", "A"], Context);

        var none = Assert.Single(Build(incident, null));

        Assert.Equal("1", none.LossType);
        Assert.Equal("A - - | E - - | X - -", Show(none.Drugs));
        Assert.Empty(none.Descriptions);
    }

    [Fact]
    public void D10_the_none_segment_of_another_offense_carries_the_35as_drug_types()
    {
        var incident = IncidentWith(("35A", "C"), ("35B", "C"));
        var offenses = incident.Offenses.ToDictionary(o => o.OffenseCode);
        incident.SetOffensePropertyLoss(offenses["35B"].Id, "1", null, Context);
        incident.SetOffensePropertyLoss(offenses["35A"].Id, "1", ["D"], Context);

        Assert.Equal("D - -", Show(Assert.Single(Build(incident, null)).Drugs));
    }

    [Fact]
    public void D10_a_none_answered_on_anything_but_a_35a_carries_no_drug_types()
    {
        var incident = IncidentWith(("35B", "C"), ("35A", "C"));
        incident.SetOffensePropertyLoss(incident.Offenses.Single(o => o.OffenseCode == "35B").Id, "1", null, Context);

        var none = Assert.Single(Build(incident, null, Drugs(Line("E", 1m, "OZ"))), s => s.LossType == "1");

        Assert.Empty(none.Drugs);
    }

    [Fact]
    public void D10_drug_types_stored_beside_an_answer_other_than_none_are_ignored()
    {
        // No command stores them (the save refuses it); the derivation reads them only from a 35A answered None.
        var incident = IncidentWith(("35A", "A"));
        var offense = incident.Offenses.Single();
        incident.SetOffensePropertyLoss(offense.Id, "8", null, Context);
        typeof(IncidentOffense).GetProperty(nameof(IncidentOffense.DrugTypesNotSeized))!
            .SetValue(offense, "E", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, null, null);

        var unknown = Assert.Single(Build(incident, null));

        Assert.Equal("8", unknown.LossType);
        Assert.Empty(unknown.Drugs);
    }

    [Fact]
    public void D10_the_derived_none_of_an_attempted_35a_carries_no_drug_types()
    {
        // The officer has not said what was not seized; 392 asks for it (PR 4).
        var none = Assert.Single(Build(IncidentWith(("35A", "A")), null));

        Assert.Equal("1", none.LossType);
        Assert.Empty(none.Drugs);
    }

    // ---------------------------------------------------------------------
    // The agency's order (setting NibrsDrugPriority)
    // ---------------------------------------------------------------------

    [Fact]
    public void Both_defaults_rank_every_reportable_drug_type_once_and_texas_ranks_p_third()
    {
        Assert.Equal(NibrsDrugPriorities.ReportableCodes.Order(), NibrsDrugPriorities.National.Order());
        Assert.Equal(NibrsDrugPriorities.ReportableCodes.Order(), NibrsDrugPriorities.Texas.Order());
        Assert.Equal("P", NibrsDrugPriorities.Texas[2]);
        Assert.Equal(NibrsDrugPriorities.National.Where(c => c != "P"), NibrsDrugPriorities.Texas.Where(c => c != "P"));
        // A to P and U: every DE 20 code but X.
        Assert.Equal(NibrsCodes.DrugType.Codes.Select(c => c.Code).Where(c => c != "X"), NibrsDrugPriorities.ReportableCodes);
    }

    [Fact]
    public void The_default_follows_the_state_profile()
    {
        Assert.Equal(NibrsDrugPriorities.Texas, StateProfile.Texas.DefaultNibrsDrugPriority);
        Assert.Equal(NibrsDrugPriorities.National, new StateProfile("OK").DefaultNibrsDrugPriority);
        Assert.Equal(NibrsDrugPriorities.National, StateProfile.Unknown.DefaultNibrsDrugPriority);
    }

    [Theory]
    [InlineData("u;e;c;p;o;n;m;l;k;j;i;h;g;f;d;b;a", "U,E,C,P,O,N,M,L,K,J,I,H,G,F,D,B,A")]
    [InlineData(" A B C D E F G H I J K L M N O P U ", "A,B,C,D,E,F,G,H,I,J,K,L,M,N,O,P,U")]
    public void An_order_is_read_in_any_case_and_separator(string value, string canonical)
    {
        Assert.True(NibrsDrugPriorities.TryParse(value, out var order, out var error), error);
        Assert.Equal(canonical, NibrsDrugPriorities.Join(order));
        Assert.Equal(canonical, NibrsDrugPriorities.Canonical(value));
    }

    [Theory]
    [InlineData("", "missing")]
    [InlineData("D,H,A", "missing")]
    [InlineData("A,B,C,D,E,F,G,H,I,J,K,L,M,N,O,P,U,A", "more than once")]
    [InlineData("A,B,C,D,E,F,G,H,I,J,K,L,M,N,O,P,X", "\"X\" is not a drug type")]
    [InlineData("A,B,C,D,E,F,G,H,I,J,K,L,M,N,O,P,U,Q", "\"Q\" is not a drug type")]
    public void An_order_that_does_not_rank_every_drug_type_once_is_refused(string value, string message)
    {
        Assert.False(NibrsDrugPriorities.TryParse(value, out _, out var error));
        Assert.Contains(message, error);
        Assert.Null(NibrsDrugPriorities.Canonical(value));
    }

    [Fact]
    public void An_unset_or_invalid_order_reads_as_the_states_default()
    {
        Assert.Equal(NibrsDrugPriorities.Texas, NibrsDrugPriorities.FromConfigValue(null, StateProfile.Texas));
        Assert.Equal(NibrsDrugPriorities.National, NibrsDrugPriorities.FromConfigValue("D,H", new StateProfile("OK")));
        Assert.Equal("E", NibrsDrugPriorities.FromConfigValue("E,A,B,C,D,F,G,H,I,J,K,L,M,N,O,P,U", StateProfile.Texas)[0]);
    }

    [Fact]
    public void The_incidents_choice_comes_first_then_the_agencys_order_without_it()
    {
        var effective = NibrsDrugPriorities.Effective(["E", "A"], NibrsDrugPriorities.National);

        Assert.Equal(["E", "A", "D", "H", "B"], effective.Take(5));
        Assert.Equal(NibrsDrugPriorities.ReportableCodes.Count, effective.Count);
    }

    [Fact]
    public void The_projection_reads_the_agencys_order_from_the_context_or_the_states_default()
    {
        Assert.Equal(NibrsDrugPriorities.Texas, NibrsCheckContext.ForTests().DrugPriorityList);
        Assert.Equal(NibrsDrugPriorities.National, NibrsCheckContext.ForTests(state: new StateProfile("OK")).DrugPriorityList);
        Assert.Equal(["E"], NibrsCheckContext.ForTests(drugPriority: ["E"]).DrugPriorityList);
    }
}
