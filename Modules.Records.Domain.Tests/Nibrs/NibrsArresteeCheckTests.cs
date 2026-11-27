using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using static Modules.Records.Domain.Tests.Nibrs.NibrsTestArrest;
using static Modules.Records.Domain.Tests.Nibrs.NibrsTestIncident;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>
/// The Arrestee Segment rules on an incident (roadmap 1.2). One test per number, each starting from
/// an incident and an arrest the FBI would accept and changing one thing.
/// </summary>
public sealed class NibrsArresteeCheckTests
{
    private static readonly DateTime OccurredOn = new(2026, 6, 15, 22, 30, 0);
    private static readonly DateOnly IncidentDate = new(2026, 6, 15);
    private static readonly DateOnly Today = new(2026, 11, 26);

    /// <summary>An aggravated assault with a knife by one known offender on one victim, complete.</summary>
    private static Incident Assault(string offense = "13A", string? attempted = "C")
    {
        var incident = Create(OccurredOn);
        incident.AddOffense(offense, Offense(weapons: ["20"], attemptedCompleted: attempted), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person([offense], injuries: ["L"], circumstances: ["06"], relationships: [(1, "BG")]), Context);
        return incident;
    }

    private static NibrsCheckContext With(IReadOnlyList<NibrsArrestee> arrestees, IReadOnlyList<string>? waiting = null) =>
        NibrsCheckContext.ForTests(IncidentDate, Today, reportsCargoTheft: false, arrestees: arrestees, notYetReported: waiting);

    private static IReadOnlyList<NibrsFinding> CheckWith(Incident incident, params NibrsArrestRecord[] records) =>
        Check(incident, With(ArresteesOn(incident.Id, records)));

    private static void AssertOnly(IReadOnlyList<NibrsFinding> findings, string number)
    {
        Assert.True(findings.Count > 0 && findings.All(f => f.ErrorNumber == number),
            $"Expected only {number}, got: {string.Join("; ", findings.Select(f => $"{f.ErrorNumber} {f.Message}"))}");
    }

    private static NibrsArrestRecord LinkedArrest(Incident incident, NibrsArresteeDetails? details = null, string number = "AR-2026-000001",
        DateOnly? date = null, Guid? person = null) =>
        Arrest(details, person: person, number: number, date: date, incidents: [incident.Id]);

    [Fact]
    public void CompleteArrestee_HasNoFindings()
    {
        var incident = Assault();
        Assert.Empty(CheckWith(incident, LinkedArrest(incident)));
    }

    [Fact]
    public void Error601_MandatoryArresteeFieldsBlank()
    {
        var incident = Assault();
        var findings = CheckWith(incident, LinkedArrest(incident, new NibrsArresteeDetails()));

        AssertOnly(findings, "601");
        var message = Assert.Single(findings).Message;
        Assert.Contains("DE 43", message);
        Assert.Contains("DE 46", message);
        Assert.Contains("DE 49", message);
    }

    [Fact]
    public void Error605_ArrestDateAfterToday()
    {
        var incident = Assault();
        AssertOnly(CheckWith(incident, LinkedArrest(incident, date: Today.AddDays(1))), "605");
    }

    [Fact]
    public void Error617_TransactionNumberHasAnInvalidCharacter()
    {
        var incident = Assault();
        AssertOnly(CheckWith(incident, LinkedArrest(incident, number: "AR/2026/1")), "617");
    }

    [Fact]
    public void RMS002_TransactionNumberTooLongEvenWithoutHyphens()
    {
        var incident = Assault();
        AssertOnly(CheckWith(incident, LinkedArrest(incident, number: "AR-2026-00000001")), "RMS-002");
    }

    [Fact]
    public void TransactionNumber_DropsHyphensOnlyWhenLongerThanTwelve()
    {
        Assert.Equal("AR2026000001", NibrsTransactionNumber.From("ar-2026-000001").Value);
        Assert.Equal("26-123", NibrsTransactionNumber.From("26-123").Value);
        Assert.False(NibrsTransactionNumber.From("AR-2026-000001").TooLong);
    }

    [Fact]
    public void Error652_JuvenileWithoutDisposition()
    {
        var incident = Assault();
        AssertOnly(CheckWith(incident, LinkedArrest(incident, Details(age: "16"))), "652");
    }

    [Fact]
    public void Error652_RangeWhollyUnder18WithoutDisposition()
    {
        var incident = Assault();
        AssertOnly(CheckWith(incident, LinkedArrest(incident, Details(age: "1517"))), "652");
    }

    [Fact]
    public void Error653_AdultWithDisposition()
    {
        var incident = Assault();
        AssertOnly(CheckWith(incident, LinkedArrest(incident, Details(age: "19", disposition: "H"))), "653");
    }

    [Fact]
    public void UnknownAge_NeedsNeitherDispositionRule()
    {
        var incident = Assault();
        Assert.Empty(CheckWith(incident, LinkedArrest(incident, Details(age: "00"))));
        Assert.Empty(CheckWith(incident, LinkedArrest(incident, Details(age: "00", disposition: "R"))));
    }

    [Fact]
    public void Error656_MoreArresteesThanOffenders()
    {
        var incident = Assault();
        var findings = CheckWith(incident,
            LinkedArrest(incident, number: "AR-2026-000001"),
            LinkedArrest(incident, number: "AR-2026-000002"));

        AssertOnly(findings, "656");
    }

    [Fact]
    public void Error656_ArresteeWithOnlyTheUnknownOffender()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("13A", Offense(weapons: ["20"]), Context);
        incident.AddUnknownOffender(Context);
        incident.AddVictim(Person(["13A"], injuries: ["L"], circumstances: ["06"], relationships: []), Context);

        var findings = CheckWith(incident, LinkedArrest(incident));

        Assert.Contains(findings, f => f.ErrorNumber == "656" && f.Message.Contains("unknown offender"));
    }

    [Fact]
    public void Error665_ArrestBeforeTheIncident()
    {
        var incident = Assault();
        AssertOnly(CheckWith(incident, LinkedArrest(incident, date: IncidentDate.AddDays(-1))), "665");
    }

    [Fact]
    public void Error669_JustifiableHomicideWithAnArrestee()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("09C", Offense(weapons: ["12"], activities: ["C"]), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["09C"], circumstances: ["20"], relationships: [(1, "ST")]), Context);
        var baseline = Check(incident, With([])).Select(f => f.ErrorNumber).ToHashSet();

        var findings = CheckWith(incident, LinkedArrest(incident, Details(offense: "13A")));

        Assert.Contains(findings, f => f.ErrorNumber == "669");
        Assert.All(findings.Where(f => !baseline.Contains(f.ErrorNumber)), f => Assert.Equal("669", f.ErrorNumber));
    }

    [Fact]
    public void Error071_ArrestOnOrBeforeTheExceptionalClearance()
    {
        var incident = Assault();
        incident.ClearExceptionally("D", ArrestDate, conditionsConfirmed: true, reason: null, caseId: null, Today, Context, TimeSpan.FromMinutes(10));

        AssertOnly(CheckWith(incident, LinkedArrest(incident, date: ArrestDate)), "071");
    }

    [Fact]
    public void Error071_ArrestAfterTheExceptionalClearance_HasNoFinding()
    {
        var incident = Assault();
        incident.ClearExceptionally("D", ArrestDate, conditionsConfirmed: true, reason: null, caseId: null, Today, Context, TimeSpan.FromMinutes(10));

        Assert.Empty(CheckWith(incident, LinkedArrest(incident, date: ArrestDate.AddDays(1))));
    }

    [Fact]
    public void Warning1601_ArresteeUnder3()
    {
        var incident = Assault();
        var findings = CheckWith(incident, LinkedArrest(incident, Details(age: "02", disposition: "H")));

        AssertOnly(findings, "1601");
    }

    [Fact]
    public void Warning1608_DrivingUnderTheInfluenceUnder13()
    {
        var incident = Assault();
        AssertOnly(CheckWith(incident, LinkedArrest(incident, Details(offense: "90D", age: "12", disposition: "H"))), "1608");
    }

    [Fact]
    public void Warning1609_RobberyUnder11()
    {
        var incident = Assault();
        AssertOnly(CheckWith(incident, LinkedArrest(incident, Details(offense: "120", age: "10", disposition: "R"))), "1609");
    }

    [Fact]
    public void Warning1610_EveryOffenseUnfounded()
    {
        var incident = Assault(attempted: "U");
        var baseline = Check(incident, With([])).Select(f => f.ErrorNumber).ToHashSet();

        var added = CheckWith(incident, LinkedArrest(incident)).Where(f => !baseline.Contains(f.ErrorNumber)).ToList();

        AssertOnly(added, "1610");
    }

    [Fact]
    public void Warning1640_RangeSpanning18WithAJuvenileAverage()
    {
        var incident = Assault();
        AssertOnly(CheckWith(incident, LinkedArrest(incident, Details(age: "1619"))), "1640");
    }

    [Fact]
    public void Warning1640_RangeSpanning18WithAnAdultAverage_HasNoFinding()
    {
        var incident = Assault();
        Assert.Empty(CheckWith(incident, LinkedArrest(incident, Details(age: "1720"))));
    }

    [Fact]
    public void Warning1641_Age99()
    {
        var incident = Assault();
        AssertOnly(CheckWith(incident, LinkedArrest(incident, Details(age: "99"))), "1641");
    }

    [Fact]
    public void Warning1651_RangeOf1To98()
    {
        var incident = Assault();
        AssertOnly(CheckWith(incident, LinkedArrest(incident, Details(age: "0198"))), "1651");
    }

    [Fact]
    public void RMS004_LinkedRecordNotReportedYet()
    {
        var incident = Assault();
        AssertOnly(Check(incident, With([], ["Arrest AR-2026-000009"])), "RMS-004");
    }

    [Fact]
    public void RMS005_and_RMS006_OneApprehensionWithDifferentOffenses()
    {
        var incident = Assault();
        var person = Guid.NewGuid();
        var arrest = LinkedArrest(incident, person: person);
        var citation = Citation(Details(type: null, offense: "90Z"), person: person, incidents: [incident.Id]);

        var findings = CheckWith(incident, arrest, citation);

        Assert.Equal(["RMS-005", "RMS-006"], findings.Select(f => f.ErrorNumber).Order().ToArray());
        Assert.Contains("13A", findings.Single(f => f.ErrorNumber == "RMS-005").Message);
    }

    [Fact]
    public void RMS007_TransactionNumberUsedByAnotherRecord()
    {
        var incident = Assault();
        var arrestees = ArresteesOn(incident.Id, LinkedArrest(incident));
        var flagged = arrestees.Select(a => a with { Apprehension = a.Apprehension with { TransactionNumberUsedElsewhere = true } }).ToList();

        AssertOnly(Check(incident, With(flagged)), "RMS-007");
    }

    [Fact]
    public void ArresteeFindings_NameTheArrestAndItsSequenceNumber()
    {
        var incident = Assault();
        var arrest = LinkedArrest(incident, Details(age: "16"));

        var finding = Assert.Single(CheckWith(incident, arrest));

        Assert.Equal(arrest.Id, finding.ItemId);
        Assert.Equal("Arrestee", finding.Segment);
        Assert.StartsWith("Arrestee 01", finding.ItemLabel);
    }
}
