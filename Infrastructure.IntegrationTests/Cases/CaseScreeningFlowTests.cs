using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Cases.Commands.AssessCaseSolvability;
using Modules.Records.Application.Cases.Commands.CloseCase;
using Modules.Records.Application.Cases.Commands.ReopenCase;
using Modules.Records.Application.Cases.Commands.ScreenInCase;
using Modules.Records.Application.Cases.Commands.ScreenOutCase;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>Step 4 of case management: solvability factors, the screening queue and the screening decision.</summary>
public sealed partial class CaseManagementFlowTests
{
    [Fact]
    public async Task Reporting_officer_records_factors_and_the_sergeant_screens_the_case_in_to_a_detective()
    {
        var incident = await CreateOpenIncidentAsync(author: ReportingOfficer);
        var caseId = await CaseIdAsync(incident.Id);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var waiting = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Screening)));
        Assert.True(waiting.AwaitingScreening);
        Assert.Null(waiting.SolvabilityFactors);
        Assert.Null(waiting.SolvabilityScore);
        Assert.Equal(1, (await Send(new GetCaseQueueCountsQuery())).ToScreen);

        // The officer who wrote the report answers the checklist without being on the case.
        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        await Send(new AssessCaseSolvabilityCommand(caseId, [SolvabilityFactors.WitnessExists, SolvabilityFactors.PhysicalEvidence]));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var detail = (await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!;
        Assert.Equal([SolvabilityFactors.WitnessExists, SolvabilityFactors.PhysicalEvidence], detail.Solvability!.Current!.Factors);
        Assert.Equal((2, ReportingOfficer), (detail.Solvability.Current.Score, detail.Solvability.Current.AssessedByUserId));
        Assert.Equal(ReportingOfficer, detail.Solvability.ReportedByUserId);
        Assert.Empty(detail.Solvability.Suggested);
        Assert.Equal(2, detail.Summary.SolvabilityScore);

        // The screener changes an answer; both answers are kept, the latest is current.
        await Send(new AssessCaseSolvabilityCommand(caseId, [SolvabilityFactors.WitnessExists, SolvabilityFactors.PhysicalEvidence, SolvabilityFactors.SuspectDescribed]));
        detail = (await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!;
        Assert.Equal(3, detail.Solvability!.Current!.Score);
        Assert.Equal(ReportingOfficer, Assert.Single(detail.Solvability.Earlier).AssessedByUserId);
        Assert.Equal(2, detail.History.Count(h => h.Kind == "Solvability"));

        await Send(new ScreenInCaseCommand(caseId, UnitId: null, InvestigatorUserId: DetectiveA, "Witness and video."));

        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Screening)));
        detail = (await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!;
        Assert.Equal((nameof(CaseStatus.Active), DetectiveA), (detail.Summary.Status, detail.Summary.PrimaryInvestigatorUserId));
        Assert.Equal(CaseScreening.Accepted, detail.Screening!.Decision);
        Assert.Contains(detail.History, h => h.Kind == "Screening" && h.Title == "Screened in for follow-up");

        // Screening is a one-time decision.
        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new ScreenInCaseCommand(caseId, null, null)));
        Assert.Equal("case.screen.not-awaiting", ex.Code);

        // Factor codes reach the audit trail; nothing else from the case does.
        await using var db = CreateDb();
        var audits = await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.ActionType == "SolvabilityAssessed").ToListAsync();
        Assert.Equal(2, audits.Count);
        Assert.Contains(audits, a => a.Message.Contains("WitnessExists, PhysicalEvidence"));
        Assert.True(await db.AuditLogReadModels.IgnoreQueryFilters().AnyAsync(a => a.ActionType == "Screened"));
    }

    [Fact]
    public async Task Screened_in_without_an_investigator_waits_unassigned_in_its_unit()
    {
        var incident = await CreateOpenIncidentAsync();
        var caseId = await CaseIdAsync(incident.Id);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await using (var db = CreateDb())
        {
            // Cases are routed to the agency's units (roadmap 1.3).
            var unit = Modules.Records.Domain.Entities.Organization.OrgUnit.Create(
                JurisdictionId, AgencyA, "Property Crimes", "PropertyCrimes",
                Modules.Records.Domain.Entities.Organization.OrgUnitKind.Unit, null, parent: null);
            db.OrgUnits.Add(unit);
            await db.SaveChangesAsync();
            await Send(new ScreenInCaseCommand(caseId, unit.Id, InvestigatorUserId: null));

            var row = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Unassigned)));
            Assert.Equal((unit.Id, nameof(CaseStatus.Unassigned), CaseScreening.Accepted), (row.AssignedUnitId, row.Status, row.ScreeningDecision));
            Assert.False(row.AwaitingScreening);
        }

        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Screening)));
    }

    [Fact]
    public async Task Screening_out_closes_at_intake_and_logs_the_victim_notification()
    {
        var incident = await CreateOpenIncidentAsync();
        var caseId = await CaseIdAsync(incident.Id);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.CaseActivityType));

        // "Closed at intake" is no longer a free choice on the close form.
        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CloseCaseCommand(caseId, CaseDispositions.ClosedAtIntake, "No leads.")));
        Assert.Equal("case.close.intake-screen", refused.Code);

        await Send(new ScreenOutCaseCommand(caseId, CaseScreening.NoSolvabilityFactors,
            "Shed entered overnight; nothing seen, nothing traceable. Victim Mrs. Okonjo agrees.", "Letter"));

        var detail = (await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!;
        Assert.Equal((nameof(CaseStatus.Closed), CaseDispositions.ClosedAtIntake), (detail.Summary.Status, detail.Summary.Disposition));
        Assert.Equal((CaseScreening.Declined, CaseScreening.NoSolvabilityFactors), (detail.Screening!.Decision, detail.Screening.DeclineReason));
        var contact = Assert.Single(detail.Activities);
        Assert.Equal(ScreenOutCaseHandler.VictimContactType, contact.TypeCode);
        Assert.Contains("letter", contact.Summary);
        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Screening)));
        Assert.Single(await Send(new GetCasesQuery(CaseQueue.Closed)));

        // The explanation names the victim: it is in the case's history, and in the audit trail only among the values of the change, for who may open the case.
        await using (var db = CreateDb())
        {
            var audit = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.ActionType == "Screened");
            Assert.Contains("No workable solvability factors", audit.Message);
            Assert.DoesNotContain("Okonjo", audit.Message);
            Assert.DoesNotContain("Okonjo", AuditLogValues.WithoutValues(audit.Payload));
            Assert.Contains("Okonjo", audit.Payload);
        }

        // A reopened screened-out case goes back to be screened again.
        await Send(new ReopenCaseCommand(caseId, "Pawn hit on the stolen mower."));
        var again = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Screening)));
        Assert.Equal(caseId, again.Id);
    }

    [Fact]
    public async Task Who_may_record_factors_and_screen()
    {
        var incident = await CreateOpenIncidentAsync(author: ReportingOfficer);
        var caseId = await CaseIdAsync(incident.Id);

        // Another officer with no part in the report or the case cannot.
        ActAs(DetectiveB, AgencyA, RoleNames.Investigator);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new AssessCaseSolvabilityCommand(caseId, [SolvabilityFactors.SuspectNamed])));

        // Unknown codes are refused by validation.
        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new AssessCaseSolvabilityCommand(caseId, ["Hunch"])));

        // Screening is a supervisor's decision.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ScreenInCaseCommand(caseId, null, ReportingOfficer)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new ScreenOutCaseCommand(caseId, CaseScreening.HandledByPatrol, "I handled it.")));

        // Another agency's sergeant cannot see the case at all.
        ActAs(OtherAgencySergeant, AgencyB, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Screening)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ScreenInCaseCommand(caseId, null, null)));
    }

    [Fact]
    public async Task Screening_queue_sorts_by_weighted_score_and_flags_cases_under_the_threshold()
    {
        var weak = await CaseIdAsync((await CreateOpenIncidentAsync()).Id);
        var strong = await CaseIdAsync((await CreateOpenIncidentAsync()).Id);
        var unscored = await CaseIdAsync((await CreateOpenIncidentAsync()).Id);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new AssessCaseSolvabilityCommand(weak, [SolvabilityFactors.ModusOperandi, SolvabilityFactors.LimitedOpportunity]));
        await Send(new AssessCaseSolvabilityCommand(strong, [SolvabilityFactors.SuspectNamed]));

        // Unweighted, two factors beat one; a case never assessed comes last.
        var queue = await Send(new GetCasesQuery(CaseQueue.Screening));
        Assert.Equal([weak, strong, unscored], queue.Select(r => r.Id));
        Assert.All(queue, r => Assert.False(r.BelowScreeningThreshold));

        await SetConfigAsync(ConfigurationKeys.CaseSolvabilityWeights, "SuspectNamed=10; ModusOperandi=2, LimitedOpportunity=1");
        await SetConfigAsync(ConfigurationKeys.CaseSolvabilityThreshold, "5");

        queue = await Send(new GetCasesQuery(CaseQueue.Screening));
        Assert.Equal([strong, weak, unscored], queue.Select(r => r.Id));
        Assert.Equal([10, 3], queue.Take(2).Select(r => r.SolvabilityScore!.Value));
        Assert.Equal([false, true, false], queue.Select(r => r.BelowScreeningThreshold));

        // A score is advice: the case under the threshold is still waiting for a person to decide.
        Assert.Equal(3, (await Send(new GetCaseQueueCountsQuery())).ToScreen);
    }

    [Fact]
    public async Task Linked_arrest_suggests_the_suspect_factors()
    {
        var incident = await CreateOpenIncidentAsync();
        // A live arrest: a link to a deleted (or missing) arrest suggests nothing (roadmap 1.3, D30).
        await LinkArrestAsync(incident);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var detail = (await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!;
        Assert.Equal([SolvabilityFactors.SuspectNamed, SolvabilityFactors.SuspectLocated], detail.Solvability!.Suggested);
        Assert.Contains("arrest", Assert.Single(detail.Solvability.SuggestionReasons));
        Assert.Null(detail.Solvability.Current);
    }

    [Fact]
    public async Task Small_agency_intake_never_fills_the_screening_queue()
    {
        await SetIntakeModeAsync(CaseIntakeModes.ReportingOfficer);
        await CreateOpenIncidentAsync(author: ReportingOfficer);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Screening)));
        Assert.Equal(0, (await Send(new GetCaseQueueCountsQuery())).ToScreen);
    }

    [Fact]
    public async Task Rebuild_reproduces_screening_and_solvability()
    {
        var screened = await CaseIdAsync((await CreateOpenIncidentAsync()).Id);
        var waiting = await CaseIdAsync((await CreateOpenIncidentAsync()).Id);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new AssessCaseSolvabilityCommand(waiting, [SolvabilityFactors.TraceableProperty]));
        await Send(new AssessCaseSolvabilityCommand(waiting, [SolvabilityFactors.TraceableProperty, SolvabilityFactors.WitnessExists]));
        await Send(new ScreenInCaseCommand(screened, null, null));

        var before = (await Send(new GetCasesQuery(CaseQueue.All))).OrderBy(r => r.Id).ToList();

        ActAs(Sergeant, AgencyA, RoleNames.Admin);
        await Send(new RebuildReadModelsCommand());

        var after = (await Send(new GetCasesQuery(CaseQueue.All))).OrderBy(r => r.Id).ToList();
        static object Key(Modules.Records.Application.DTOs.CaseListItemDto r) =>
            (r.Id, r.AwaitingScreening, r.ScreeningDecision, string.Join(",", r.SolvabilityFactors ?? ["<none>"]), r.SolvabilityScore);
        Assert.Equal(before.Select(Key), after.Select(Key));
        Assert.Equal(2, after.Single(r => r.Id == waiting).SolvabilityScore);
        Assert.True(after.Single(r => r.Id == waiting).AwaitingScreening);
    }
}
