using Modules.Records.Domain.Common.Nibrs;
using static Modules.Records.Domain.Tests.Nibrs.NibrsTestArrest;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>
/// The arrest's own NIBRS check (roadmap 1.2): the Group B Arrest Report rules, waiting for an
/// incident, and the arrestee field rules as the arrest's page shows them. One test per number.
/// </summary>
public sealed class NibrsArrestCheckTests
{
    private static readonly DateOnly Today = new(2026, 11, 26);
    private static readonly NibrsArrestCheckContext Context = new("TX0000000", Today);

    /// <summary>A disorderly conduct arrest (90C, Group B) linked to no incident, complete.</summary>
    private static NibrsArresteeDetails GroupB(string? age = "30", string? disposition = null, string? offense = "90C") =>
        Details(offense: offense, age: age, disposition: disposition);

    private static IReadOnlyList<NibrsFinding> Run(NibrsArrestRecord record, NibrsArrestCheckContext? context = null, params NibrsLinkedIncident[] incidents)
    {
        var (apprehension, report) = Classify([record], incidents).Single();
        return NibrsArrestCheck.Run(apprehension, report, context ?? Context);
    }

    private static IReadOnlyList<NibrsFinding> RunFlagged(NibrsArrestRecord record, Func<NibrsApprehension, NibrsApprehension> flag)
    {
        var (apprehension, report) = Classify([record]).Single();
        return NibrsArrestCheck.Run(flag(apprehension), report, Context);
    }

    private static void AssertOnly(IReadOnlyList<NibrsFinding> findings, string number) =>
        Assert.True(findings.Count > 0 && findings.All(f => f.ErrorNumber == number),
            $"Expected only {number}, got: {string.Join("; ", findings.Select(f => $"{f.ErrorNumber} {f.Message}"))}");

    [Fact]
    public void CompleteGroupBArrest_HasNoFindings()
    {
        var findings = Run(Arrest(GroupB()));
        Assert.Empty(findings);
    }

    [Fact]
    public void Error701_MandatoryFieldBlank()
    {
        var findings = Run(Arrest(GroupB() with { Race = null }));
        AssertOnly(findings, "701");
        Assert.Contains("DE 49", findings[0].Message);
    }

    [Fact]
    public void Error701_AgencyOriNotSet()
    {
        AssertOnly(Run(Arrest(GroupB()), new NibrsArrestCheckContext(null, Today)), "701");
    }

    [Fact]
    public void Error705_ArrestDateAfterToday()
    {
        AssertOnly(Run(Arrest(GroupB(), date: Today.AddDays(1))), "705");
    }

    [Fact]
    public void Error717_TransactionNumberHasAnInvalidCharacter()
    {
        AssertOnly(Run(Arrest(GroupB(), number: "AR 2026 1")), "717");
    }

    [Fact]
    public void Error752_JuvenileWithoutDisposition()
    {
        AssertOnly(Run(Arrest(GroupB(age: "15"))), "752");
    }

    [Fact]
    public void Error753_AdultWithDisposition()
    {
        AssertOnly(Run(Arrest(GroupB(age: "40", disposition: "R"))), "753");
    }

    [Fact]
    public void Error088_TransactionNumberIsAnIncidentNumber()
    {
        AssertOnly(RunFlagged(Arrest(GroupB()), a => a with { TransactionNumberIsAnIncidentNumber = true }), "088");
    }

    [Fact]
    public void Warning1701_Under3()
    {
        AssertOnly(Run(Arrest(GroupB(age: "02", disposition: "H"))), "1701");
    }

    [Fact]
    public void Warning1708_DrivingUnderTheInfluenceUnder13()
    {
        AssertOnly(Run(Arrest(GroupB(age: "12", disposition: "H", offense: "90D"))), "1708");
    }

    [Fact]
    public void Warning1740_RangeSpanning18WithAJuvenileAverage()
    {
        AssertOnly(Run(Arrest(GroupB(age: "1619"))), "1740");
    }

    [Fact]
    public void Warning1741_Age99()
    {
        AssertOnly(Run(Arrest(GroupB(age: "99"))), "1741");
    }

    [Fact]
    public void Warning1751_RangeOf1To99()
    {
        AssertOnly(Run(Arrest(GroupB(age: "0199"))), "1751");
    }

    [Fact]
    public void RMS003_GroupAArrestOffenseWithNoGroupAIncident()
    {
        AssertOnly(Run(Arrest(Details(offense: "13A"))), "RMS-003");
    }

    [Fact]
    public void RMS007_TransactionNumberUsedByAnotherRecord()
    {
        AssertOnly(RunFlagged(Arrest(GroupB()), a => a with { TransactionNumberUsedElsewhere = true }), "RMS-007");
    }

    [Fact]
    public void ArresteeOnAGroupAIncident_UsesTheArresteeNumbers()
    {
        var incidentId = Guid.NewGuid();
        var findings = Run(Arrest(Details(age: "15"), incidents: [incidentId]), null, Incident(incidentId));

        AssertOnly(findings, "652");
        Assert.Equal("Arrestee", findings[0].Segment);
    }

    [Fact]
    public void NotReportedYet_IsCheckedAsItWillBeReported()
    {
        var findings = Run(Arrest(GroupB(age: "15"), reportable: false));
        AssertOnly(findings, "752");
    }

    [Fact]
    public void AnotherAgencysArrest_HasNoFindings()
    {
        Assert.Empty(Run(Arrest(new NibrsArresteeDetails { TypeOfArrest = NibrsArrestTypes.OtherAgency })));
    }
}
