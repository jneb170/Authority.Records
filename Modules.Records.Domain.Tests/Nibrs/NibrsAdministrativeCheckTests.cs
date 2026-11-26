using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using static Modules.Records.Domain.Tests.Nibrs.NibrsTestIncident;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>
/// The Administrative Segment rules (roadmap 1.2): ORI, incident number and date, cargo theft and
/// exceptional clearance, and the victim and offender edits #181 left out. One test per number,
/// each starting from an incident the FBI would accept and changing one thing.
/// </summary>
public sealed class NibrsAdministrativeCheckTests
{
    private static readonly DateTime OccurredOn = new(2026, 6, 15, 22, 30, 0);
    private static readonly DateOnly IncidentDate = new(2026, 6, 15);
    private static readonly DateOnly Today = new(2026, 11, 26);
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(10);

    /// <summary>The full administrative context: Texas, a Texas ORI, cargo theft reported, the incident's date known.</summary>
    private static NibrsCheckContext Full(string? ori = "TX0000000", DateOnly? incidentDate = null, StateProfile? state = null, bool cargoTheft = true) =>
        NibrsCheckContext.ForTests(incidentDate ?? IncidentDate, Today, state, ori, cargoTheft);

    /// <summary>An aggravated assault with a knife by a boyfriend on one victim, complete.</summary>
    private static Incident Assault(string incidentNum = "26-000100", string offenderAge = "25")
    {
        var incident = Create(OccurredOn, incidentNum);
        incident.AddOffense("13A", Offense(weapons: ["20"]), Context);
        incident.AddOffender(Offender(age: offenderAge), Context);
        incident.AddVictim(Person(["13A"], injuries: ["L"], circumstances: ["06"], relationships: [(1, "BG")]), Context);
        return incident;
    }

    /// <summary>A completed robbery of a person with a handgun, complete except cargo theft.</summary>
    private static Incident Robbery()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("120", Offense(weapons: ["12"], location: "13"), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["120"], injuries: ["N"], relationships: [(1, "ST")]), Context);
        return incident;
    }

    private static void AssertOnly(Incident incident, string number, NibrsCheckContext? context = null)
    {
        var findings = Check(incident, context ?? Full());
        Assert.True(findings.Count > 0 && findings.All(f => f.ErrorNumber == number),
            $"Expected only {number}, got: {string.Join("; ", findings.Select(f => $"{f.ErrorNumber} {f.Message}"))}");
    }

    private static void Clear(Incident incident, string code = "D", DateOnly? date = null) =>
        incident.ClearExceptionally(code, date ?? new DateOnly(2026, 7, 1), conditionsConfirmed: true, reason: null, caseId: null, Today, Context, LockTimeout);

    [Fact]
    public void CompleteIncident_WithFullContext_HasNoFindings()
    {
        Assert.Empty(Check(Assault(), Full()));
    }

    [Fact]
    public void CompleteRobbery_WithCargoTheftAnswered_HasNoFindings()
    {
        var incident = Robbery();
        incident.SetCargoTheft(false, Context);

        Assert.Empty(Check(incident, Full()));
    }

    // ---------------------------------------------------------------------
    // DE 1 ORI
    // ---------------------------------------------------------------------

    [Fact]
    public void Error101_OriNotSet()
    {
        AssertOnly(Assault(), "101", Full(ori: null));
    }

    [Fact]
    public void Error059_OriFromAnotherState()
    {
        AssertOnly(Assault(), "059", Full(ori: "OK0000000"));
    }

    [Fact]
    public void Error059_AnotherStatesAgencyWithItsOwnOri_HasNoFinding()
    {
        Assert.Empty(Check(Assault(), Full(ori: "OK0000000", state: new StateProfile("OK"))));
    }

    [Fact]
    public void Error059_NebraskaOrisStartWithTheNcicCodeNB()
    {
        Assert.Empty(Check(Assault(), Full(ori: "NB0000000", state: new StateProfile("NE"))));
        AssertOnly(Assault(), "059", Full(ori: "NE0000000", state: new StateProfile("NE")));
    }

    // ---------------------------------------------------------------------
    // DE 2 Incident Number
    // ---------------------------------------------------------------------

    [Fact]
    public void Error115_BlankInsideTheIncidentNumber()
    {
        AssertOnly(Assault(incidentNum: "26 000100"), "115");
    }

    [Fact]
    public void Error117_CharacterOtherThanLettersDigitsAndHyphens()
    {
        AssertOnly(Assault(incidentNum: "26/000100"), "117");
    }

    [Fact]
    public void Error117_LowerCaseLettersAreNotAnError()
    {
        Assert.Empty(Check(Assault(incidentNum: "sc-26-0001"), Full()));
    }

    [Fact]
    public void Rms001_IncidentNumberLongerThan12Characters()
    {
        Assert.Empty(Check(Assault(incidentNum: "2026-0000100"), Full()));
        AssertOnly(Assault(incidentNum: "2026-00000100"), "RMS-001");
    }

    // ---------------------------------------------------------------------
    // DE 3 Incident Date
    // ---------------------------------------------------------------------

    [Fact]
    public void Error105_IncidentDateAfterToday()
    {
        AssertOnly(Assault(), "105", Full(incidentDate: Today.AddDays(1)));
    }

    [Fact]
    public void Error172_IncidentDateBefore1991()
    {
        AssertOnly(Assault(), "172", Full(incidentDate: new DateOnly(1990, 12, 31)));
        Assert.Empty(Check(Assault(), Full(incidentDate: NibrsCheckContext.EarliestIncidentDate)));
    }

    // ---------------------------------------------------------------------
    // DE 2A Cargo Theft
    // ---------------------------------------------------------------------

    [Fact]
    public void Error122_CargoTheftNotAnsweredForARobbery()
    {
        AssertOnly(Robbery(), "122");
    }

    [Fact]
    public void Error119_CargoTheftAnsweredForAnAssault()
    {
        var incident = Assault();
        incident.SetCargoTheft(true, Context);

        AssertOnly(incident, "119");
    }

    [Fact]
    public void CargoTheftRules_DoNotRun_WhenTheAgencyDoesNotReportCargoTheft()
    {
        var unanswered = Robbery();
        var answered = Assault();
        answered.SetCargoTheft(false, Context);

        Assert.Empty(Check(unanswered, Full(cargoTheft: false)));
        Assert.Empty(Check(answered, Full(cargoTheft: false)));
    }

    // ---------------------------------------------------------------------
    // DE 4 and DE 5 Exceptional Clearance
    // ---------------------------------------------------------------------

    [Fact]
    public void ClearedExceptionally_WithAKnownOffender_HasNoFindings()
    {
        var incident = Assault();
        Clear(incident);

        Assert.Empty(Check(incident, Full()));
    }

    [Fact]
    public void Error155_ClearanceDateBeforeTheIncidentDate()
    {
        var incident = Assault();
        Clear(incident, date: IncidentDate.AddDays(-1));

        AssertOnly(incident, "155");
    }

    [Fact]
    public void Error557_ClearedExceptionallyWithOnlyTheUnknownOffender()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("13A", Offense(weapons: ["20"]), Context);
        incident.AddUnknownOffender(Context);
        incident.AddVictim(Person(["13A"], injuries: ["L"], circumstances: ["06"]), Context);
        Clear(incident);

        AssertOnly(incident, "557");
    }

    [Fact]
    public void Error558_ClearedExceptionallyWithNoOffenderFullyKnown()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("13A", Offense(weapons: ["20"]), Context);
        incident.AddOffender(Offender(age: "00"), Context);
        incident.AddVictim(Person(["13A"], injuries: ["L"], circumstances: ["06"], relationships: [(1, "AQ")]), Context);
        Clear(incident);

        AssertOnly(incident, "558");
    }

    [Fact]
    public void Error1101_ClearedExceptionallyWithEveryOffenseUnfounded()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("290", Offense(attemptedCompleted: "U"), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["290"]), Context);
        Clear(incident);

        AssertOnly(incident, "1101");
    }

    // ---------------------------------------------------------------------
    // Victim and offender edits #181 left out
    // ---------------------------------------------------------------------

    [Fact]
    public void Error480_OtherFelonyInvolvedWithOneOffenseAndOneVictim()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("13A", Offense(weapons: ["20"]), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["13A"], injuries: ["L"], circumstances: ["08"], relationships: [(1, "AQ")]), Context);

        var finding = Assert.Single(Check(incident, Full()));
        Assert.Equal(("480", NibrsFindingSeverity.Warning), (finding.ErrorNumber, finding.Severity));
    }

    [Fact]
    public void Error480_OtherFelonyInvolvedWithASecondOffense_HasNoFinding()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("13A", Offense(weapons: ["20"]), Context);
        incident.AddOffense("290", Offense(), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["13A", "290"], injuries: ["L"], circumstances: ["08"], relationships: [(1, "AQ")]), Context);

        Assert.Empty(Check(incident, Full()));
    }

    [Fact]
    public void Error480_OtherFelonyInvolvedWithASecondVictim_HasNoFinding()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("13A", Offense(weapons: ["20"]), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["13A"], injuries: ["L"], circumstances: ["08"], relationships: [(1, "AQ")]), Context);
        incident.AddVictim(Person(["13A"], injuries: ["L"], circumstances: ["06"], relationships: [(1, "ST")]), Context);

        Assert.Empty(Check(incident, Full()));
    }

    [Fact]
    public void Error486_GunshotWoundWithoutAFirearm()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("13A", Offense(weapons: ["20"]), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["13A"], injuries: ["G"], circumstances: ["06"], relationships: [(1, "AQ")]), Context);

        AssertOnly(incident, "486");
    }

    [Fact]
    public void Error486_GunshotWoundWithAFirearm_HasNoFinding()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("13A", Offense(weapons: ["12"]), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["13A"], injuries: ["G"], circumstances: ["06"], relationships: [(1, "AQ")]), Context);

        Assert.DoesNotContain(Check(incident, Full()), f => f.ErrorNumber == "486");
    }

    [Fact]
    public void Error554_ChildOlderThanTheOffender()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("13A", Offense(weapons: ["20"]), Context);
        incident.AddOffender(Offender(age: "25"), Context);
        incident.AddVictim(Person(["13A"], age: "30", injuries: ["L"], circumstances: ["06"], relationships: [(1, "CH")]), Context);

        AssertOnly(incident, "554");
    }

    [Fact]
    public void Error554_ParentYoungerThanTheOffender()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("13A", Offense(weapons: ["20"]), Context);
        incident.AddOffender(Offender(age: "45"), Context);
        incident.AddVictim(Person(["13A"], age: "30", injuries: ["L"], circumstances: ["06"], relationships: [(1, "PA")]), Context);

        AssertOnly(incident, "554");
    }

    [Fact]
    public void Error554_UnknownAgeIsNotCompared()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("13A", Offense(weapons: ["20"]), Context);
        incident.AddOffender(Offender(age: "00"), Context);
        incident.AddVictim(Person(["13A"], age: "30", injuries: ["L"], circumstances: ["06"], relationships: [(1, "PA")]), Context);

        Assert.Empty(Check(incident, Full()));
    }

    [Fact]
    public void EveryAdministrativeRule_IsInTheRuleTableWithItsSource()
    {
        foreach (var number in new[] { "059", "101", "105", "115", "117", "119", "122", "155", "172", "480", "486", "554", "557", "558", "1101" })
            Assert.Equal(NibrsRuleSource.Fbi, NibrsRules.Get(number).Source);

        Assert.Equal(NibrsRuleSource.Rms, NibrsRules.Get("RMS-001").Source);
        Assert.Equal("RMS check RMS-001", NibrsRules.Describe("RMS-001"));
        Assert.Equal("FBI warning 1101", NibrsRules.Describe("1101"));
        Assert.Equal("FBI error 557", NibrsRules.Describe("557"));
    }
}
