using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.LinkArrestToIncident;
using Modules.Records.Application.Arrests.Commands.ReleaseArrestLock;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Arrests.Commands.UpdateArrestDetails;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Cases.Commands.AssignCase;
using Modules.Records.Application.Citations.Commands.AcquireCitationLock;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Commands.ReleaseCitationLock;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Commands.LinkCitationToIncident;
using Modules.Records.Application.Citations.Commands.UnlinkCitationFromIncident;
using Modules.Records.Application.Incidents.Commands.OpenIncident;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Queries.GetNameByRecordNumber;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Organization;

/// <summary>
/// The owner's decisions of 8 December 2026 on 1.3 PR 6 (#597, questions 5 and 6), on the new default roles: agency B never
/// had data before the default role set, so its roles are the defaults, with their narrower scopes. A second officer, or the
/// investigator assigned the case, makes an arrest or citation on another officer's report, because the incident an arrest
/// or citation is linked to is checked against reading it rather than against <c>arrest.write</c>'s or
/// <c>citation.write</c>'s scope (<c>RecordTarget.ReadSuffices</c>); the investigator holds both at assigned scope, so they
/// edit the arrests and citations of their case; a caller who cannot read the incident is refused; and internal affairs
/// lifts Sensitive and marks Internal on a sensitive record. Agency A, kept on its legacy basis (D26), is unaffected. Runs the
/// real pipeline, roles, scopes and query filters on in-memory SQLite.
/// </summary>
public sealed class NewAgencyArrestOnIncidentTests : OrganizationHarness
{
    private readonly CaseDirectory _cases = new();
    private readonly Guid _secondOfficer = Guid.NewGuid();
    private readonly Guid _investigator = Guid.NewGuid();
    private readonly Guid _supervisor = Guid.NewGuid();
    private readonly Guid _internalAffairs = Guid.NewGuid();

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<ICaseAssigneeDirectory>(_cases);
        services.AddScoped<ILifecyclePolicy<Incident>>(_ => new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        services.AddScoped<IJurisdictionRulesService, Modules.Records.Infrastructure.Services.JurisdictionRulesService>();
        services.AddScoped<IArrestRepository, Shared.Infrastructure.Arrests.EfArrestRepository>();
        services.AddScoped<ICitationRepository, Shared.Infrastructure.Citations.EfCitationRepository>();
        services.AddScoped<Modules.Records.Domain.Services.IncidentCloseDomainService>();
        // A lock holder's access, which marking a record asks after it saves: nobody here holds a lock, so none is needed.
        services.AddScoped<IUserRecordAccess>(_ => new NoOneElse());
    }

    private async Task NewAgencyAsync()
    {
        Directory.Add(_secondOfficer, AgencyB, "Bea Backup", RoleNames.Officer);
        Directory.Add(_investigator, AgencyB, "Ivy Investigator", RoleNames.Investigator);
        Directory.Add(_supervisor, AgencyB, "Sid Sergeant", RoleNames.Supervisor);
        Directory.Add(_internalAffairs, AgencyB, "Ida Affairs", RoleNames.InternalAffairs);
        _cases.Add(_investigator, AgencyB);
        await using var db = CreateDb();
        TestReportApproval.OpenReportsWithoutReview(db, JurisdictionId, AgencyB);
        db.AgencyConfigurations.Add(new AgencyConfiguration(
            JurisdictionId, AgencyB, ConfigurationKeys.IncidentRequiredFields, IncidentReportRequirements.None));
        await db.SaveChangesAsync();
    }

    /// <summary>A report written by the agency's first officer, and its record number.</summary>
    private async Task<(Guid Id, long Number)> ReportByFirstOfficerAsync()
    {
        ActAs(OfficerB, AgencyB, RoleNames.Officer);
        var incident = await CreateIncidentAsync();
        return (incident.Id, incident.RecordNumber);
    }

    private async Task<Guid> NameAsync()
    {
        var created = await Send(new CreateNameCommand(
            "Person", "Smith" + Guid.NewGuid().ToString("N")[..6], "John", null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, null, false, null));
        return (await Send(new GetNameByRecordNumberQuery(created.RecordNumber)))!.Id;
    }

    /// <summary>An arrest made by the current actor, linked to <paramref name="incidentNumbers"/>, and its id.</summary>
    private async Task<Guid> ArrestAsync(Guid? primaryIncidentId = null, params long[] incidentNumbers)
    {
        var number = await Send(new CreateArrestCommand(await NameAsync(), TestAgencyTime.Now.AddHours(-1), incidentNumbers,
            PrimaryIncidentId: primaryIncidentId));
        await using var db = CreateDb();
        return await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == number).Select(a => a.Id).SingleAsync();
    }

    /// <summary>A citation issued by the current actor, linked to <paramref name="incidentNumbers"/>, and its id.</summary>
    private async Task<Guid> CitationAsync(params long[] incidentNumbers)
    {
        var number = await Send(new CreateCitationCommand("Speeding", TestAgencyTime.Now.AddHours(-1), incidentNumbers));
        await using var db = CreateDb();
        return await db.Citations.IgnoreQueryFilters().Where(c => c.RecordNumber == number).Select(c => c.Id).SingleAsync();
    }

    private async Task<bool> ArrestLinkedAsync(Guid arrestId, Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.IncidentArrestLinks.IgnoreQueryFilters().AnyAsync(l => l.ArrestId == arrestId && l.IncidentId == incidentId);
    }

    private async Task<bool> CitationLinkedAsync(Guid citationId, Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.IncidentCitationLinks.IgnoreQueryFilters().AnyAsync(l => l.CitationId == citationId && l.IncidentId == incidentId);
    }

    /// <summary>Whether the current actor may take, and so change, the arrest: a command on it.</summary>
    private async Task<bool> MayChangeArrestAsync(Guid arrestId)
    {
        try
        {
            await Send(new AcquireArrestLockCommand(arrestId));
            await Send(new ReleaseArrestLockCommand(arrestId));
            return true;
        }
        catch (UnauthorizedAccessException ex)
        {
            Assert.Contains(Permissions.ArrestWrite, ex.Message);
            return false;
        }
    }

    [Fact]
    public async Task A_second_officer_makes_an_arrest_and_a_citation_on_another_officers_report()
    {
        await NewAgencyAsync();
        var report = await ReportByFirstOfficerAsync();
        var firstOfficersArrest = await ArrestAsync(report.Id, report.Number);

        ActAs(_secondOfficer, AgencyB, RoleNames.Officer);
        Assert.Equal(PermissionScope.Own, CurrentUserScopeOf(Permissions.ArrestWrite));
        // Named by number and as the primary incident, as the create screens send it.
        var arrest = await ArrestAsync(report.Id, report.Number);
        Assert.True(await ArrestLinkedAsync(arrest, report.Id));
        var citation = await CitationAsync(report.Number);
        Assert.True(await CitationLinkedAsync(citation, report.Id));

        // Their own arrest and citation, made with no link, linked and unlinked afterwards; and whether the arrest is reported
        // as the report's arrestee, which is the link's.
        var later = await ArrestAsync();
        await Send(new LinkArrestToIncidentCommand(later, report.Id));
        Assert.True(await ArrestLinkedAsync(later, report.Id));
        await Send(new SetArrestLinkReportingCommand(later, report.Id, ReportAsArrestee: false));
        var laterCitation = await CitationAsync();
        await Send(new LinkCitationToIncidentCommand(laterCitation, report.Id));
        await Send(new UnlinkCitationFromIncidentCommand(laterCitation, report.Id));
        Assert.False(await CitationLinkedAsync(laterCitation, report.Id));

        // Still only their own: the first officer's arrest on the same report is beyond arrest.write at own scope.
        Assert.True(await MayChangeArrestAsync(arrest));
        Assert.False(await MayChangeArrestAsync(firstOfficersArrest));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetArrestLinkReportingCommand(firstOfficersArrest, report.Id, false)));
    }

    [Fact]
    public async Task The_investigator_assigned_the_case_records_the_arrest_that_clears_it_and_works_its_arrests()
    {
        await NewAgencyAsync();
        var report = await ReportByFirstOfficerAsync();
        var elsewhere = await ReportByFirstOfficerAsync();
        AsAdminB();
        await Send(new OpenIncidentCommand(report.Id));
        Guid caseId;
        await using (var db = CreateDb())
            caseId = await db.Cases.IgnoreQueryFilters().Where(c => c.IncidentId == report.Id).Select(c => c.Id).SingleAsync();
        await Send(new AssignCaseCommand(caseId, _investigator, null, "Assigned."));

        // A backup officer's arrest on the case's report, and another on a report the investigator is not assigned to.
        ActAs(_secondOfficer, AgencyB, RoleNames.Officer);
        var backupsArrest = await ArrestAsync(report.Id, report.Number);
        var unrelatedArrest = await ArrestAsync(elsewhere.Id, elsewhere.Number);

        ActAs(_investigator, AgencyB, RoleNames.Investigator);
        Assert.Equal(PermissionScope.Assigned, CurrentUserScopeOf(Permissions.ArrestWrite));
        Assert.Equal(PermissionScope.Assigned, CurrentUserScopeOf(Permissions.CitationWrite));
        var clearing = await ArrestAsync(report.Id, report.Number);
        Assert.True(await ArrestLinkedAsync(clearing, report.Id));
        Assert.True(await CitationLinkedAsync(await CitationAsync(report.Number), report.Id));

        // Assigned scope reaches the arrests linked to the case's report (the investigator's grant), and not the others.
        Assert.True(await MayChangeArrestAsync(clearing));
        Assert.True(await MayChangeArrestAsync(backupsArrest));
        Assert.False(await MayChangeArrestAsync(unrelatedArrest));

        // In agency A, kept on its legacy basis, the investigator still holds both agency-wide.
        ActAs(Guid.NewGuid(), AgencyA, RoleNames.Investigator);
        Assert.Equal(PermissionScope.Agency, CurrentUserScopeOf(Permissions.ArrestWrite));
        Assert.Equal(PermissionScope.Agency, CurrentUserScopeOf(Permissions.CitationWrite));
    }

    [Fact]
    public async Task A_caller_who_cannot_read_the_incident_is_refused_and_nothing_is_made()
    {
        await NewAgencyAsync();
        var report = await ReportByFirstOfficerAsync();
        ActAs(_supervisor, AgencyB, RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, report.Id, RestrictionCategories.Sensitive, "Officer involved."));

        // A sensitive report the second officer took no part in: hidden from them, so not found, however it is named.
        ActAs(_secondOfficer, AgencyB, RoleNames.Officer);
        var name = await NameAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new CreateArrestCommand(name, TestAgencyTime.Now.AddHours(-1), [report.Number])));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new CreateArrestCommand(name, TestAgencyTime.Now.AddHours(-1), [], PrimaryIncidentId: report.Id)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new CreateCitationCommand("Speeding", TestAgencyTime.Now.AddHours(-1), [report.Number])));
        var own = await CitationAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new LinkCitationToIncidentCommand(own, report.Id)));
        await using (var db = CreateDb())
        {
            Assert.Equal(0, await db.Arrests.IgnoreQueryFilters().CountAsync(a => a.AgencyId == AgencyB && a.CreatedBy == _secondOfficer));
            Assert.Equal(1, await db.Citations.IgnoreQueryFilters().CountAsync(c => c.AgencyId == AgencyB && c.CreatedBy == _secondOfficer));
            Assert.False(await db.IncidentCitationLinks.IgnoreQueryFilters().AnyAsync(l => l.IncidentId == report.Id));
        }

        // A role that writes arrests and citations but reads no incident: an open report is not found either.
        var open = await ReportByFirstOfficerAsync();
        await SetRolePermissionsAsync(AgencyB, RoleNames.Officer, RoleGrantsWithout(RoleNames.Officer, Permissions.IncidentRead, Permissions.IncidentWrite));
        ActAs(_secondOfficer, AgencyB, RoleNames.Officer);
        Assert.True(CurrentUserHas(Permissions.ArrestWrite));
        Assert.False(CurrentUserHas(Permissions.IncidentRead));
        // Named by number only, the incident is found (no restriction hides it), and refused because it cannot be read: the
        // handler alone would drop the number and make the arrest unlinked.
        var byNumber = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new CreateArrestCommand(name, TestAgencyTime.Now.AddHours(-1), [open.Number])));
        Assert.Equal("Incident not found.", byNumber.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new CreateCitationCommand("Speeding", TestAgencyTime.Now.AddHours(-1), [open.Number])));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new CreateArrestCommand(name, TestAgencyTime.Now.AddHours(-1), [open.Number], PrimaryIncidentId: open.Id)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new LinkCitationToIncidentCommand(own, open.Id)));
        Assert.False(await CitationLinkedAsync(own, open.Id));
        await using (var db = CreateDb())
        {
            Assert.Equal(0, await db.Arrests.IgnoreQueryFilters().CountAsync(a => a.AgencyId == AgencyB && a.CreatedBy == _secondOfficer));
            Assert.Equal(1, await db.Citations.IgnoreQueryFilters().CountAsync(c => c.AgencyId == AgencyB && c.CreatedBy == _secondOfficer));
        }
    }

    [Fact]
    public async Task The_arrest_and_citation_pages_link_and_unlink_another_officers_report_and_choose_it_as_the_primary()
    {
        await NewAgencyAsync();
        var report = await ReportByFirstOfficerAsync();
        var other = await ReportByFirstOfficerAsync();
        var hidden = await ReportByFirstOfficerAsync();
        ActAs(_supervisor, AgencyB, RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, hidden.Id, RestrictionCategories.Sensitive, "Officer involved."));

        // The second officer's own arrest, made before the report numbers were known, saved from its page as the pages and
        // PUT /api/v1/arrests/{id} send it.
        ActAs(_secondOfficer, AgencyB, RoleNames.Officer);
        var arrestId = await ArrestAsync();
        var arrest = (await Send(new GetArrestByIdQuery(arrestId)))!;
        SaveArrestPageCommand Page(Guid? primary, Guid[]? add = null, Guid[]? remove = null) => new(
            arrestId, arrest.NameId!.Value, arrest.ArrestedAt, arrest.ArrestTypeId, arrest.ArrestNum,
            PrimaryIncidentId: primary, IncidentIdsToAdd: add, IncidentIdsToRemove: remove);
        await Send(new AcquireArrestLockCommand(arrestId));
        await Send(Page(report.Id, add: [other.Id]));
        Assert.True(await ArrestLinkedAsync(arrestId, report.Id));
        Assert.True(await ArrestLinkedAsync(arrestId, other.Id));
        await Send(Page(report.Id, remove: [other.Id]));
        Assert.False(await ArrestLinkedAsync(arrestId, other.Id));
        // A report they cannot read is not found, as an added incident or as the primary one.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(Page(report.Id, add: [hidden.Id])));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(Page(hidden.Id)));
        Assert.False(await ArrestLinkedAsync(arrestId, hidden.Id));

        // The details save choosing the other report as the primary one (a report they cannot read is not found there
        // either), then the first report unlinked.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UpdateArrestDetailsCommand(
            arrestId, arrest.NameId!.Value, arrest.ArrestedAt, arrest.ArrestTypeId, arrest.ArrestNum, PrimaryIncidentId: hidden.Id)));
        await Send(new UpdateArrestDetailsCommand(arrestId, arrest.NameId!.Value, arrest.ArrestedAt, arrest.ArrestTypeId, arrest.ArrestNum,
            PrimaryIncidentId: other.Id));
        Assert.Equal(other.Id, (await Send(new GetArrestByIdQuery(arrestId)))!.PrimaryIncidentId);
        await Send(new UnlinkArrestFromIncidentCommand(arrestId, report.Id));
        Assert.False(await ArrestLinkedAsync(arrestId, report.Id));
        await Send(new ReleaseArrestLockCommand(arrestId));

        // The same on the citation's page.
        var citationId = await CitationAsync();
        Citation citation;
        await using (var db = CreateDb())
            citation = await db.Citations.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == citationId);
        SaveCitationPageCommand CitationPage(Guid[]? add = null, Guid[]? remove = null) => new(
            citationId, citation.DefendantNameId, citation.Description, citation.IssueDate, citation.CourtId, citation.CitationNum,
            IncidentIdsToAdd: add, IncidentIdsToRemove: remove);
        await Send(new AcquireCitationLockCommand(citationId));
        await Send(CitationPage(add: [report.Id]));
        Assert.True(await CitationLinkedAsync(citationId, report.Id));
        await Send(CitationPage(remove: [report.Id]));
        Assert.False(await CitationLinkedAsync(citationId, report.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(CitationPage(add: [hidden.Id])));
        Assert.False(await CitationLinkedAsync(citationId, hidden.Id));
        await Send(new ReleaseCitationLockCommand(citationId));
    }

    [Fact]
    public async Task Internal_affairs_lifts_Sensitive_and_marks_Internal_on_a_sensitive_record()
    {
        await NewAgencyAsync();
        var report = await ReportByFirstOfficerAsync();
        ActAs(_supervisor, AgencyB, RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, report.Id, RestrictionCategories.Sensitive, "Officer involved."));

        ActAs(_internalAffairs, AgencyB, RoleNames.InternalAffairs);
        var seen = (await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, report.Id)))!;
        Assert.True(seen.CanRestrict);
        Assert.Contains(RestrictionCategories.Sensitive, seen.CanLift);

        // A change of restrictions needs every one the record carries: Internal on a sensitive record, then Sensitive lifted.
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, report.Id, RestrictionCategories.Internal, "Complaint opened."));
        await Send(new LiftRecordRestrictionCommand(RestrictableRecordTypes.Incident, report.Id, RestrictionCategories.Sensitive, "Folded into the complaint."));
        var after = (await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, report.Id)))!;
        Assert.Equal([RestrictionCategories.Internal], after.CanLift);
    }

    private void AsAdminB() => ActAs(AdminB, AgencyB, RoleNames.Admin);

    /// <summary>The role's default grants as stored, without <paramref name="removed"/>.</summary>
    private static List<string> RoleGrantsWithout(string role, params string[] removed)
        => Modules.Records.Application.Roles.RoleGrants.StoredDefaults(role)
            .Where(g => !removed.Contains(PermissionScopes.PermissionOf(g))).ToList();

    private sealed class NoOneElse : IUserRecordAccess
    {
        public Task<RecordAccess> ForAsync(Guid agencyId, Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(RecordAccess.For(agencyId, userId, static _ => false));
    }

    private sealed class CaseDirectory : ICaseAssigneeDirectory
    {
        private readonly HashSet<(Guid, Guid)> _holders = [];

        public void Add(Guid userId, Guid agencyId) => _holders.Add((userId, agencyId));

        public Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CaseAssigneeDto>>(_holders.Where(h => h.Item2 == agencyId)
                .Select(h => new CaseAssigneeDto(h.Item1, h.Item1.ToString(), RoleNames.Investigator)).ToList());

        public Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_holders.Contains((userId, agencyId)));
    }
}
