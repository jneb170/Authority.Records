using Modules.Records.Domain.Common.Nibrs;
using static Modules.Records.Domain.Tests.Nibrs.NibrsTestArrest;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>
/// How arrests and citations become apprehensions and how each is reported (roadmap 1.2,
/// specification section 2): grouping, the primary record, classification, DE 40, DE 41 and DE 44.
/// </summary>
public sealed class NibrsApprehensionsTests
{
    [Fact]
    public void SamePersonSameDay_IsOneApprehension_WithTheArrestAsPrimary()
    {
        var person = Guid.NewGuid();
        var citation = Citation(person: person, atUtc: ArrestedAtUtc.AddHours(-1));
        var arrest = Arrest(person: person);

        var apprehension = Assert.Single(NibrsApprehensions.Group([citation, arrest]));

        Assert.Equal(arrest.Id, apprehension.Primary.Id);
        Assert.Equal(2, apprehension.Records.Count);
    }

    [Fact]
    public void SamePersonOnAnotherDay_IsAnotherApprehension()
    {
        var person = Guid.NewGuid();
        var groups = NibrsApprehensions.Group([Arrest(person: person), Arrest(person: person, date: ArrestDate.AddDays(1))]);

        Assert.Equal(2, groups.Count);
    }

    [Fact]
    public void ARecordNotReportableYet_StandsAlone()
    {
        var person = Guid.NewGuid();
        var groups = NibrsApprehensions.Group([Arrest(person: person), Citation(person: person, reportable: false)]);

        Assert.Equal(2, groups.Count);
    }

    [Fact]
    public void WithOnlyCitations_TheEarliestIsPrimary()
    {
        var person = Guid.NewGuid();
        var later = Citation(person: person, number: "CT-2026-000002");
        var earlier = Citation(person: person, number: "CT-2026-000001", atUtc: ArrestedAtUtc.AddMinutes(-30));

        Assert.Equal(earlier.Id, Assert.Single(NibrsApprehensions.Group([later, earlier])).Primary.Id);
    }

    [Fact]
    public void LinkedToAGroupAIncident_IsItsArrestee_WithIndicatorN()
    {
        var incidentId = Guid.NewGuid();
        var (_, report) = Classify([Arrest(Details(offense: "90C"), incidents: [incidentId])], Incident(incidentId)).Single();

        Assert.Equal(NibrsArrestReportKind.Arrestee, report.Kind);
        Assert.Equal("N", report.MultipleIndicators[incidentId]);
    }

    [Fact]
    public void LinkedToSeveralIncidents_CountsOnThePrimaryIncident()
    {
        var first = Guid.NewGuid();
        var primary = Guid.NewGuid();
        var arrest = Arrest(incidents: [first, primary], primaryIncident: primary);

        var (_, report) = Classify([arrest], Incident(first, date: new DateOnly(2026, 6, 1)), Incident(primary, recordNumber: 2)).Single();

        Assert.Equal("C", report.MultipleIndicators[primary]);
        Assert.Equal("M", report.MultipleIndicators[first]);
    }

    [Fact]
    public void LinkedToSeveralIncidents_WithoutAPrimary_CountsOnTheEarliest()
    {
        var early = Guid.NewGuid();
        var late = Guid.NewGuid();
        var (_, report) = Classify([Arrest(incidents: [late, early])],
            Incident(late, date: new DateOnly(2026, 6, 10)), Incident(early, date: new DateOnly(2026, 6, 1), recordNumber: 2)).Single();

        Assert.Equal("C", report.MultipleIndicators[early]);
        Assert.Equal("M", report.MultipleIndicators[late]);
    }

    [Fact]
    public void GroupBOffense_WithNoGroupAIncident_IsAGroupBReport()
    {
        var (_, report) = Classify([Arrest(Details(offense: "90C"))]).Single();
        Assert.Equal(NibrsArrestReportKind.GroupB, report.Kind);
    }

    [Fact]
    public void GroupAOffense_WithNoGroupAIncident_WaitsForTheIncident()
    {
        var incidentId = Guid.NewGuid();
        var (_, report) = Classify([Arrest(Details(offense: "13A"), incidents: [incidentId])], Incident(incidentId, groupA: false)).Single();

        Assert.Equal(NibrsArrestReportKind.WaitingForIncident, report.Kind);
    }

    [Fact]
    public void BlankArrestOffense_FallsBackOnTheCharges()
    {
        var (_, groupB) = Classify([Arrest(Details(offense: null), charges: ["90D"])]).Single();
        var (_, none) = Classify([Arrest(Details(offense: null))]).Single();

        Assert.Equal(NibrsArrestReportKind.GroupB, groupB.Kind);
        Assert.Equal(NibrsArrestReportKind.NotReportable, none.Kind);
    }

    [Fact]
    public void ACitationWhoseChargesAreNotReportable_DoesNotClearAGroupAIncident()
    {
        var incidentId = Guid.NewGuid();
        var speeding = Citation(Details(type: null, offense: null), incidents: [incidentId]) with { NotReportableChargeCount = 1 };

        var (_, report) = Classify([speeding], Incident(incidentId)).Single();

        Assert.Equal(NibrsArrestReportKind.NotReportable, report.Kind);
        Assert.Contains("not reportable", report.Reason);
    }

    [Fact]
    public void ARecordWithAChargeForTheAgencyToDecide_OrNoChargeYet_StaysTheIncidentsArrestee()
    {
        var incidentId = Guid.NewGuid();
        var classC = Citation(Details(type: null, offense: null), incidents: [incidentId]) with { NotReportableChargeCount = 1, UndecidedChargeCount = 1 };
        var noCharge = Arrest(Details(offense: null), incidents: [incidentId]);

        Assert.All(Classify([classC, noCharge], Incident(incidentId)), x => Assert.Equal(NibrsArrestReportKind.Arrestee, x.Report.Kind));
    }

    [Fact]
    public void AnotherAgencysArrest_IsNotReported_EvenOnAGroupAIncident()
    {
        var incidentId = Guid.NewGuid();
        var (_, report) = Classify([Arrest(Details(type: NibrsArrestTypes.OtherAgency), incidents: [incidentId])], Incident(incidentId)).Single();

        Assert.Equal(NibrsArrestReportKind.NotReportable, report.Kind);
        Assert.Contains("DE 43", report.Reason);
    }

    [Fact]
    public void ADraftArrest_IsNotReportedYet_AndSaysHowItWillBe()
    {
        var incidentId = Guid.NewGuid();
        var (_, report) = Classify([Arrest(reportable: false, incidents: [incidentId])], Incident(incidentId)).Single();

        Assert.Equal(NibrsArrestReportKind.NotReportedYet, report.Kind);
        Assert.Equal(NibrsArrestReportKind.Arrestee, report.OnceReported!.Kind);
        Assert.Equal(NibrsArrestReportKind.Arrestee, report.EffectiveKind);
    }

    [Fact]
    public void SequenceNumbers_FollowTheArrestTime_ThenArrestsBeforeCitations()
    {
        var incidentId = Guid.NewGuid();
        var late = Arrest(atUtc: ArrestedAtUtc.AddHours(2), number: "AR-2026-000003");
        var citation = Citation(atUtc: ArrestedAtUtc, incidents: [incidentId]);
        var arrest = Arrest(atUtc: ArrestedAtUtc, number: "AR-2026-000002", incidents: [incidentId]);
        late = late with { ArresteeIncidentIds = [incidentId] };

        var arrestees = ArresteesOn(incidentId, late, citation, arrest);

        Assert.Equal([arrest.Id, citation.Id, late.Id], arrestees.Select(a => a.Primary.Id).ToArray());
        Assert.Equal(["01", "02", "03"], arrestees.Select(a => a.SequenceLabel).ToArray());
    }

    [Fact]
    public void ACitationIsReportedAsSummonedOrCited()
    {
        Assert.Equal("S", Citation().TypeOfArrest);
    }
}
