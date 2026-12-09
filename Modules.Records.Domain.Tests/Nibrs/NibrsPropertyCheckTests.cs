using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using static Modules.Records.Domain.Tests.Nibrs.NibrsTestIncident;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>
/// The Property Segment's FBI errors and warnings of roadmap 1.10N PRs 4a and 4b, its RMS checks of PR 4c (specification
/// "The rules (PR 4)") and the Texas DPS drug seizure edits of PR 5b ("Texas Segment 8: drug seizure"): one test or more per
/// rule number, named after it, each with a case the check accepts and one it flags. Only the property findings are read:
/// the incidents carry no victim or offender, whose rules have their own tests.
/// </summary>
public sealed class NibrsPropertyCheckTests
{
    private const string Recovered = "5";
    private const string Seized = "6";
    private const string Stolen = "7";
    private const string Damaged = "4";

    private static int _itemNumber;

    private static NibrsPropertyEntry Entry(string lossType, string code, long? value = null, bool unknown = false,
        DateOnly? on = null, IReadOnlyList<NibrsPropertyDrugLine>? drugs = null) =>
        new(Guid.NewGuid(), Interlocked.Increment(ref _itemNumber), lossType, code, code, value, unknown, on, drugs);

    private static readonly IReadOnlyList<NibrsPropertyDrugLine> Marijuana = [new("E", 28.5m, "GM")];

    private static (Incident Incident, List<IncidentOffense> Offenses) IncidentWith(params (string Code, string? AttemptedCompleted)[] offenses)
    {
        var incident = Create();
        var added = offenses.Select(o => incident.AddOffense(o.Code, Offense(attemptedCompleted: o.AttemptedCompleted), Context)).ToList();
        return (incident, added);
    }

    /// <summary>
    /// The check's property findings, with today 26 November 2026 (<see cref="NibrsCheckContext.ForTests"/>), for an agency in
    /// Oklahoma (<see cref="NibrsTestIncident.CheckContext"/>) unless <paramref name="state"/> says otherwise.
    /// </summary>
    private static List<NibrsFinding> PropertyFindings(Incident incident, NibrsPropertyEntry[] entries,
        IReadOnlyList<NibrsLocalPropertyEntry>? local = null, DateOnly? incidentDate = null, bool isReportDate = false,
        StateProfile? state = null, int linkedRecordProperty = 0) =>
        Check(incident, NibrsCheckContext.ForTests(state: state ?? CheckContext.State, ori: CheckContext.Ori,
                reportsCargoTheft: false, property: entries, localProperty: local, incidentDate: incidentDate, isReportDate: isReportDate)
                with { LinkedRecordPropertyCount = linkedRecordProperty })
            .Where(f => f.Segment == NibrsIncidentCheck.PropertySegment)
            .ToList();

    private static NibrsFinding Only(List<NibrsFinding> findings, string number)
    {
        Assert.True(findings.Count == 1 && findings[0].ErrorNumber == number,
            $"Expected only {number}, got: {string.Join("; ", findings.Select(f => $"{f.ErrorNumber} {f.ItemLabel}: {f.Message}"))}");
        return findings[0];
    }

    private static void None(List<NibrsFinding> findings) =>
        Assert.True(findings.Count == 0, $"Expected none, got: {string.Join("; ", findings.Select(f => $"{f.ErrorNumber} {f.ItemLabel}: {f.Message}"))}");

    [Fact]
    public void No_property_rule_runs_before_the_loader_sets_the_property()
    {
        var (incident, _) = IncidentWith(("220", "C"));

        Assert.DoesNotContain(Check(incident), f => f.Segment == NibrsIncidentCheck.PropertySegment);
    }

    /// <summary>The FBI errors built so far (PRs 4a and 4b), each with tests named <c>Error{number}_</c>.</summary>
    private static readonly string[] Errors =
        ["072", "073", "074", "076", "077", "078", "081", "084", "301", "305", "306", "351", "356", "358", "382", "387", "390", "392"];

    /// <summary>The FBI warnings (PR 4b), each with tests named <c>Warning{number}_</c>.</summary>
    private static readonly string[] Warnings =
        ["1302", "1304", "1305", "1306", "1308", "1310", "1312", "1314", "1316", "1317", "1318", "1342", "1343"];

    /// <summary>The RMS checks (PR 4c) with their severity (the specification's table), each with tests named <c>Rms{number}_</c>.</summary>
    private static readonly (string Number, NibrsFindingSeverity Severity)[] RmsChecks =
    [
        ("RMS-012", NibrsFindingSeverity.Warning), ("RMS-013", NibrsFindingSeverity.Warning), ("RMS-014", NibrsFindingSeverity.Warning),
        ("RMS-015", NibrsFindingSeverity.Warning), ("RMS-016", NibrsFindingSeverity.Error), ("RMS-017", NibrsFindingSeverity.Error),
        ("RMS-018", NibrsFindingSeverity.Warning), ("RMS-019", NibrsFindingSeverity.Warning), ("RMS-020", NibrsFindingSeverity.Warning),
    ];

    /// <summary>The Texas DPS drug seizure edits (PR 5b), all errors, each with tests named <c>TexasT{number}_</c>.</summary>
    private static readonly string[] TexasEdits = ["T-825", "T-841", "T-842", "T-843"];

    [Fact]
    public void Every_property_rule_is_in_the_rule_table_with_its_source_and_severity_and_no_other_is()
    {
        var rules = Errors.Select(n => (n, NibrsFindingSeverity.Error, NibrsRuleSource.Fbi))
            .Concat(Warnings.Select(n => (n, NibrsFindingSeverity.Warning, NibrsRuleSource.Fbi)))
            .Concat(RmsChecks.Select(r => (r.Number, r.Severity, NibrsRuleSource.Rms)))
            .Concat(TexasEdits.Select(n => (n, NibrsFindingSeverity.Error, NibrsRuleSource.TexasDps)))
            .ToList();
        foreach (var (number, severity, source) in rules)
        {
            var rule = NibrsRules.Get(number);
            Assert.Equal((severity, source, NibrsIncidentCheck.PropertySegment), (rule.Severity, rule.Source, rule.Segment));
        }

        // The table lists no property rule that is not built, and no other.
        Assert.Equal(rules.Select(r => r.Item1).Order(StringComparer.Ordinal),
            NibrsRules.All.Where(r => r.Segment == NibrsIncidentCheck.PropertySegment).Select(r => r.Number).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_property_rule_has_tests_named_after_its_number()
    {
        var names = typeof(NibrsPropertyCheckTests).GetMethods().Select(m => m.Name).ToList();
        var untested = Errors.Select(n => $"Error{n}_").Concat(Warnings.Select(n => $"Warning{n}_"))
            .Concat(RmsChecks.Select(r => $"Rms{r.Number["RMS-".Length..]}_"))
            .Concat(TexasEdits.Select(n => $"TexasT{n["T-".Length..]}_"))
            .Where(prefix => !names.Any(name => name.StartsWith(prefix, StringComparison.Ordinal)))
            .ToList();

        Assert.Empty(untested);
    }

    // ---------------------------------------------------------------------
    // 072 and 084: recovered against stolen
    // ---------------------------------------------------------------------

    [Fact]
    public void Error072_recovered_property_must_also_be_reported_stolen()
    {
        var (burglary, _) = IncidentWith(("220", "C"));
        var laptop = Entry(Stolen, "07", 500);
        var gun = Entry(Recovered, "13", 100, on: new DateOnly(2026, 6, 20));

        var finding = Only(PropertyFindings(burglary, [laptop, gun]), "072");
        Assert.Equal(gun.InvolvementId, finding.ItemId);
        Assert.Equal($"Recovered, 13 Firearms: item {gun.ItemNumber}", finding.ItemLabel);
        Assert.Contains("another of the agency's incidents", finding.Message);

        None(PropertyFindings(burglary, [laptop, Entry(Recovered, "07", 300, on: new DateOnly(2026, 6, 20))]));
    }

    [Fact]
    public void Error072_does_not_apply_with_280_on_the_incident_or_to_parts_recovered_after_a_stolen_vehicle()
    {
        var (stolenProperty, _) = IncidentWith(("280", "C"));
        None(PropertyFindings(stolenProperty, [Entry(Recovered, "13", 100, on: new DateOnly(2026, 6, 20))]));

        var (vehicleTheft, _) = IncidentWith(("240", "C"));
        None(PropertyFindings(vehicleTheft, [Entry(Stolen, "03", 10_000), Entry(Recovered, "38", 200, on: new DateOnly(2026, 6, 20))]));
    }

    [Fact]
    public void Error072_does_not_apply_with_250_on_the_incident()
    {
        var (forgery, _) = IncidentWith(("250", "C"));

        None(PropertyFindings(forgery, [Entry(Recovered, "13", 100, on: new DateOnly(2026, 6, 20))]));
    }

    [Fact]
    public void Error084_does_not_apply_with_280_on_the_incident()
    {
        var (incident, _) = IncidentWith(("220", "C"), ("280", "C"));

        None(PropertyFindings(incident, [Entry(Stolen, "07", 100), Entry(Recovered, "07", 500, on: new DateOnly(2026, 6, 20))]));
    }

    [Fact]
    public void Error084_waits_for_a_stolen_vehicles_value_which_301_asks_for()
    {
        var (vehicleTheft, _) = IncidentWith(("240", "C"));

        Only(PropertyFindings(vehicleTheft, [Entry(Stolen, "03"), Entry(Recovered, "38", 100, on: new DateOnly(2026, 6, 20))]), "301");
    }

    [Fact]
    public void Error084_recovered_value_cannot_exceed_the_stolen_value()
    {
        var (burglary, _) = IncidentWith(("220", "C"));
        var stolen = Entry(Stolen, "07", 500);
        var recovered = Entry(Recovered, "07", 800, on: new DateOnly(2026, 6, 20));

        var finding = Only(PropertyFindings(burglary, [stolen, recovered]), "084");
        Assert.Equal(recovered.InvolvementId, finding.ItemId);
        Assert.Contains("$800", finding.Message);
        Assert.Contains("$500", finding.Message);

        None(PropertyFindings(burglary, [stolen, Entry(Recovered, "07", 500, on: new DateOnly(2026, 6, 20))]));
    }

    [Fact]
    public void Error084_parts_recovered_after_a_stolen_vehicle_are_held_to_the_stolen_vehicles_value()
    {
        var (vehicleTheft, _) = IncidentWith(("240", "C"));
        var car = Entry(Stolen, "03", 1_000);

        var finding = Only(PropertyFindings(vehicleTheft, [car, Entry(Recovered, "38", 1_500, on: new DateOnly(2026, 6, 20))]), "084");
        Assert.Contains("$1,500, more than the $1,000 reported stolen as vehicles", finding.Message);

        None(PropertyFindings(vehicleTheft, [car, Entry(Recovered, "38", 900, on: new DateOnly(2026, 6, 20))]));

        // With parts stolen too, the recovered parts are held to them, as for any other code.
        Assert.Contains("under the same description", Only(PropertyFindings(vehicleTheft,
            [Entry(Stolen, "03", 10_000), Entry(Stolen, "38", 300), Entry(Recovered, "38", 2_000, on: new DateOnly(2026, 6, 20))]), "084").Message);
    }

    // ---------------------------------------------------------------------
    // 073: vehicles
    // ---------------------------------------------------------------------

    [Fact]
    public void Error073_recovered_vehicles_cannot_outnumber_the_stolen_ones()
    {
        var (vehicleTheft, _) = IncidentWith(("240", "C"));
        var car = Entry(Stolen, "03", 20_000);
        var first = Entry(Recovered, "03", 5_000, on: new DateOnly(2026, 6, 20));
        var second = Entry(Recovered, "03", 5_000, on: new DateOnly(2026, 6, 21));

        var finding = Only(PropertyFindings(vehicleTheft, [car, first, second]), "073");
        Assert.Equal(first.InvolvementId, finding.ItemId);
        Assert.StartsWith("2 vehicles are reported recovered but 1 stolen", finding.Message);

        None(PropertyFindings(vehicleTheft, [car, Entry(Stolen, "03", 15_000), first]));
    }

    // ---------------------------------------------------------------------
    // 074, 076 and 077: whether the incident takes a Property Segment
    // ---------------------------------------------------------------------

    [Fact]
    public void Error074_an_offense_that_involves_property_needs_a_property_segment()
    {
        var (burglary, offenses) = IncidentWith(("220", "C"));
        var evidence = new NibrsLocalPropertyEntry(Guid.NewGuid(), 3, "Evidence");

        var finding = Only(PropertyFindings(burglary, [], [evidence]), "074");
        Assert.Equal(offenses[0].Id, finding.ItemId);
        Assert.Contains("Stolen or Recovered", finding.Message);
        Assert.Contains("answer None or Unknown on the offense", finding.Message);
        Assert.Contains("Item 3 (Evidence) is held in a local role", finding.Message);

        None(PropertyFindings(burglary, [Entry(Stolen, "07", 500)]));
        burglary.SetOffensePropertyLoss(offenses[0].Id, "1", null, Context);
        None(PropertyFindings(burglary, []));

        // An attempt beside an offense whose DE 7 is blank (so no None is derived) is told to answer, not to add property.
        var (mixed, attempted) = IncidentWith(("220", "A"), ("23H", null));
        Assert.Contains("An attempt takes nothing", Assert.Single(PropertyFindings(mixed, []), f => f.ItemId == attempted[0].Id).Message);
    }

    [Fact]
    public void Error076_a_property_segment_needs_an_offense_that_involves_property()
    {
        var (assault, _) = IncidentWith(("13A", "C"));
        var gun = Entry(Seized, "13", 300);

        var finding = Only(PropertyFindings(assault, [gun]), "076");
        Assert.Equal(gun.InvolvementId, finding.ItemId);
        Assert.Equal($"Seized: item {gun.ItemNumber}", finding.ItemLabel);
        Assert.Contains("Evidence role", finding.Message);

        // The value rules still run beside it.
        Assert.Equal(["076", "301"], PropertyFindings(assault, [Entry(Seized, "13")]).Select(f => f.ErrorNumber).Order());

        // With a drug offense beside the assault, the seized gun has an offense that takes it.
        var (withDrugs, _) = IncidentWith(("13A", "C"), ("35A", "C"));
        None(PropertyFindings(withDrugs, [gun]));
    }

    [Fact]
    public void Error077_an_attempt_reports_none_or_unknown_not_property_taken()
    {
        var (attempt, _) = IncidentWith(("220", "A"));
        var laptop = Entry(Stolen, "07", 500);

        var finding = Only(PropertyFindings(attempt, [laptop]), "077");
        Assert.Equal(laptop.InvolvementId, finding.ItemId);

        // Nothing reported: the derived None (D9). A completed property offense beside the attempt takes the property.
        None(PropertyFindings(attempt, []));
        var (withTheft, _) = IncidentWith(("220", "A"), ("23F", "C"));
        None(PropertyFindings(withTheft, [laptop]));
    }

    // ---------------------------------------------------------------------
    // 078 and 081: loss types against offenses
    // ---------------------------------------------------------------------

    [Fact]
    public void Error078_a_completed_offense_needs_a_segment_of_a_loss_type_it_allows()
    {
        var (incident, offenses) = IncidentWith(("35A", "C"), ("23C", "C"));
        var evidence = new NibrsLocalPropertyEntry(Guid.NewGuid(), 4, "Evidence");

        var finding = Only(PropertyFindings(incident, [Entry(Stolen, "07", 500)], [evidence]), "078");
        Assert.Equal(offenses[0].Id, finding.ItemId);
        Assert.Contains("Seized role", finding.Message);
        Assert.Contains("Item 4 (Evidence)", finding.Message);

        None(PropertyFindings(incident, [Entry(Stolen, "07", 500), Entry(Seized, "10", drugs: Marijuana)]));
    }

    [Fact]
    public void Error078_tells_only_drug_and_gambling_offenses_that_seized_items_take_the_seized_role()
    {
        var (incident, _) = IncidentWith(("250", "C"), ("290", "C"));

        Assert.DoesNotContain("Seized role", Only(PropertyFindings(incident, [Entry(Damaged, "07", 500)]), "078").Message);
    }

    [Fact]
    public void Error078_an_unfounded_offense_reads_as_completed()
    {
        // D21: U counts as C for 074, 077, 078 and 081 until the state program says otherwise.
        var (incident, offenses) = IncidentWith(("23F", "U"), ("290", "C"));

        var finding = Only(PropertyFindings(incident, [Entry(Damaged, "07", 500)]), "078");
        Assert.Equal(offenses[0].Id, finding.ItemId);
        Assert.Contains("unfounded", finding.Message);
    }

    /// <summary>
    /// Error 078's eight lists, as the FBI prints them (the skill's <c>data-elements-1-22.md</c>), for the item loss types
    /// (2 to 7); None and Unknown come from the offense's answer. The federal codes are left out.
    /// </summary>
    private static readonly Dictionary<string, string> Error078ItemLossTypes = new()
    {
        ["280"] = "5", ["100"] = "57", ["220"] = "57", ["510"] = "57", ["35A"] = "6", ["35B"] = "6", ["200"] = "2",
        ["250"] = "356", ["290"] = "4", ["120"] = "57", ["210"] = "57", ["23A"] = "57", ["23B"] = "57", ["23C"] = "57",
        ["23D"] = "57", ["23E"] = "57", ["23F"] = "57", ["23G"] = "57", ["23H"] = "57", ["240"] = "57", ["26A"] = "57",
        ["26B"] = "57", ["26C"] = "57", ["26D"] = "57", ["26E"] = "57", ["26F"] = "57", ["26G"] = "57", ["270"] = "57",
        ["39A"] = "6", ["39B"] = "6", ["39C"] = "6", ["39D"] = "6",
    };

    /// <summary>Error 081's second table: the completed offenses each loss type 2 to 7 needs (the federal codes left out).</summary>
    private static readonly Dictionary<string, string[]> Error081Offenses = new()
    {
        ["2"] = ["200"],
        ["3"] = ["250"],
        ["4"] = ["290"],
        ["5"] = ["510", "220", "250", "270", "210", "26A", "26B", "26C", "26D", "26E", "26F", "26G", "100", "23A", "23B", "23C",
                 "23D", "23E", "23F", "23G", "23H", "240", "120", "280"],
        ["6"] = ["250", "35A", "35B", "39A", "39B", "39C", "39D"],
        ["7"] = ["510", "220", "270", "210", "26A", "26B", "26C", "26D", "26E", "26F", "26G", "100", "23A", "23B", "23C", "23D",
                 "23E", "23F", "23G", "23H", "240", "120"],
    };

    [Fact]
    public void Error078_and_Error081_follow_the_fbi_tables_for_every_property_offense_and_loss_type()
    {
        var wrong = new List<string>();
        foreach (var (code, lossTypes) in Error078ItemLossTypes)
        {
            foreach (var lossType in new[] { "2", "3", "4", "5", "6", "7" })
            {
                var (incident, _) = IncidentWith((code, "C"));
                var numbers = PropertyFindings(incident, [Entry(lossType, "07", 100, on: new DateOnly(2026, 6, 20))]).Select(f => f.ErrorNumber).ToList();
                if (numbers.Contains("078") == lossTypes.Contains(lossType, StringComparison.Ordinal))
                    wrong.Add($"078 for {code} with loss type {lossType}");
                if (numbers.Contains("081") == Error081Offenses[lossType].Contains(code))
                    wrong.Add($"081 for {code} with loss type {lossType}");
            }
        }

        Assert.Empty(wrong);
    }

    [Fact]
    public void Error081_a_loss_type_needs_a_completed_offense_that_allows_it()
    {
        var (vandalism, _) = IncidentWith(("290", "C"));
        var damaged = Entry(Damaged, "07", 500);
        var taken = Entry(Stolen, "07", 200);

        var finding = Only(PropertyFindings(vandalism, [damaged, taken]), "081");
        Assert.Equal(taken.InvolvementId, finding.ItemId);
        Assert.Equal($"Stolen: item {taken.ItemNumber}", finding.ItemLabel);

        None(PropertyFindings(vandalism, [damaged]));
    }

    [Fact]
    public void Error081_an_answer_the_offenses_attempted_or_completed_does_not_allow()
    {
        var (theft, offenses) = IncidentWith(("23F", "C"));
        theft.SetOffensePropertyLoss(offenses[0].Id, "1", null, Context);
        var stolen = Entry(Stolen, "07", 500);

        var finding = Only(PropertyFindings(theft, [stolen]), "081");
        Assert.Equal(offenses[0].Id, finding.ItemId);
        Assert.Contains("answered None", finding.Message);

        var (attempt, attempted) = IncidentWith(("23F", "A"));
        attempt.SetOffensePropertyLoss(attempted[0].Id, "1", null, Context);
        None(PropertyFindings(attempt, []));
    }

    [Fact]
    public void Error081_a_blank_attempted_or_completed_is_left_to_201()
    {
        var (theft, _) = IncidentWith(("23F", null));

        None(PropertyFindings(theft, [Entry(Stolen, "07", 500)]));
    }

    // ---------------------------------------------------------------------
    // 301, 356 and 382: values and drugs
    // ---------------------------------------------------------------------

    [Fact]
    public void Error301_a_description_needs_a_value()
    {
        var (burglary, _) = IncidentWith(("220", "C"));
        var laptop = Entry(Stolen, "07");

        var finding = Only(PropertyFindings(burglary, [laptop]), "301");
        Assert.Equal(laptop.InvolvementId, finding.ItemId);

        // Unknown is reported as $1.
        None(PropertyFindings(burglary, [Entry(Stolen, "07", unknown: true)]));
    }

    [Fact]
    public void Error301_seized_drugs_in_a_drug_case_need_their_drug_lines()
    {
        var (drugCase, _) = IncidentWith(("35A", "C"));

        var finding = Only(PropertyFindings(drugCase, [Entry(Seized, "10")]), "301");
        Assert.Contains("drug lines", finding.Message);

        None(PropertyFindings(drugCase, [Entry(Seized, "10", drugs: Marijuana)]));
    }

    [Fact]
    public void Error356_a_recovered_description_with_a_date_needs_a_value()
    {
        var (burglary, _) = IncidentWith(("220", "C"));
        var stolen = Entry(Stolen, "07", 500);

        Only(PropertyFindings(burglary, [stolen, Entry(Recovered, "07", on: new DateOnly(2026, 6, 20))]), "356");

        // With no recovery date, DE 16 alone is missing: 301.
        Only(PropertyFindings(burglary, [stolen, Entry(Recovered, "07")]), "301");
        None(PropertyFindings(burglary, [stolen, Entry(Recovered, "07", 400, on: new DateOnly(2026, 6, 20))]));
    }

    [Fact]
    public void Error382_drugs_need_a_value_without_a_completed_35A()
    {
        var (shoplifting, _) = IncidentWith(("23C", "C"));

        Only(PropertyFindings(shoplifting, [Entry(Stolen, "10")]), "382");

        None(PropertyFindings(shoplifting, [Entry(Stolen, "10", 60)]));

        // The FBI's 382 names 35A whatever its DE 7: beside an attempted 35A the blank value is 301's.
        var (withAttempt, _) = IncidentWith(("23C", "C"), ("35A", "A"));
        Only(PropertyFindings(withAttempt, [Entry(Stolen, "10")]), "301");
        var (drugCase, _) = IncidentWith(("35A", "C"));
        None(PropertyFindings(drugCase, [Entry(Seized, "10", drugs: Marijuana)]));
    }

    // ---------------------------------------------------------------------
    // 305 and 306: dates and drug entries (PR 4b)
    // ---------------------------------------------------------------------

    private static readonly DateOnly IncidentDay = new(2026, 6, 10);

    [Fact]
    public void Error305_a_recovery_date_cannot_be_earlier_than_the_incident_date()
    {
        var (burglary, _) = IncidentWith(("220", "C"));
        var stolen = Entry(Stolen, "07", 500);
        var early = Entry(Recovered, "07", 300, on: new DateOnly(2026, 6, 5));

        var finding = Only(PropertyFindings(burglary, [stolen, early], incidentDate: IncidentDay), "305");
        Assert.Equal(early.InvolvementId, finding.ItemId);
        Assert.Contains("before the incident date (2026-06-10, DE 3)", finding.Message);

        // A report taken with the occurrence date unknown reports the report date as DE 3, and the message says so.
        Assert.Contains("the date the report was taken (2026-06-10)",
            Only(PropertyFindings(burglary, [stolen, early], incidentDate: IncidentDay, isReportDate: true), "305").Message);

        None(PropertyFindings(burglary, [stolen, Entry(Recovered, "07", 300, on: IncidentDay)], incidentDate: IncidentDay));

        // Of two recoveries reported as one description, only the one dated too early is named and pointed at.
        var onTime = Entry(Recovered, "07", 100, on: new DateOnly(2026, 6, 20));
        var tooEarly = Entry(Recovered, "07", 100, on: new DateOnly(2026, 6, 5));
        var named = Only(PropertyFindings(burglary, [stolen, onTime, tooEarly], incidentDate: IncidentDay), "305");
        Assert.Equal((tooEarly.InvolvementId, $"Recovered, 07 Computer Hardware/Software: item {tooEarly.ItemNumber}"), (named.ItemId, named.ItemLabel));
    }

    [Fact]
    public void Error305_a_recovery_date_cannot_be_after_today()
    {
        var (burglary, _) = IncidentWith(("220", "C"));
        var stolen = Entry(Stolen, "07", 500);

        Assert.Contains("after today", Only(PropertyFindings(burglary,
            [stolen, Entry(Recovered, "07", 300, on: new DateOnly(2026, 11, 27))], incidentDate: IncidentDay), "305").Message);

        None(PropertyFindings(burglary, [stolen, Entry(Recovered, "07", 300, on: new DateOnly(2026, 11, 26))], incidentDate: IncidentDay));
    }

    [Fact]
    public void Error306_dosage_units_and_plants_of_one_drug_type_are_a_duplicate()
    {
        var (drugCase, _) = IncidentWith(("35A", "C"));
        // K Other Hallucinogens: plants are allowed (367), and dosage units do not warn (1316).
        var pills = Entry(Seized, "10", drugs: [new("K", 10m, "DU")]);
        var plants = Entry(Seized, "10", drugs: [new("K", 15m, "NP")]);

        var finding = Only(PropertyFindings(drugCase, [pills, plants]), "306");
        Assert.Equal(pills.InvolvementId, finding.ItemId);
        Assert.Equal($"Seized, 10 Drugs/Narcotics: items {pills.ItemNumber} and {plants.ItemNumber}", finding.ItemLabel);
        Assert.Contains("dosage units (DU) and plants (NP)", finding.Message);

        // Weight and plants are two measurement categories, which 306 allows.
        None(PropertyFindings(drugCase, [Entry(Seized, "10", drugs: [new("K", 5m, "LB")]), plants]));
    }

    [Fact]
    public void Error306_an_unknown_drug_type_is_reported_only_once()
    {
        var (drugCase, _) = IncidentWith(("35A", "C"));
        var powder = Entry(Seized, "10", drugs: [new("U", 5m, "GM")]);
        var pills = Entry(Seized, "10", drugs: [new("U", 20m, "DU")]);

        var finding = Only(PropertyFindings(drugCase, [powder, pills]), "306");
        Assert.Equal(powder.InvolvementId, finding.ItemId);
        Assert.Contains("NIBRS takes U only once", finding.Message);

        None(PropertyFindings(drugCase, [powder, Entry(Seized, "10", drugs: [new("U", 2m, "GM")])]));
    }

    // ---------------------------------------------------------------------
    // 351, 358, 387, 390 and 392 (PR 4b)
    // ---------------------------------------------------------------------

    [Fact]
    public void Error351_a_value_of_zero_only_for_the_fbis_zero_value_descriptions_and_77()
    {
        var (burglary, _) = IncidentWith(("220", "C"));
        var laptop = Entry(Stolen, "07", 0);

        var finding = Only(PropertyFindings(burglary, [laptop]), "351");
        Assert.Equal(laptop.InvolvementId, finding.ItemId);

        // 77 may be $0, and a card is reported at $0 whatever was recorded (D3), which RMS-015 says.
        None(PropertyFindings(burglary, [Entry(Stolen, "77", 0), Entry(Stolen, "09", 0)]));
        Only(PropertyFindings(burglary, [Entry(Stolen, "77", 0), Entry(Stolen, "09", 250)]), "RMS-015");
    }

    [Fact]
    public void Error358_a_completed_motor_vehicle_theft_needs_a_stolen_vehicle()
    {
        var (vehicleTheft, offenses) = IncidentWith(("240", "C"));

        var finding = Only(PropertyFindings(vehicleTheft, [Entry(Stolen, "38", 300)]), "358");
        Assert.Equal(offenses[0].Id, finding.ItemId);
        Assert.Contains("23F or 23G", finding.Message);

        None(PropertyFindings(vehicleTheft, [Entry(Stolen, "03", 9_000), Entry(Stolen, "38", 300)]));

        // An attempted 240 reports no vehicle count, beside a completed theft of parts; the FBI asks it only of C, so not of an
        // unfounded 240 either.
        var (parts, _) = IncidentWith(("240", "A"), ("23G", "C"));
        None(PropertyFindings(parts, [Entry(Stolen, "38", 300)]));
        var (unfounded, _) = IncidentWith(("240", "U"));
        None(PropertyFindings(unfounded, [Entry(Stolen, "38", 300)]));
    }

    [Fact]
    public void Error387_seized_drug_equipment_needs_a_35b_beside_a_lone_35a()
    {
        var (drugCase, _) = IncidentWith(("35A", "C"));
        var pipe = Entry(Seized, "11", 20);

        var finding = Only(PropertyFindings(drugCase, [Entry(Seized, "10", drugs: Marijuana), pipe]), "387");
        Assert.Equal(pipe.InvolvementId, finding.ItemId);
        Assert.Contains("35B Drug Equipment Violation", finding.Message);

        var (both, _) = IncidentWith(("35A", "C"), ("35B", "C"));
        None(PropertyFindings(both, [Entry(Seized, "10", drugs: Marijuana), pipe]));
    }

    [Fact]
    public void Error387_seized_drugs_need_a_35a_beside_a_lone_35b()
    {
        var (equipmentCase, _) = IncidentWith(("35B", "C"));
        var pipe = Entry(Seized, "11", 20);
        var drugs = Entry(Seized, "10", 40);

        var finding = Only(PropertyFindings(equipmentCase, [pipe, drugs]), "387");
        Assert.Equal(drugs.InvolvementId, finding.ItemId);
        Assert.Contains("35A Drug/Narcotic Violation", finding.Message);

        None(PropertyFindings(equipmentCase, [pipe]));

        // Another offense that involves property bypasses the edit.
        var (withBurglary, _) = IncidentWith(("35B", "C"), ("220", "C"));
        None(PropertyFindings(withBurglary, [pipe, drugs, Entry(Stolen, "07", 500)]));
    }

    [Fact]
    public void Error390_a_description_illogical_for_every_listed_offense()
    {
        var (shoplifting, _) = IncidentWith(("23C", "C"));
        var car = Entry(Stolen, "03", 5_000);

        var finding = Only(PropertyFindings(shoplifting, [car]), "390");
        Assert.Equal(car.InvolvementId, finding.ItemId);
        Assert.Contains("240 Motor Vehicle Theft", finding.Message);

        None(PropertyFindings(shoplifting, [Entry(Stolen, "07", 500)]));

        // Logical for one listed offense (a car taken from a garage in a burglary): accepted.
        var (withBurglary, _) = IncidentWith(("23C", "C"), ("220", "C"));
        None(PropertyFindings(withBurglary, [car]));
    }

    /// <summary>Rows of Table 3-28 for each group of offenses, with a code the group's row does not list.</summary>
    [Theory]
    [InlineData("220", "29", true)]
    [InlineData("220", "03", false)]
    [InlineData("240", "35", true)]
    [InlineData("23A", "04", true)]
    [InlineData("23A", "66", true)]
    [InlineData("23B", "78", true)]
    [InlineData("23C", "04", false)]
    [InlineData("23C", "39", true)]
    [InlineData("23D", "37", true)]
    [InlineData("23E", "05", true)]
    [InlineData("23F", "34", true)]
    [InlineData("23G", "30", true)]
    [InlineData("23D", "39", false)]
    [InlineData("23H", "28", true)]
    [InlineData("23H", "29", false)]
    public void Error390_follows_table_3_28_for_each_listed_offense(string offense, string code, bool illogical)
    {
        var (incident, _) = IncidentWith((offense, "C"));

        Assert.Equal(illogical, PropertyFindings(incident, [Entry(Stolen, code, 100)]).Any(f => f.ErrorNumber == "390"));
    }

    [Fact]
    public void Error390_is_bypassed_by_a_property_offense_the_table_does_not_list_and_reads_recovered_property_too()
    {
        var (withEmbezzlement, _) = IncidentWith(("23H", "C"), ("270", "C"));
        None(PropertyFindings(withEmbezzlement, [Entry(Stolen, "03", 5_000)]));

        // A crime against society beside the larceny does not bypass it.
        var (withDrugs, _) = IncidentWith(("23H", "C"), ("35A", "C"));
        var recovered = Entry(Recovered, "03", 4_000, on: new DateOnly(2026, 6, 20));
        var findings = PropertyFindings(withDrugs, [Entry(Stolen, "03", 5_000), recovered, Entry(Seized, "10", drugs: Marijuana)]);
        Assert.Equal(["390", "390"], findings.Select(f => f.ErrorNumber));
        Assert.Contains(findings, f => f.ItemId == recovered.InvolvementId);
    }

    [Fact]
    public void Error392_a_35a_with_no_drugs_seized_reports_the_drug_types_involved()
    {
        var (drugCase, offenses) = IncidentWith(("35A", "C"));
        drugCase.SetOffensePropertyLoss(offenses[0].Id, "1", null, Context);

        var finding = Only(PropertyFindings(drugCase, []), "392");
        Assert.Equal(offenses[0].Id, finding.ItemId);
        Assert.Contains("Add them to the offense's answer", finding.Message);

        drugCase.SetOffensePropertyLoss(offenses[0].Id, "1", ["E"], Context);
        None(PropertyFindings(drugCase, []));
    }

    [Fact]
    public void Error392_counts_the_derived_none_and_not_a_35a_beside_another_offense()
    {
        // The derived None of an attempted 35A (D9) is a None the FBI reads: the officer is asked to answer it.
        var (attempt, _) = IncidentWith(("35A", "A"));
        Assert.Contains("Answer None on the offense", Only(PropertyFindings(attempt, []), "392").Message);

        // The FBI's exception: another offense of any kind, here an assault.
        var (withAssault, offenses) = IncidentWith(("35A", "C"), ("13B", "C"));
        withAssault.SetOffensePropertyLoss(offenses[0].Id, "1", null, Context);
        None(PropertyFindings(withAssault, []));
    }

    // ---------------------------------------------------------------------
    // The warnings (PR 4b)
    // ---------------------------------------------------------------------

    private static void Warns(List<NibrsFinding> findings, string number, Guid itemId)
    {
        var finding = Only(findings, number);
        Assert.Equal((NibrsFindingSeverity.Warning, itemId), (finding.Severity, finding.ItemId));
    }

    [Fact]
    public void Warning1302_burned_77_other_at_10000_or_more()
    {
        var (arson, _) = IncidentWith(("200", "C"));
        var other = Entry("2", "77", 12_000);

        Warns(PropertyFindings(arson, [other]), "1302", other.InvolvementId);
        None(PropertyFindings(arson, [Entry("2", "77", 9_999)]));
    }

    [Fact]
    public void Warning1304_an_aircraft_stolen_in_a_larceny()
    {
        var (larceny, _) = IncidentWith(("23H", "C"));
        var aircraft = Entry(Stolen, "01", 50_000);

        Warns(PropertyFindings(larceny, [aircraft]), "1304", aircraft.InvolvementId);

        var (robbery, _) = IncidentWith(("120", "C"));
        None(PropertyFindings(robbery, [aircraft]));

        // Where 390 already rejects the description (an aircraft cannot be shoplifted), the warning is left out.
        var (shoplifting, _) = IncidentWith(("23C", "C"));
        Only(PropertyFindings(shoplifting, [aircraft]), "390");
    }

    [Fact]
    public void Warning1305_improbable_property_from_a_coin_operated_machine()
    {
        var (coinMachine, _) = IncidentWith(("23E", "C"));
        var gun = Entry(Stolen, "13", 300);

        Warns(PropertyFindings(coinMachine, [gun]), "1305", gun.InvolvementId);
        None(PropertyFindings(coinMachine, [Entry(Stolen, "20", 50)]));
    }

    [Fact]
    public void Warning1306_a_structure_stolen_in_a_larceny()
    {
        var (larceny, _) = IncidentWith(("23H", "C"));
        var shed = Entry(Stolen, "31", 4_000);

        Warns(PropertyFindings(larceny, [shed]), "1306", shed.InvolvementId);

        // 34 Storage is not on the warning's list.
        None(PropertyFindings(larceny, [Entry(Stolen, "34", 4_000)]));

        // Where 390 already rejects the structure (23E's row), neither 1305 nor 1306 is added.
        var (coinMachine, _) = IncidentWith(("23E", "C"));
        Only(PropertyFindings(coinMachine, [shed]), "390");
    }

    [Fact]
    public void Warning1308_more_than_five_vehicles_stolen()
    {
        var (vehicleTheft, _) = IncidentWith(("240", "C"));
        var cars = Enumerable.Range(0, 6).Select(_ => Entry(Stolen, "03", 9_000)).ToArray();

        Warns(PropertyFindings(vehicleTheft, cars), "1308", cars[0].InvolvementId);
        None(PropertyFindings(vehicleTheft, cars[..5]));
    }

    [Fact]
    public void Warning1310_credit_cards_stolen_beside_26b()
    {
        var (fraud, _) = IncidentWith(("26B", "C"));
        var card = Entry(Stolen, "09", 0);

        Warns(PropertyFindings(fraud, [card]), "1310", card.InvolvementId);
        None(PropertyFindings(fraud, [Entry(Stolen, "20", 400)]));
    }

    [Fact]
    public void Warning1312_radios_tvs_and_vcrs_in_a_theft_from_a_motor_vehicle()
    {
        var (fromVehicle, _) = IncidentWith(("23F", "C"));
        var radio = Entry(Stolen, "26", 300);

        Warns(PropertyFindings(fromVehicle, [radio]), "1312", radio.InvolvementId);
        None(PropertyFindings(fromVehicle, [Entry(Stolen, "38", 300)]));
    }

    [Fact]
    public void Warning1314_a_35b_of_possessing_with_no_property_seized()
    {
        var possessing = Create();
        var equipment = possessing.AddOffense("35B", Offense(activities: ["P"]), Context);
        possessing.SetOffensePropertyLoss(equipment.Id, "1", null, Context);

        Warns(PropertyFindings(possessing, []), "1314", equipment.Id);

        var consuming = Create();
        var used = consuming.AddOffense("35B", Offense(activities: ["U"]), Context);
        consuming.SetOffensePropertyLoss(used.Id, "1", null, Context);
        None(PropertyFindings(consuming, []));

        // The None is another offense's (drugs flushed) and the pipe is seized: what P typically goes with is reported.
        var both = Create();
        var drugs = both.AddOffense("35A", Offense(), Context);
        both.AddOffense("35B", Offense(activities: ["P"]), Context);
        both.SetOffensePropertyLoss(drugs.Id, "1", ["E"], Context);
        None(PropertyFindings(both, [Entry(Seized, "11", 20)]));
    }

    [Fact]
    public void Warning1316_crack_cocaine_or_marijuana_in_dosage_units()
    {
        var (drugCase, _) = IncidentWith(("35A", "C"));
        var rocks = Entry(Seized, "10", drugs: [new("A", 3m, "DU")]);

        Warns(PropertyFindings(drugCase, [rocks]), "1316", rocks.InvolvementId);
        None(PropertyFindings(drugCase, [Entry(Seized, "10", drugs: [new("A", 2m, "GM"), new("H", 4m, "DU")])]));
    }

    [Fact]
    public void Warning1317_every_property_offense_unfounded_and_property_recovered()
    {
        var stolen = Entry(Stolen, "07", 500);
        var recovered = Entry(Recovered, "07", 300, on: new DateOnly(2026, 6, 20));

        var (unfounded, _) = IncidentWith(("23F", "U"));
        Warns(PropertyFindings(unfounded, [stolen, recovered]), "1317", recovered.InvolvementId);

        var (completed, _) = IncidentWith(("23F", "U"), ("220", "C"));
        None(PropertyFindings(completed, [stolen, recovered]));
    }

    [Fact]
    public void Warning1318_a_drug_equipment_violation_with_property_seized_at_1()
    {
        var (equipmentCase, _) = IncidentWith(("35B", "C"));
        var pipe = Entry(Seized, "11", unknown: true);

        Warns(PropertyFindings(equipmentCase, [pipe]), "1318", pipe.InvolvementId);
        None(PropertyFindings(equipmentCase, [Entry(Seized, "11", 20)]));

        // 88 Pending Inventory is always reported at $1 (D3): no value recorded on the items can change it, as RMS-015 says.
        Only(PropertyFindings(equipmentCase, [Entry(Seized, "88", 500)]), "RMS-015");
    }

    [Fact]
    public void Warning1342_a_value_of_1000000_or_more()
    {
        var (burglary, _) = IncidentWith(("220", "C"));
        var painting = Entry(Stolen, "77", 1_000_000);

        Warns(PropertyFindings(burglary, [painting]), "1342", painting.InvolvementId);
        None(PropertyFindings(burglary, [Entry(Stolen, "77", 999_999)]));
    }

    [Fact]
    public void Warning1343_a_280_and_a_240_with_a_vehicle_recovered_and_none_stolen()
    {
        var (incident, _) = IncidentWith(("280", "C"), ("240", "C"));
        var car = Entry(Recovered, "03", 5_000, on: new DateOnly(2026, 6, 20));

        // 073 reports the count beside it, as the FBI's would (DE 19 is 1, DE 18 blank).
        var findings = PropertyFindings(incident, [car]);
        Assert.Equal(["073", "1343"], findings.Select(f => f.ErrorNumber).Order(StringComparer.Ordinal));
        Assert.Equal(car.InvolvementId, Assert.Single(findings, f => f.ErrorNumber == "1343").ItemId);

        None(PropertyFindings(incident, [Entry(Stolen, "03", 9_000), car]));
    }

    // ---------------------------------------------------------------------
    // The RMS checks (PR 4c)
    // ---------------------------------------------------------------------

    private static NibrsFinding Flags(List<NibrsFinding> findings, string number, NibrsFindingSeverity severity, Guid? itemId)
    {
        var finding = Only(findings, number);
        Assert.Equal((severity, itemId), (finding.Severity, finding.ItemId));
        return finding;
    }

    [Fact]
    public void Rms012_the_items_description_changed_since_the_report_took_its_copy()
    {
        var (burglary, _) = IncidentWith(("220", "C"));
        var laptop = Entry(Stolen, "07", 500) with { ItemDescriptionCode = "13" };

        var finding = Flags(PropertyFindings(burglary, [laptop]), "RMS-012", NibrsFindingSeverity.Warning, laptop.InvolvementId);
        Assert.Equal($"Stolen, 07 Computer Hardware/Software: item {laptop.ItemNumber}", finding.ItemLabel);
        Assert.Contains("now described as 13 Firearms", finding.Message);
        Assert.Contains("Refresh the report's copy", finding.Message);

        // The copy matches the item, or the item's code was not read: nothing to say.
        None(PropertyFindings(burglary, [Entry(Stolen, "07", 500), Entry(Stolen, "13", 100) with { ItemDescriptionCode = null }]));
    }

    [Fact]
    public void Rms012_names_the_77_other_an_item_was_folded_into()
    {
        var (burglary, _) = IncidentWith(("220", "C"));
        // Eleven descriptions: the cheapest two are reported as 77 Other (D2).
        string[] codes = ["01", "02", "04", "06", "07", "08", "11", "12", "14", "15", "16"];
        var items = codes.Select((c, i) => Entry(Stolen, c, 1_000 + i)).ToList();
        var cheapest = items[0] with { ItemDescriptionCode = "13" };
        items[0] = cheapest;

        var finding = Assert.Single(PropertyFindings(burglary, [.. items]), f => f.ErrorNumber == "RMS-012");
        Assert.Equal((cheapest.InvolvementId, $"Stolen, 77 Other: item {cheapest.ItemNumber}"), (finding.ItemId, finding.ItemLabel));
    }

    [Fact]
    public void Rms013_a_35a_answered_none_beside_seized_drugs()
    {
        // Beside an assault, so 392 (every offense a 35A) does not ask for the drug types not seized.
        var (incident, offenses) = IncidentWith(("35A", "C"), ("13A", "C"));
        var drugs = offenses[0];
        incident.SetOffensePropertyLoss(drugs.Id, "1", null, Context);
        var bag = Entry(Seized, "10", drugs: Marijuana);

        // RMS-020 leaves it to RMS-013, which says what to clear.
        var finding = Flags(PropertyFindings(incident, [bag]), "RMS-013", NibrsFindingSeverity.Warning, drugs.Id);
        Assert.Contains($"(item {bag.ItemNumber})", finding.Message);

        // No answer beside the drugs, the answer with nothing seized, or an answer listing the drugs not seized (part seized,
        // the rest destroyed or used, D10): nothing to say.
        None(PropertyFindings(incident, []));
        incident.SetOffensePropertyLoss(drugs.Id, "1", ["A"], Context);
        None(PropertyFindings(incident, [bag]));
        incident.SetOffensePropertyLoss(drugs.Id, null, null, Context);
        None(PropertyFindings(incident, [bag]));

        // With no drug types not seized, 392 asks for them, and says to clear the answer instead if the drugs were all seized.
        var (lone, l) = IncidentWith(("35A", "C"));
        lone.SetOffensePropertyLoss(l[0].Id, "1", null, Context);
        var both = PropertyFindings(lone, [bag]);
        Assert.Equal(["392", "RMS-013"], both.Select(f => f.ErrorNumber).Order(StringComparer.Ordinal));
        Assert.Contains("clear the answer instead", Assert.Single(both, f => f.ErrorNumber == "392").Message);

        // An attempted 35A answered None: 077 says the attempt reports no seized property, and RMS-013 adds nothing.
        var (attempt, attempted) = IncidentWith(("35A", "A"));
        attempt.SetOffensePropertyLoss(attempted[0].Id, "1", ["E"], Context);
        var findings = PropertyFindings(attempt, [bag]);
        Assert.Contains(findings, f => f.ErrorNumber == "077");
        Assert.DoesNotContain(findings, f => f.ErrorNumber == "RMS-013");
    }

    [Fact]
    public void Rms014_part_of_a_descriptions_value_unknown_reports_the_known_total()
    {
        var (burglary, _) = IncidentWith(("220", "C"));
        var ring = Entry(Stolen, "17", 400);
        var watch = Entry(Stolen, "17", unknown: true);

        var finding = Flags(PropertyFindings(burglary, [ring, watch]), "RMS-014", NibrsFindingSeverity.Warning, watch.InvolvementId);
        Assert.Contains($"The value is unknown for item {watch.ItemNumber} and known for item {ring.ItemNumber}.", finding.Message);
        Assert.Contains("($400)", finding.Message);

        // All known, all unknown ($1), or a code whose value the FBI fixes (RMS-015's): nothing to say.
        None(PropertyFindings(burglary, [Entry(Stolen, "17", 400), Entry(Stolen, "17", 100)]));
        None(PropertyFindings(burglary, [Entry(Stolen, "17", unknown: true), Entry(Stolen, "17", unknown: true)]));
        None(PropertyFindings(burglary, [Entry(Stolen, "09", unknown: true), Entry(Stolen, "09", 0)]));

        // A value not recorded beside a known one is left out of the total as well.
        var blank = Entry(Stolen, "17");
        var notRecorded = Flags(PropertyFindings(burglary, [ring, blank]), "RMS-014", NibrsFindingSeverity.Warning, blank.InvolvementId);
        Assert.Contains($"The value is not recorded for item {blank.ItemNumber} and known for item {ring.ItemNumber}.", notRecorded.Message);

        // Two codes, one known and one unknown, are two descriptions, each with its own value.
        None(PropertyFindings(burglary, [Entry(Stolen, "17", 400), Entry(Stolen, "07", unknown: true)]));
    }

    [Fact]
    public void Rms014_reads_a_folded_77_code_by_code()
    {
        var (burglary, _) = IncidentWith(("220", "C"));
        // Eleven descriptions: 01 and 02, the cheapest, are reported as 77 Other (D2). 01 is partly unknown; 02 is all unknown ($1).
        string[] codes = ["04", "06", "07", "08", "11", "12", "14", "15", "16"];
        var kept = codes.Select((c, i) => Entry(Stolen, c, 1_000 + i)).ToArray();
        var known = Entry(Stolen, "01", 50);
        var unknown = Entry(Stolen, "01", unknown: true);
        var allUnknown = Entry(Stolen, "02", unknown: true);

        var finding = Flags(PropertyFindings(burglary, [.. kept, known, unknown, allUnknown]), "RMS-014", NibrsFindingSeverity.Warning,
            unknown.InvolvementId);
        Assert.Equal($"Stolen, 77 Other: item {unknown.ItemNumber}", finding.ItemLabel);
        Assert.Contains("($50)", finding.Message);
    }

    [Fact]
    public void Rms015_a_value_recorded_on_a_description_the_fbi_fixes_is_not_reported()
    {
        var (burglary, _) = IncidentWith(("220", "C"));
        var card = Entry(Stolen, "09", 250);

        var finding = Flags(PropertyFindings(burglary, [card]), "RMS-015", NibrsFindingSeverity.Warning, card.InvolvementId);
        Assert.Contains("09 Credit/Debit Cards at $0", finding.Message);
        Assert.Contains($"$250 recorded on item {card.ItemNumber}", finding.Message);

        // Pending Inventory says what to do once the items are inventoried.
        var pending = Entry(Stolen, "88", 300);
        Assert.Contains("under their own descriptions",
            Flags(PropertyFindings(burglary, [pending]), "RMS-015", NibrsFindingSeverity.Warning, pending.InvolvementId).Message);

        // The fixed value recorded, or the value unknown: nothing is lost.
        None(PropertyFindings(burglary, [Entry(Stolen, "09", 0), Entry(Stolen, "48", unknown: true), Entry(Stolen, "88", 1)]));
    }

    [Fact]
    public void Rms016_a_descriptions_total_too_large_for_de_16()
    {
        var (burglary, _) = IncidentWith(("220", "C"));
        var first = Entry(Stolen, "77", 600_000_000);
        var second = Entry(Stolen, "77", 400_000_000);

        // 1342 says the value is large, as it does for any value of $1,000,000 or more.
        var findings = PropertyFindings(burglary, [first, second]);
        Assert.Equal(["1342", "RMS-016"], findings.Select(f => f.ErrorNumber).Order(StringComparer.Ordinal));
        var finding = Assert.Single(findings, f => f.ErrorNumber == "RMS-016");
        Assert.Equal((NibrsFindingSeverity.Error, first.InvolvementId), (finding.Severity, finding.ItemId));
        Assert.Contains("$1,000,000,000", finding.Message);

        Assert.DoesNotContain(PropertyFindings(burglary, [Entry(Stolen, "77", 999_999_999)]), f => f.ErrorNumber == "RMS-016");
    }

    [Fact]
    public void Rms016_a_drug_quantity_too_large_for_de_21()
    {
        var (drugCase, _) = IncidentWith(("35A", "C"));
        var bale = Entry(Seized, "10", drugs: [new("E", PropertyInvolvement.DrugQuantityMax, "GM")]);
        var more = Entry(Seized, "10", drugs: [new("E", 1m, "GM")]);

        var finding = Flags(PropertyFindings(drugCase, [bale, more]), "RMS-016", NibrsFindingSeverity.Error, bale.InvolvementId);
        Assert.Contains("1,000,000,000.999 GM", finding.Message);

        None(PropertyFindings(drugCase, [bale]));

        // Weight and capacity can take a larger unit; dosage units cannot.
        var doses = Entry(Seized, "10", drugs: [new("F", PropertyInvolvement.DrugQuantityMax, "DU"), new("F", 1m, "DU")]);
        Assert.DoesNotContain("larger unit", Flags(PropertyFindings(drugCase, [doses]), "RMS-016", NibrsFindingSeverity.Error, doses.InvolvementId).Message);
    }

    [Fact]
    public void Rms016_reads_every_drug_entry_in_texas_where_segment_8_carries_the_rest()
    {
        var (drugCase, _) = IncidentWith(("35A", "C"));
        // Four drug types: D and H are reported first in both orders (D7), and C, last in them, is reported only in Texas
        // Segment 8 (D19); nationally it is part of the X.
        var drugs = Entry(Seized, "10", drugs:
            [new("D", 1m, "GM"), new("H", 1m, "GM"), new("I", 1m, "GM"), new("C", PropertyInvolvement.DrugQuantityMax, "GM"), new("C", 1m, "GM")]);

        Flags(PropertyFindings(drugCase, [drugs], state: StateProfile.Texas), "RMS-016", NibrsFindingSeverity.Error, drugs.InvolvementId);
        None(PropertyFindings(drugCase, [drugs]));
    }

    /// <summary>Seized drugs making <paramref name="count"/> drug entries: six drug types in weight, capacity and dosage units.</summary>
    private static NibrsPropertyEntry SeizedDrugEntries(int count) =>
        Entry(Seized, "10", drugs: [.. new[] { "C", "D", "F", "G", "H", "I" }
            .SelectMany(type => new[] { "GM", "ML", "DU" }.Select(unit => new NibrsPropertyDrugLine(type, 1m, unit)))
            .Take(count)]);

    [Fact]
    public void Rms017_texas_reports_at_most_sixteen_drug_entries()
    {
        var (drugCase, _) = IncidentWith(("35A", "C"));
        var drugs = SeizedDrugEntries(17);

        var finding = Flags(PropertyFindings(drugCase, [drugs], state: StateProfile.Texas), "RMS-017", NibrsFindingSeverity.Error,
            drugs.InvolvementId);
        Assert.Contains("17 drug entries", finding.Message);

        None(PropertyFindings(drugCase, [SeizedDrugEntries(16)], state: StateProfile.Texas));
    }

    [Fact]
    public void Rms017_does_not_apply_outside_texas()
    {
        var (drugCase, _) = IncidentWith(("35A", "C"));
        var drugs = SeizedDrugEntries(18);

        // Nationally the drugs past the first two are reported as X (D6): no Segment 8, so no limit but the X.
        None(PropertyFindings(drugCase, [drugs]));
        None(PropertyFindings(drugCase, [drugs], state: StateProfile.FromConfigValue("CA")));
        Assert.False(StateProfile.FromConfigValue("OK").HasTexasNibrsAddendum);
    }

    [Fact]
    public void Rms018_a_drug_partly_at_the_lab_reports_only_the_measured_quantity()
    {
        var (drugCase, _) = IncidentWith(("35A", "C"));
        var weighed = Entry(Seized, "10", drugs: Marijuana);
        var atTheLab = Entry(Seized, "10", drugs: [new("E", null, "XX")]);

        var finding = Flags(PropertyFindings(drugCase, [weighed, atTheLab]), "RMS-018", NibrsFindingSeverity.Warning, atTheLab.InvolvementId);
        Assert.Equal($"Seized, 10 Drugs/Narcotics: item {atTheLab.ItemNumber}", finding.ItemLabel);
        Assert.Contains("E Marijuana", finding.Message);

        // All of it at the lab (reported as XX), or another drug at the lab: nothing to say.
        None(PropertyFindings(drugCase, [atTheLab]));
        None(PropertyFindings(drugCase, [weighed, Entry(Seized, "10", drugs: [new("A", null, "XX")])]));

        // Outside Texas, a drug type past the first two of more than three entries is reported only as X: nothing of it is
        // reported, so there is nothing to say. In Texas, Segment 8 reports it (D19).
        var four = Entry(Seized, "10", drugs:
            [new("D", 1m, "GM"), new("H", 1m, "GM"), new("I", 1m, "GM"), new("C", 2m, "GM"), new("C", null, "XX")]);
        None(PropertyFindings(drugCase, [four]));
        Flags(PropertyFindings(drugCase, [four], state: StateProfile.Texas), "RMS-018", NibrsFindingSeverity.Warning, four.InvolvementId);

        // Outside a drug case no drug line is reported (D6), so there is nothing to say about one.
        var (attempt, _) = IncidentWith(("35A", "A"));
        Assert.DoesNotContain(PropertyFindings(attempt, [weighed, atTheLab]), f => f.ErrorNumber == "RMS-018");
    }

    [Fact]
    public void Rms019_property_on_a_linked_arrest_or_citation_is_not_reported()
    {
        var (robbery, _) = IncidentWith(("120", "C"));

        // The robbery reports nothing (074), and the arrest holds what it took.
        var findings = PropertyFindings(robbery, [], linkedRecordProperty: 2);
        Assert.Equal(["074", "RMS-019"], findings.Select(f => f.ErrorNumber).Order(StringComparer.Ordinal));
        var finding = Assert.Single(findings, f => f.ErrorNumber == "RMS-019");
        Assert.Equal((NibrsFindingSeverity.Warning, (Guid?)null), (finding.Severity, finding.ItemId));
        // The count, taken past the arrests' and citations' restrictions (D12), stays out of the message.
        Assert.StartsWith("Property on an arrest or citation linked to this incident", finding.Message);
        Assert.DoesNotContain("2", finding.Message);

        None(PropertyFindings(robbery, [Entry(Stolen, "20", 300)]));
        Only(PropertyFindings(robbery, [Entry(Stolen, "20", 300)], linkedRecordProperty: 1), "RMS-019");

        // With no offense that involves property, the incident takes no Property Segment, and an attempt reports None or
        // Unknown (077): either way the arrest's property is its own.
        var (assault, _) = IncidentWith(("13A", "C"));
        None(PropertyFindings(assault, [], linkedRecordProperty: 2));
        var (attempt, _) = IncidentWith(("220", "A"));
        None(PropertyFindings(attempt, [], linkedRecordProperty: 2));
    }

    [Fact]
    public void Rms020_an_offense_answered_none_beside_a_loss_type_it_allows()
    {
        var incident = Create();
        var burglary = incident.AddOffense("220", Offense(), Context);
        incident.AddOffense("23F", Offense(), Context);
        incident.SetOffensePropertyLoss(burglary.Id, "1", null, Context);
        var cash = Entry(Stolen, "20", 200);

        var finding = Flags(PropertyFindings(incident, [cash]), "RMS-020", NibrsFindingSeverity.Warning, burglary.Id);
        Assert.Contains($"answered None, but the incident reports property stolen (item {cash.ItemNumber})", finding.Message);

        // The answer cleared: nothing to say.
        incident.SetOffensePropertyLoss(burglary.Id, null, null, Context);
        None(PropertyFindings(incident, [cash]));

        // Unknown likewise.
        incident.SetOffensePropertyLoss(burglary.Id, "8", null, Context);
        Assert.Contains("answered Unknown",
            Flags(PropertyFindings(incident, [cash]), "RMS-020", NibrsFindingSeverity.Warning, burglary.Id).Message);

        // An attempt takes nothing, so its None stands beside another offense's theft.
        var (attempt, offenses) = IncidentWith(("220", "A"), ("23F", "C"));
        attempt.SetOffensePropertyLoss(offenses[0].Id, "1", null, Context);
        None(PropertyFindings(attempt, [cash]));
    }

    [Fact]
    public void Rms020_leaves_out_seized_items_the_other_drug_offense_accounts_for()
    {
        var incident = Create();
        var drugs = incident.AddOffense("35A", Offense(), Context);
        incident.AddOffense("35B", Offense(), Context);
        incident.SetOffensePropertyLoss(drugs.Id, "1", null, Context);

        // The pipe is the 35B's (387); seized cash could be either offense's.
        None(PropertyFindings(incident, [Entry(Seized, "11", 20)]));
        var cash = Entry(Seized, "20", 900);
        Flags(PropertyFindings(incident, [Entry(Seized, "11", 20), cash]), "RMS-020", NibrsFindingSeverity.Warning, drugs.Id);

        // A lone 35A with drug equipment seized, or a lone 35B with drugs, is 387's, which says what to do with the items.
        var (lone35A, a) = IncidentWith(("35A", "C"));
        lone35A.SetOffensePropertyLoss(a[0].Id, "1", ["E"], Context);
        Only(PropertyFindings(lone35A, [Entry(Seized, "11", 20)]), "387");
        var (lone35B, b) = IncidentWith(("35B", "C"));
        lone35B.SetOffensePropertyLoss(b[0].Id, "1", null, Context);
        Only(PropertyFindings(lone35B, [Entry(Seized, "10", 50)]), "387");

        // A 35A whose None lists the drugs not seized answers for those drugs (D10): the buyer's cash seized in a reverse sting
        // stands beside it.
        var (sting, c) = IncidentWith(("35A", "C"));
        sting.SetOffensePropertyLoss(c[0].Id, "1", ["C"], Context);
        None(PropertyFindings(sting, [Entry(Seized, "20", 900)]));
    }

    // ---------------------------------------------------------------------
    // The Texas drug seizure edits (PR 5b): T-825, T-842 and T-843
    // ---------------------------------------------------------------------

    private static readonly TexasDrugSeizure Greenhouses = new() { MarijuanaFieldType = 4, MarijuanaFieldCount = 2 };

    /// <summary>A completed 35A, with the incident's Texas drug seizure data when given.</summary>
    private static Incident TexasDrugCase(TexasDrugSeizure? seizure = null)
    {
        var (drugCase, _) = IncidentWith(("35A", "C"));
        if (seizure is not null)
            drugCase.SetTexasDrugSeizure(seizure, Context);
        return drugCase;
    }

    /// <summary>
    /// Seized drugs D and H, which Texas's order (D, H, P, A, ...) reports first past three entries, so whatever else is seized
    /// goes to Segment 8 (D19).
    /// </summary>
    private static NibrsPropertyEntry RankedFirst() => Entry(Seized, "10", drugs: [new("D", 1m, "GM"), new("H", 1m, "GM")]);

    private static List<NibrsFinding> TexasFindings(Incident incident, params NibrsPropertyEntry[] entries) =>
        PropertyFindings(incident, entries, state: StateProfile.Texas);

    [Fact]
    public void TexasT842_fields_and_gardens_need_seized_marijuana()
    {
        var drugCase = TexasDrugCase(Greenhouses);

        var finding = Flags(TexasFindings(drugCase, Entry(Seized, "10", drugs: [new("A", 1m, "GM")])), "T-842", NibrsFindingSeverity.Error, null);
        Assert.Equal("Marijuana fields and gardens", finding.ItemLabel);
        Assert.Contains("E Marijuana", finding.Message);

        // With no property at all the incident reports none (074), and the fields still carry no marijuana.
        Assert.Equal(["074", "T-842"], TexasFindings(drugCase).Select(f => f.ErrorNumber).Order(StringComparer.Ordinal));

        // Marijuana in Segment 3, or only in Segment 8's overflow (D, H and A reported first), passes.
        None(TexasFindings(drugCase, Entry(Seized, "10", drugs: Marijuana)));
        None(TexasFindings(drugCase, RankedFirst(), Entry(Seized, "10", drugs: [new("A", 1m, "GM"), new("E", 2m, "LB")])));

        // Marijuana seized under an attempted 35A is not reported (D6), so the fields carry none.
        var (attempt, _) = IncidentWith(("35A", "A"));
        attempt.SetTexasDrugSeizure(Greenhouses, Context);
        Assert.Contains(TexasFindings(attempt, Entry(Seized, "10", drugs: Marijuana)), f => f.ErrorNumber == "T-842");

        // No fields and gardens, nothing to say.
        None(TexasFindings(TexasDrugCase(), Entry(Seized, "10", drugs: [new("A", 1m, "GM")])));
    }

    [Fact]
    public void TexasT841_x_among_the_drug_types_not_seized_has_no_segment_8_overflow_to_go_with()
    {
        // A 35A answered None listing A, E and X (D10 allows X third): the None segment reports X, and Segment 8's overflow,
        // seized drugs with their quantities, has nothing to carry, so the Texas file would hold the report (1.15 PR 7).
        var drugCase = TexasDrugCase();
        var drugs = drugCase.Offenses.Single();
        drugCase.SetOffensePropertyLoss(drugs.Id, "1", ["A", "E", "X"], Context);

        var finding = Flags(TexasFindings(drugCase), "T-841", NibrsFindingSeverity.Error, drugs.Id);
        Assert.Contains("lists X (over 3 drug types) among the drug types not seized", finding.Message);

        // Three drug types not seized and no X pass; so does X beside more than three seized drugs, whose overflow Segment 8
        // carries; and outside Texas X is the FBI's own code.
        drugCase.SetOffensePropertyLoss(drugs.Id, "1", ["A", "E", "F"], Context);
        Assert.DoesNotContain(TexasFindings(drugCase), f => f.ErrorNumber == "T-841");
        drugCase.SetOffensePropertyLoss(drugs.Id, "1", ["A", "E", "X"], Context);
        Assert.DoesNotContain(TexasFindings(drugCase, RankedFirst(), Entry(Seized, "10", drugs: [new("A", 1m, "GM"), new("E", 2m, "LB")])),
            f => f.ErrorNumber == "T-841");
        Assert.DoesNotContain(PropertyFindings(drugCase, []), f => f.ErrorNumber == "T-841");
    }

    [Fact]
    public void TexasT842_marijuana_past_the_sixteen_entries_texas_reports_is_named_as_left_out()
    {
        // Seventeen drug types: Texas's order ranks E sixteenth and U seventeenth, so with U chosen first E is the one left out.
        var drugCase = TexasDrugCase(Greenhouses);
        drugCase.SetNibrsDrugPriority([NibrsCodes.DrugUnknown], Context);
        var drugs = Entry(Seized, "10", drugs: [.. NibrsDrugPriorities.Texas.Select(code => new NibrsPropertyDrugLine(code, 1m, "GM"))]);

        var findings = TexasFindings(drugCase, drugs);

        Assert.Equal(["RMS-017", "T-842"], findings.Select(f => f.ErrorNumber).Order(StringComparer.Ordinal));
        Assert.Contains("past the 16 drug entries Texas reports", Assert.Single(findings, f => f.ErrorNumber == "T-842").Message);
    }

    [Fact]
    public void TexasT843_marijuana_in_plants_needs_the_fields_and_gardens()
    {
        var plants = Entry(Seized, "10", drugs: [new("E", 40m, "NP")]);

        // In Segment 3.
        var finding = Flags(TexasFindings(TexasDrugCase(), plants), "T-843", NibrsFindingSeverity.Error, plants.InvolvementId);
        Assert.Equal($"Seized, 10 Drugs/Narcotics: item {plants.ItemNumber}", finding.ItemLabel);
        Assert.Contains("E Marijuana is reported in plants (NP)", finding.Message);

        // In Segment 8's overflow: D and H are reported first, A and E go to Segment 8. The finding names the plants' item.
        var first = RankedFirst();
        var overflow = Entry(Seized, "10", drugs: [new("A", 1m, "GM")]);
        Flags(TexasFindings(TexasDrugCase(), first, overflow, plants), "T-843", NibrsFindingSeverity.Error, plants.InvolvementId);

        // With the type and number of fields and gardens (T4, T5) entered, both pass; marijuana by weight needs none.
        None(TexasFindings(TexasDrugCase(Greenhouses), plants));
        None(TexasFindings(TexasDrugCase(Greenhouses), first, overflow, plants));
        None(TexasFindings(TexasDrugCase(), Entry(Seized, "10", drugs: Marijuana)));
    }

    [Fact]
    public void TexasT825_a_duplicate_with_an_entry_in_segment_8_is_flagged_beside_306()
    {
        // K in dosage units and in plants, from two items, past D and H: both K entries go to Segment 8, which 306, reading
        // only Segment 3's entries, cannot see.
        var first = RankedFirst();
        var pills = Entry(Seized, "10", drugs: [new("K", 10m, "DU")]);
        var plants = Entry(Seized, "10", drugs: [new("K", 15m, "NP")]);

        var finding = Flags(TexasFindings(TexasDrugCase(), first, pills, plants), "T-825", NibrsFindingSeverity.Error, pills.InvolvementId);
        Assert.Equal($"Seized, 10 Drugs/Narcotics: items {pills.ItemNumber} and {plants.ItemNumber}", finding.ItemLabel);
        Assert.Contains("dosage units (DU) and plants (NP)", finding.Message);
        Assert.Contains("Segment 8", finding.Message);

        // One of the pair in Segment 3 and the other in Segment 8: the incident chose D and K, so D and K DU are reported first.
        var split = TexasDrugCase();
        split.SetNibrsDrugPriority(["D", "K"], Context);
        Only(TexasFindings(split, first, pills, plants), "T-825");

        // The pair wholly in Segment 3 (K chosen, so its two entries take both places) is 306's alone: one finding per duplicate.
        var chosen = TexasDrugCase();
        chosen.SetNibrsDrugPriority(["K"], Context);
        Only(TexasFindings(chosen, first, pills, plants), "306");

        // Weight and plants are two measurement categories, which T-825 allows.
        None(TexasFindings(TexasDrugCase(), first, Entry(Seized, "10", drugs: [new("K", 5m, "LB")]), plants));
    }

    [Fact]
    public void TexasT825_an_unknown_drug_type_in_segment_8_is_reported_only_once()
    {
        // U ranks last in Texas's order, so both U entries go to Segment 8.
        var first = RankedFirst();
        var powder = Entry(Seized, "10", drugs: [new("U", 5m, "GM")]);
        var pills = Entry(Seized, "10", drugs: [new("U", 20m, "DU")]);

        var finding = Flags(TexasFindings(TexasDrugCase(), first, powder, pills), "T-825", NibrsFindingSeverity.Error, powder.InvolvementId);
        Assert.Contains("U is taken only once", finding.Message);

        None(TexasFindings(TexasDrugCase(), first, powder, Entry(Seized, "10", drugs: [new("U", 2m, "GM")])));

        // U in three entries with U chosen: two in Segment 3 (306) and the third in Segment 8, so T-825 names all three.
        var liquid = Entry(Seized, "10", drugs: [new("U", 3m, "ML")]);
        var chosen = TexasDrugCase();
        chosen.SetNibrsDrugPriority([NibrsCodes.DrugUnknown], Context);
        var findings = TexasFindings(chosen, first, powder, pills, liquid);
        Assert.Equal(["306", "T-825"], findings.Select(f => f.ErrorNumber).Order(StringComparer.Ordinal));
        Assert.Contains("in 3 entries (DU, GM, ML)", Assert.Single(findings, f => f.ErrorNumber == "T-825").Message);
        Assert.Contains("in 2 entries (GM, ML)", Assert.Single(findings, f => f.ErrorNumber == "306").Message);
    }

    [Fact]
    public void TexasT825_TexasT842_and_TexasT843_apply_only_in_texas_and_once_the_property_is_loaded()
    {
        var first = RankedFirst();
        var pills = Entry(Seized, "10", drugs: [new("K", 10m, "DU")]);
        var plants = Entry(Seized, "10", drugs: [new("K", 15m, "NP"), new("E", 40m, "NP")]);
        var drugCase = TexasDrugCase();
        var withFields = TexasDrugCase(Greenhouses);

        // In Texas: T-825 (K in Segment 8) and T-843 (E in plants, no fields); T-842 with fields and no marijuana.
        Assert.Equal(["T-825", "T-843"], TexasFindings(drugCase, first, pills, plants).Select(f => f.ErrorNumber).Order(StringComparer.Ordinal));
        Only(TexasFindings(withFields, first), "T-842");

        // Elsewhere there is no Segment 8: the K pair is part of the X, and the fields are neither shown nor reported (D17).
        None(PropertyFindings(drugCase, [first, pills, plants]));
        None(PropertyFindings(withFields, [first]));
        None(PropertyFindings(withFields, [first], state: StateProfile.FromConfigValue("CA")));

        // Before the loader sets the property, no property rule runs (D11), these included.
        var texas = NibrsCheckContext.ForTests(state: StateProfile.Texas);
        Assert.DoesNotContain(Check(drugCase, texas), f => TexasEdits.Contains(f.ErrorNumber));
        Assert.DoesNotContain(Check(withFields, texas), f => TexasEdits.Contains(f.ErrorNumber));
    }
}
