using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities;
using static Modules.Records.Domain.Common.Nibrs.Submission.NibrsSegmentLayouts;
using static Modules.Records.Domain.Tests.Nibrs.Submission.SubmissionTestData;

namespace Modules.Records.Domain.Tests.Nibrs.Submission;

/// <summary>
/// Level 3 and Texas Segment 8's drug part in the flat files (roadmap 1.15 PR 7, D25): the User Manual's examples as 1.10N's
/// projection builds them, written and read back; Segment 8 with the family violence indicator, the drug part or both;
/// X in Level 3 with Segment 8's overflow (T-840, T-841); DE 21's twelve digits; and the zero report beside a recovery.
/// </summary>
public sealed class PropertyAndDrugSeizureWriterTests
{
    private const string Recovered = "5";
    private const string Seized = "6";
    private const string Stolen = "7";

    private static int _itemNumber;

    private static NibrsPropertyEntry Entry(string lossType, string code, long? value = null, DateOnly? on = null) =>
        new(Guid.NewGuid(), Interlocked.Increment(ref _itemNumber), lossType, code, code, value, false, on);

    private static NibrsPropertyEntry SeizedDrugs(params NibrsPropertyDrugLine[] lines) =>
        new(Guid.NewGuid(), Interlocked.Increment(ref _itemNumber), Seized, "10", "10", null, false, JuneDate, lines);

    private static Incident IncidentWith(string offenseCode)
    {
        var incident = NibrsTestIncident.Create();
        incident.AddOffense(offenseCode, NibrsTestIncident.Offense(location: "20", activities: offenseCode == "35A" ? ["P"] : null), NibrsTestIncident.Context);
        return incident;
    }

    /// <summary>
    /// The report 1.10N's projection builds for <paramref name="incident"/> and its property (its offenses, Property
    /// Segments and Segment 8's drug part), with the assault's victim and offenders so the incident is complete (075).
    /// </summary>
    private static NibrsIncidentReport Projected(Incident incident, IReadOnlyList<NibrsPropertyEntry> property, DateOnly? date = null, StateProfile? state = null)
    {
        var built = NibrsIncidentReport.Build(incident, NibrsCheckContext.ForTests(date ?? JuneDate, state: state, property: property));
        return Assault(date: date ?? JuneDate) with
        {
            Offenses = built.Offenses,
            Property = built.Property,
            Arrestees = [],
            TexasDrugSeizure = built.TexasDrugSeizure,
        };
    }

    private static IReadOnlyList<NibrsSegmentValues> Level3(IEnumerable<string> lines) =>
        lines.Where(l => l[4] == '3').Select(Property.Layout.Read).ToList();

    private static string? Joined(NibrsSegmentValues values, IEnumerable<NibrsField> fields) =>
        string.Join("|", fields.Select(f => values[f] ?? "-"));

    // ---------------------------------------------------------------------
    // The User Manual's examples, written and read back
    // ---------------------------------------------------------------------

    /// <summary>The User Manual's 14-item burglary (DE 15 and DE 16), as 1.10N's D2 test enters it.</summary>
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
        Entry(Stolen, "09", 25),
        Entry(Stolen, "22"),
    ];

    [Fact]
    public void The_user_manuals_14_item_burglary_is_one_Level_3_between_the_offense_and_the_victim_with_ten_descriptions()
    {
        var report = Projected(IncidentWith("220"), FourteenItemBurglary());

        var lines = Fbi.Lines(NibrsFileEntry.First(report));

        Assert.Equal(["1I", "2I", "3I", "4I", "5I", "5I"], Shape(lines));
        Assert.Equal(307, lines[2].Length);
        var stolen = Assert.Single(Level3(lines));
        Assert.Equal("26-000100", stolen[Header.IncidentNumber]);
        Assert.Equal("I", stolen[Header.ActionType]);
        Assert.Equal("7", stolen[Property.LossType]);
        Assert.Equal(["06", "07", "13", "16", "17", "20", "23", "26", "46", "77"], stolen.Each(Property.Descriptions));
        // DE 16 nine digits, zero-filled, each beside its own code.
        Assert.Equal(
            ["000001500", "000001800", "000000150", "000000400", "000005800", "000000350", "000000250", "000001100", "000010000", "000000100"],
            stolen.Each(Property.Values));
        Assert.Empty(stolen.Each(Property.DatesRecovered));
        Assert.Null(stolen[Property.StolenVehicles]);
        Assert.Null(stolen[Property.RecoveredVehicles]);
        Assert.Empty(stolen.Each(Property.DrugTypes));
        Assert.Equal(new string(' ', 307 - 277), lines[2][277..]);   // 278 to 307 blank
    }

    [Fact]
    public void The_user_manuals_three_cars_two_recovered_on_different_days_are_a_Recovered_and_a_Stolen_Level_3()
    {
        // DE 17's example: three cars stolen on 28 March 2018, one recovered on 1 April and a second on 24 April, reported
        // in April 2018's submission.
        var stolenOn = new DateOnly(2018, 3, 28);
        var report = Projected(IncidentWith("240"),
            [
                Entry(Stolen, "03", 18_000, stolenOn), Entry(Stolen, "03", 22_000, stolenOn), Entry(Stolen, "03", 15_000, stolenOn),
                Entry(Recovered, "03", 17_000, new DateOnly(2018, 4, 24)), Entry(Recovered, "03", 14_000, new DateOnly(2018, 4, 1)),
            ],
            stolenOn);

        var lines = Fbi.Lines(NibrsFileEntry.First(report), FileHeader(year: 2018, month: 4));

        Assert.Equal(["1I", "2I", "3I", "3I", "4I", "5I", "5I"], Shape(lines));
        var level3 = Level3(lines);
        var recovered = level3[0];
        Assert.Equal("5", recovered[Property.LossType]);
        Assert.Equal("03|000031000|20180401", Joined(recovered, [Property.Descriptions[0], Property.Values[0], Property.DatesRecovered[0]]));
        Assert.Null(recovered[Property.Descriptions[1]]);
        Assert.Equal("-|02", Joined(recovered, [Property.StolenVehicles, Property.RecoveredVehicles]));

        var stolen = level3[1];
        Assert.Equal("7", stolen[Property.LossType]);
        Assert.Equal("03|000055000|-", Joined(stolen, [Property.Descriptions[0], Property.Values[0], Property.DatesRecovered[0]]));
        Assert.Equal("03|-", Joined(stolen, [Property.StolenVehicles, Property.RecoveredVehicles]));
    }

    /// <summary>The User Manual's DE 20 to 22 example: crack, marijuana, morphine and Valium, as 1.10N's D7 test enters it.</summary>
    private static NibrsPropertyEntry[] FourDrugSeizure() =>
    [
        SeizedDrugs(new NibrsPropertyDrugLine("A", 1.5m, "KG")),
        SeizedDrugs(new NibrsPropertyDrugLine("E", 2.125m, "LB")),
        SeizedDrugs(new("F", 2.0m, "FO"), new("P", 500m, "DU")),
    ];

    private static NibrsIncidentReport FourDrugCase(StateProfile? state = null)
    {
        var incident = IncidentWith("35A");
        incident.SetNibrsDrugPriority(["A", "E"], NibrsTestIncident.Context);
        return Projected(incident, FourDrugSeizure(), state: state);
    }

    [Fact]
    public void The_user_manuals_four_drug_seizure_in_Texas_writes_X_in_Level_3_and_the_other_two_in_Segment_8()
    {
        var report = FourDrugCase();

        var lines = Texas.Lines(NibrsFileEntry.First(report));

        Assert.Equal(["1I", "2I", "3I", "4I", "5I", "5I", "8I"], Shape(lines));
        var seized = Assert.Single(Level3(lines));
        Assert.Equal("6", seized[Property.LossType]);
        Assert.Equal(["10"], seized.Each(Property.Descriptions));
        Assert.Null(seized[Property.Values[0]]);   // DE 16 blank for seized drugs
        Assert.Equal(["A", "E", "X"], seized.Each(Property.DrugTypes));
        Assert.Equal(["000000001500", "000000002125"], seized.Each(Property.DrugQuantities));
        Assert.Equal(["KG", "LB"], seized.Each(Property.DrugMeasurements));
        Assert.Null(seized[Property.DrugQuantities[2]]);   // X with its quantity and measurement blank (363)

        var segment8 = TexasSegment8.Layout.Read(lines[^1]);
        Assert.Equal(318, lines[^1].Length);
        Assert.Null(segment8[TexasSegment8.FamilyViolence]);   // T2 blank on a Segment 8 sent only for the drug part
        Assert.Equal("20260615", segment8[TexasSegment8.IncidentDate]);
        Assert.Equal(["F", "P"], segment8.Each(TexasSegment8.DrugTypes));
        Assert.Equal(["000000002", "000000500"], segment8.Each(TexasSegment8.DrugQuantities));
        Assert.Equal(["000", "000"], segment8.Each(TexasSegment8.DrugQuantityFractions));
        Assert.Equal(["FO", "DU"], segment8.Each(TexasSegment8.DrugMeasurements));
        Assert.Null(segment8[TexasSegment8.MarijuanaFieldType]);
        Assert.Empty(segment8.Each(TexasSegment8.Labs));
        Assert.Empty(segment8.Each(TexasSegment8.PrecursorQuantities));
        Assert.Equal(new string(' ', 318 - 76), lines[^1][76..]);   // drug #6 onwards blank
    }

    [Fact]
    public void Six_seized_drug_types_write_four_overflow_entries_in_code_order_with_their_converted_quantities()
    {
        // Texas's order ranks D and A first of these, so Segment 3 reports A and D beside X and Segment 8 the other four in
        // code order, each quantity as D6 sums it: B's kilogram and grams in kilograms, E's pound and ounces in pounds.
        var incident = IncidentWith("35A");
        var report = Projected(incident,
        [
            SeizedDrugs(new NibrsPropertyDrugLine("F", 2m, "FO")),
            SeizedDrugs(new("B", 1m, "KG"), new("B", 500m, "GM")),
            SeizedDrugs(new NibrsPropertyDrugLine("D", 3m, "GM")),
            SeizedDrugs(new("E", 0.5m, "LB"), new("E", 4m, "OZ")),
            SeizedDrugs(new NibrsPropertyDrugLine("C", 2.25m, "OZ")),
            SeizedDrugs(new NibrsPropertyDrugLine("A", 1.5m, "KG")),
        ]);

        var lines = Texas.Lines(NibrsFileEntry.First(report));

        Assert.Equal(["A", "D", "X"], Assert.Single(Level3(lines)).Each(Property.DrugTypes));
        var segment8 = TexasSegment8.Layout.Read(lines[^1]);
        Assert.Equal(["B", "C", "E", "F"], segment8.Each(TexasSegment8.DrugTypes));
        Assert.Equal(["000000001", "000000002", "000000000", "000000002"], segment8.Each(TexasSegment8.DrugQuantities));
        Assert.Equal(["500", "250", "750", "000"], segment8.Each(TexasSegment8.DrugQuantityFractions));
        Assert.Equal(["KG", "OZ", "LB", "FO"], segment8.Each(TexasSegment8.DrugMeasurements));
        Assert.Equal("B000000001500KGC000000002250OZE000000000750LBF000000002000FO", lines[^1][46..106]);
    }

    [Fact]
    public void Outside_Texas_the_four_drug_seizure_is_Level_3_with_X_and_no_Segment_8()
    {
        var report = FourDrugCase(StateProfile.FromConfigValue("OK"));
        Assert.Null(report.TexasDrugSeizure);

        var lines = Fbi.Lines(NibrsFileEntry.First(report));

        Assert.Equal(["1I", "2I", "3I", "4I", "5I", "5I"], Shape(lines));
        Assert.Equal(["A", "E", "X"], Assert.Single(Level3(lines)).Each(Property.DrugTypes));
    }

    /// <summary>A completed 35A answered None (1.10N D10), listing <paramref name="notSeized"/> as the drug types not seized.</summary>
    private static Incident DrugsNotSeized(params string[] notSeized)
    {
        var incident = IncidentWith("35A");
        incident.SetOffensePropertyLoss(incident.Offenses.Single().Id, "1", notSeized, NibrsTestIncident.Context);
        return incident;
    }

    [Fact]
    public void A_35A_answered_None_writes_its_drug_types_not_seized_with_no_quantity_or_measurement()
    {
        var report = Projected(DrugsNotSeized("A", "E", "F"), []);

        var none = Assert.Single(Level3(Texas.Lines(NibrsFileEntry.First(report))));

        Assert.Equal("1", none[Property.LossType]);
        Assert.Empty(none.Each(Property.Descriptions));
        Assert.Equal(["A", "E", "F"], none.Each(Property.DrugTypes));
        Assert.Empty(none.Each(Property.DrugQuantities));
        Assert.Empty(none.Each(Property.DrugMeasurements));
    }

    [Fact]
    public void X_among_the_drug_types_not_seized_is_held_by_the_Texas_file_T_841_and_written_by_the_FBI_file()
    {
        // The projection puts X on the None segment, and Segment 8's overflow (seized drugs with quantities) has nothing to
        // go with it: the Texas file holds the report, as the check's T-841 says on the record.
        var texas = Projected(DrugsNotSeized("A", "E", "X"), []);
        Assert.Null(texas.TexasDrugSeizure);
        Assert.Contains(Texas.Refusals(NibrsFileEntry.First(texas)), r => r.Rule == "T-841");

        var elsewhere = Projected(DrugsNotSeized("A", "E", "X"), [], state: StateProfile.FromConfigValue("OK"));
        Assert.Equal(["A", "E", "X"], Assert.Single(Level3(Fbi.Lines(NibrsFileEntry.First(elsewhere)))).Each(Property.DrugTypes));
    }

    // ---------------------------------------------------------------------
    // Segment 8: the family violence indicator, the drug part, or both
    // ---------------------------------------------------------------------

    /// <summary>Fields and gardens, a P2P lab and two precursors, as 1.10N's tests enter them (in DPS's T9 order).</summary>
    private static readonly TexasDrugSeizureSegment Greenhouses = new(
        [], 4, 2, [null, null, 5, null, null, null], [new TexasPrecursorChemical(500, "GM"), new TexasPrecursorChemical(12, "LB")]);

    [Fact]
    public void Segment_8_with_family_violence_only_leaves_the_drug_part_blank()
    {
        var lines = Texas.Lines(NibrsFileEntry.First(TexasAssault() with { TexasSexualAssault = [] }));

        Assert.Equal("8I", Assert.Single(Shape(lines), s => s[0] == '8'));
        Assert.Equal("Y", TexasSegment8.Layout.Read(lines[^1])[TexasSegment8.FamilyViolence]);
        Assert.Equal(new string(' ', 318 - 46), lines[^1][46..]);
    }

    [Fact]
    public void Segment_8_with_the_drug_part_only_writes_T2_blank_and_every_drug_seizure_field()
    {
        var lines = Texas.Lines(NibrsFileEntry.First(Assault() with { TexasDrugSeizure = Greenhouses }));

        Assert.Equal(["1I", "2I", "4I", "5I", "5I", "6I", "8I"], Shape(lines));
        var segment8 = TexasSegment8.Layout.Read(lines[^1]);
        Assert.Null(segment8[TexasSegment8.FamilyViolence]);
        Assert.Empty(segment8.Each(TexasSegment8.DrugTypes));
        Assert.Equal("4|2", Joined(segment8, [TexasSegment8.MarijuanaFieldType, TexasSegment8.MarijuanaFieldCount]));
        Assert.Equal("-|-|5|-|-|-", Joined(segment8, TexasSegment8.Labs));
        Assert.Equal("5", lines[^1][260..261]);   // the P2P lab count at space 261
        Assert.Equal(["0000500", "0000012"], segment8.Each(TexasSegment8.PrecursorQuantities));
        Assert.Equal(["GM", "LB"], segment8.Each(TexasSegment8.PrecursorMeasurements));
        Assert.Equal("0000500GM0000012LB", lines[^1][264..282]);
    }

    [Fact]
    public void Segment_8_with_both_parts_is_one_line_with_T2_and_the_drug_part()
    {
        var report = FourDrugCase() with { TexasFamilyViolence = new TexasFamilyViolenceSegment("N") };
        report = report with { TexasDrugSeizure = report.TexasDrugSeizure! with { MarijuanaFieldType = 1, MarijuanaFieldCount = 3 } };

        var lines = Texas.Lines(NibrsFileEntry.First(report));

        // T-810: one Segment 8 for the incident, never one per part.
        var segment8 = TexasSegment8.Layout.Read(Assert.Single(lines, l => l[4] == '8'));
        Assert.Equal("N", segment8[TexasSegment8.FamilyViolence]);
        Assert.Equal(["F", "P"], segment8.Each(TexasSegment8.DrugTypes));
        Assert.Equal("1|3", Joined(segment8, [TexasSegment8.MarijuanaFieldType, TexasSegment8.MarijuanaFieldCount]));
    }

    [Fact]
    public void A_replacement_writes_Segment_8_drug_part_included_again_after_its_I()
    {
        // D12: the Level 1 delete takes the incident's Segments 8 and 9 with it, so the replacement writes them again.
        var lines = Texas.Lines(NibrsFileEntry.Replacement(AcceptedIncident(date: JuneDate), FourDrugCase()));

        Assert.Equal(["1D", "1I", "2I", "3I", "4I", "5I", "5I", "8I"], Shape(lines));
        Assert.Equal(["F", "P"], TexasSegment8.Layout.Read(lines[^1]).Each(TexasSegment8.DrugTypes));
    }

    [Fact]
    public void The_FBI_file_refuses_a_report_with_a_drug_seizure_part()
    {
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(FourDrugCase())), r => r.Reason.Contains("Texas DPS Segments 8 or 9", StringComparison.Ordinal));
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(Assault() with { TexasDrugSeizure = Greenhouses })), r => r.Reason.Contains("Texas DPS Segments 8 or 9", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------------
    // X in Level 3 and Segment 8's overflow (T-840, T-841)
    // ---------------------------------------------------------------------

    private static NibrsPropertySegment SeizedSegment(params NibrsDrugEntry[] drugs) =>
        new(Seized, [new NibrsPropertyDescription("10", null, null)], null, null, drugs);

    [Fact]
    public void X_in_Level_3_without_Segment_8_s_overflow_is_refused_T_841()
    {
        var report = Assault() with
        {
            Property = [SeizedSegment(new("A", 1.5m, "KG"), new("E", 2m, "LB"), new("X", null, null))],
            TexasDrugSeizure = Greenhouses,
        };

        Assert.Contains(Texas.Refusals(NibrsFileEntry.First(report)), r => r.Rule == "T-841");
        Assert.Contains(Texas.Refusals(NibrsFileEntry.First(report with { TexasDrugSeizure = null })), r => r.Rule == "T-841");
    }

    [Fact]
    public void Segment_8_s_overflow_without_X_in_Level_3_is_refused_T_840()
    {
        var report = Assault() with
        {
            Property = [SeizedSegment(new("A", 1.5m, "KG"), new("E", 2m, "LB"))],
            TexasDrugSeizure = Greenhouses with { Drugs = [new NibrsDrugEntry("F", 2m, "FO")] },
        };

        Assert.Contains(Texas.Refusals(NibrsFileEntry.First(report)), r => r.Rule == "T-840");
        Assert.Contains(Texas.Refusals(NibrsFileEntry.First(report with { Property = [] })), r => r.Rule == "T-840");
    }

    [Fact]
    public void The_FBI_file_writes_X_with_no_overflow_as_its_own_code()
    {
        var report = Assault() with { Property = [SeizedSegment(new("A", 1.5m, "KG"), new("E", 2m, "LB"), new("X", null, null))] };

        var seized = Assert.Single(Level3(Fbi.Lines(NibrsFileEntry.First(report))));

        Assert.Equal(["A", "E", "X"], seized.Each(Property.DrugTypes));
    }

    // ---------------------------------------------------------------------
    // DE 21 and the Segment 8 quantity: nine digits and three of thousandths
    // ---------------------------------------------------------------------

    [Theory]
    [InlineData("1", "000000001000")]               // 1 = None, sent to the lab (XX, 384 and T-884)
    [InlineData("0.001", "000000000001")]
    [InlineData("2.125", "000000002125")]
    [InlineData("12345.6", "000012345600")]
    [InlineData("999999999.999", "999999999999")]
    public void DE_21_is_whole_units_then_thousandths(string quantity, string expected)
    {
        var value = decimal.Parse(quantity, System.Globalization.CultureInfo.InvariantCulture);
        var report = Assault() with { Property = [SeizedSegment(new NibrsDrugEntry("E", value, "XX"))] };

        var seized = Assert.Single(Level3(Fbi.Lines(NibrsFileEntry.First(report))));

        Assert.Equal(expected, seized[Property.DrugQuantities[0]]);
    }

    [Fact]
    public void Segment_8_splits_the_same_twelve_digits_into_quantity_and_fraction()
    {
        var report = Assault() with
        {
            Property = [SeizedSegment(new("A", 1.5m, "KG"), new("B", 2m, "GM"), new("X", null, null))],
            TexasDrugSeizure = Greenhouses with { Drugs = [new("E", 1m, "XX"), new("P", 12345.678m, "DU")] },
        };

        var segment8 = TexasSegment8.Layout.Read(Texas.Lines(NibrsFileEntry.First(report))[^1]);

        Assert.Equal(["000000001", "000012345"], segment8.Each(TexasSegment8.DrugQuantities));
        Assert.Equal(["000", "678"], segment8.Each(TexasSegment8.DrugQuantityFractions));
        Assert.Equal(["XX", "DU"], segment8.Each(TexasSegment8.DrugMeasurements));
    }

    [Theory]
    [InlineData("0.0005")]          // more than three decimals: refused, never rounded
    [InlineData("-1")]
    [InlineData("1000000000")]      // ten whole digits
    public void A_quantity_the_twelve_digits_cannot_hold_exactly_is_refused(string quantity)
    {
        var value = decimal.Parse(quantity, System.Globalization.CultureInfo.InvariantCulture);

        Assert.NotEmpty(Fbi.Refusals(NibrsFileEntry.First(Assault() with { Property = [SeizedSegment(new NibrsDrugEntry("E", value, "GM"))] })));

        var overflow = Assault() with
        {
            Property = [SeizedSegment(new("A", 1.5m, "KG"), new("B", 2m, "GM"), new("X", null, null))],
            TexasDrugSeizure = Greenhouses with { Drugs = [new("E", value, "GM")] },
        };
        Assert.NotEmpty(Texas.Refusals(NibrsFileEntry.First(overflow)));
    }

    // ---------------------------------------------------------------------
    // What a segment can't hold, and the dates
    // ---------------------------------------------------------------------

    [Fact]
    public void More_descriptions_drugs_overflow_entries_or_precursors_than_a_segment_holds_are_refused()
    {
        var eleven = Enumerable.Range(1, 11).Select(i => new NibrsPropertyDescription(i.ToString("00", System.Globalization.CultureInfo.InvariantCulture), 10, null)).ToList();
        Assert.NotEmpty(Fbi.Refusals(NibrsFileEntry.First(Assault() with { Property = [new NibrsPropertySegment(Stolen, eleven, null, null, [])] })));
        Assert.NotEmpty(Fbi.Refusals(NibrsFileEntry.First(Assault() with
        {
            Property = [SeizedSegment(new("A", 1m, "KG"), new("B", 1m, "KG"), new("C", 1m, "KG"), new("D", 1m, "KG"))],
        })));

        var fifteen = "ABCDEFGHIJKLMNO".Select(c => new NibrsDrugEntry(c.ToString(), 1m, "GM")).ToList();
        var x = SeizedSegment(new("A", 1m, "KG"), new("B", 1m, "KG"), new("X", null, null));
        Assert.NotEmpty(Texas.Refusals(NibrsFileEntry.First(Assault() with { Property = [x], TexasDrugSeizure = Greenhouses with { Drugs = fifteen } })));
        var sevenPrecursors = Enumerable.Range(1, 7).Select(i => new TexasPrecursorChemical(i, "GM")).ToList();
        Assert.NotEmpty(Texas.Refusals(NibrsFileEntry.First(Assault() with { TexasDrugSeizure = Greenhouses with { Precursors = sevenPrecursors } })));
    }

    [Fact]
    public void A_negative_value_or_vehicle_count_is_refused()
    {
        var negativeValue = new NibrsPropertySegment(Stolen, [new NibrsPropertyDescription("13", -1, null)], null, null, []);
        var negativeCount = new NibrsPropertySegment(Stolen, [new NibrsPropertyDescription("03", 5_000, null)], -1, null, []);

        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(Assault() with { Property = [negativeValue] })), r => r.Reason.Contains("Value of Property (DE 16) #1 is negative", StringComparison.Ordinal));
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(Assault() with { Property = [negativeCount] })), r => r.Reason.Contains("(DE 18) is negative", StringComparison.Ordinal));
    }

    [Fact]
    public void Fourteen_overflow_entries_fill_Segment_8_to_drug_17()
    {
        var fourteen = "CDEFGHIJKLMNOP".Select(c => new NibrsDrugEntry(c.ToString(), 1m, "GM")).ToList();
        var x = SeizedSegment(new("A", 1m, "KG"), new("B", 1m, "KG"), new("X", null, null));

        var line = Texas.Lines(NibrsFileEntry.First(Assault() with { Property = [x], TexasDrugSeizure = Greenhouses with { Drugs = fourteen } }))[^1];

        var segment8 = TexasSegment8.Layout.Read(line);
        Assert.Equal(fourteen.Select(d => d.DrugType), segment8.Each(TexasSegment8.DrugTypes));
        Assert.Equal("P000000001000GM", line[241..256]);   // drug #17 at spaces 242 to 256
    }

    [Fact]
    public void A_recovery_dated_after_the_submission_month_is_refused_305()
    {
        static NibrsIncidentReport RecoveredOn(DateOnly on) =>
            Assault() with { Property = [new NibrsPropertySegment(Recovered, [new NibrsPropertyDescription("03", 14_000, on)], null, 1, [])] };

        // June's file: the last day of June is written, the first of July is refused; July's file takes it.
        Assert.Equal("20260630", Assert.Single(Level3(Fbi.Lines(NibrsFileEntry.First(RecoveredOn(new DateOnly(2026, 6, 30))))))[Property.DatesRecovered[0]]);
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(RecoveredOn(new DateOnly(2026, 7, 1)))), r => r.Rule == "305");
        Assert.Single(Level3(Fbi.Lines(NibrsFileEntry.First(RecoveredOn(new DateOnly(2026, 7, 1))), FileHeader(month: 7))));
    }

    // ---------------------------------------------------------------------
    // The zero report (D20)
    // ---------------------------------------------------------------------

    [Fact]
    public void The_zero_report_is_refused_beside_property_recovered_in_its_month_whatever_the_incident_date()
    {
        var recovery = new NibrsPropertySegment(Recovered, [new NibrsPropertyDescription("03", 14_000, new DateOnly(2026, 6, 2))], null, 1, []);
        var mayIncident = Assault(date: MayDate) with { Property = [recovery], Arrestees = [] };

        var file = Fbi.WriteFile(FileHeader(), [NibrsFileEntry.First(mayIncident)], zeroReport: true, fileNumber: 1);

        Assert.True(file.Items[0].IsWritten);
        Assert.False(file.ZeroReport!.IsWritten);
        Assert.Contains(file.ZeroReport.Result.Refusals, r => r.Reason.Contains("recovered", StringComparison.Ordinal));
        Assert.DoesNotContain(file.Lines, l => l[4] == '0');

        // A recovery in May leaves June empty: the zero report is written.
        var mayRecovery = mayIncident with { Property = [recovery with { Descriptions = [recovery.Descriptions[0] with { DateRecovered = MayDate }] }] };
        Assert.True(Fbi.WriteFile(FileHeader(), [NibrsFileEntry.First(mayRecovery)], zeroReport: true, fileNumber: 1).ZeroReport!.IsWritten);
    }
}
