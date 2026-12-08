using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using static Modules.Records.Domain.Tests.Nibrs.NibrsTestIncident;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>
/// The Property Segment's FBI errors of roadmap 1.10N PR 4a (specification "The rules (PR 4)"): one test per rule number,
/// each with a case the FBI accepts and one it rejects. Only the property findings are read: the incidents carry no victim
/// or offender, whose rules have their own tests.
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

    private static List<NibrsFinding> PropertyFindings(Incident incident, NibrsPropertyEntry[] entries,
        IReadOnlyList<NibrsLocalPropertyEntry>? local = null) =>
        Check(incident, NibrsCheckContext.ForTests(state: CheckContext.State, ori: CheckContext.Ori, reportsCargoTheft: false,
                property: entries, localProperty: local))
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

    [Fact]
    public void Every_property_finding_is_in_the_rule_table_as_an_fbi_error_of_the_property_segment()
    {
        foreach (var number in new[] { "072", "073", "074", "076", "077", "078", "081", "084", "301", "356", "382" })
        {
            var rule = NibrsRules.Get(number);
            Assert.Equal((NibrsFindingSeverity.Error, NibrsRuleSource.Fbi, NibrsIncidentCheck.PropertySegment), (rule.Severity, rule.Source, rule.Segment));
        }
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
}
