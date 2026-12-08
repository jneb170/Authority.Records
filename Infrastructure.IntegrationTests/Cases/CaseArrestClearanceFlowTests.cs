using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Cases.Commands.ApproveCaseClosure;
using Modules.Records.Application.Cases.Commands.CloseCase;
using Modules.Records.Application.Cases.Commands.RequestCaseClosure;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>
/// A case and the arrests its incident reports (roadmap 1.2): an exceptional clearance dated on or
/// after a reported arrest is refused on every case path (DE 4, error 071), and "Cleared by arrest"
/// needs an arrest reported as the incident's arrestee, not one linked only for context.
/// </summary>
public sealed partial class CaseManagementFlowTests
{
    /// <summary>
    /// Makes the case's incident a robbery and links an opened arrest, two days ago, with its NIBRS
    /// arrestee fields complete, so the incident reports it as an arrestee unless
    /// <paramref name="reportAsArrestee"/> is off.
    /// </summary>
    private async Task<DateOnly> RobberyArrestAsync(Guid incidentId, bool reportAsArrestee = true)
    {
        var context = new UserModificationContext(ReportingOfficer);
        var arrestedAt = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-2).AddHours(12), DateTimeKind.Unspecified);
        await using var db = CreateDb();

        var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
        incident.AcquireLock(context, TimeSpan.FromMinutes(5));
        incident.AddOffense("120", new IncidentOffenseDetails
        {
            AttemptedCompleted = "C",
            OffenderSuspectedOfUsing = ["N"],
            BiasMotivations = ["88"],
            LocationType = "13",
            Weapons = [new NibrsWeapon("12")],
        }, context);
        incident.ReleaseLock(context);

        var person = new Name(JurisdictionId, AgencyA, NameTypes.Person, "DOYLE", "MARTIN", "J", null, null,
            new DateTime(1990, 4, 2), "12345678", null, 70, 180, null, null, null, null, null, null, null, true, null);
        db.Names.Add(person);
        var arrest = new Arrest(JurisdictionId, AgencyA, person.Id, arrestedAt, "A26-0300", incidentId);
        arrest.UpdateNibrsArrestee(new NibrsArresteeDetails
        {
            TypeOfArrest = "O", ArrestOffenseCode = "120", ArmedWith = [new NibrsWeapon("01")], Age = "36", Sex = "M", Race = "W",
        }, context);
        arrest.Open(context, new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>()));
        db.Arrests.Add(arrest);
        var link = new IncidentArrestLink(JurisdictionId, incidentId, arrest.Id, ReportingOfficer);
        if (!reportAsArrestee)
            link.SetReportAsArrestee(false, ReportingOfficer);
        db.IncidentArrestLinks.Add(link);
        await db.SaveChangesAsync();

        return DateOnly.FromDateTime(arrestedAt);
    }

    private async Task<Case> CaseAsync(Guid caseId)
    {
        await using var db = CreateDb();
        return await db.Cases.IgnoreQueryFilters().AsNoTracking().Include(c => c.ClosureRequests).SingleAsync(c => c.Id == caseId);
    }

    [Fact]
    public async Task Closing_as_cleared_exceptionally_after_a_reported_arrest_is_refused_with_nothing_changed()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        var arrestedOn = await RobberyArrestAsync(incident.Id);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CloseCaseCommand(caseId, CaseDispositions.ClearedExceptionally, "The DA declined.", Declined with { Date = arrestedOn })));
        Assert.Equal("nibrs.clearance.arrested", ex.Code);

        Assert.NotEqual(CaseStatus.Closed, (await CaseAsync(caseId)).Status);
        Assert.Null((await IncidentAsync(incident.Id)).ExceptionalClearance);
    }

    [Fact]
    public async Task Asking_to_close_as_cleared_exceptionally_after_a_reported_arrest_is_refused()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        var arrestedOn = await RobberyArrestAsync(incident.Id);

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RequestCaseClosureCommand(caseId, CaseDispositions.ClearedExceptionally, "The DA declined.", Declined with { Date = arrestedOn.AddDays(1) })));
        Assert.Equal("nibrs.clearance.arrested", ex.Code);
        Assert.Null((await CaseAsync(caseId)).PendingClosureRequest);
    }

    [Fact]
    public async Task Approving_a_clearance_asked_for_before_the_arrest_was_reported_is_refused()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        var asked = Declined with { Date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1) };
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new RequestCaseClosureCommand(caseId, CaseDispositions.ClearedExceptionally, "The DA declined.", asked));

        await RobberyArrestAsync(incident.Id);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new ApproveCaseClosureCommand(caseId)));
        Assert.Equal("nibrs.clearance.arrested", ex.Code);
        Assert.NotEqual(CaseStatus.Closed, (await CaseAsync(caseId)).Status);
        Assert.Null((await IncidentAsync(incident.Id)).ExceptionalClearance);
    }

    [Fact]
    public async Task Cleared_by_arrest_needs_an_arrest_reported_as_the_incidents_arrestee()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        await RobberyArrestAsync(incident.Id, reportAsArrestee: false);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CloseCaseCommand(caseId, CaseDispositions.ClearedByArrest, "A bystander was arrested for another offense.")));
        Assert.Equal("case.close.no-arrest", ex.Code);

        await using (var db = CreateDb())
        {
            var link = await db.IncidentArrestLinks.SingleAsync(l => l.IncidentId == incident.Id);
            link.SetReportAsArrestee(true, Sergeant);
            await db.SaveChangesAsync();
        }

        await Send(new CloseCaseCommand(caseId, CaseDispositions.ClearedByArrest, "The suspect was arrested."));
        Assert.Equal(CaseStatus.Closed, (await CaseAsync(caseId)).Status);
    }
}
