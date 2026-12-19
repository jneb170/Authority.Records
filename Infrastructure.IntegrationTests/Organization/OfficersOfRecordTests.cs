using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.ReleaseArrestLock;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Officers;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Organization.Commands;
using Modules.Records.Application.Organization.Queries;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;
using Modules.Records.Domain.Factories;

namespace Infrastructure.IntegrationTests.Organization;

/// <summary>
/// Post-MVP item 1 over the real pipeline: a report names its reporting officer (its writer when created) and its assisting
/// officers, copying each one's name and badge as they are then. The reporting officer works on the report as its writer
/// does (the officer-of-record grant, which own scope reads), and the grant follows the officer when they are replaced. A
/// reporting officer is a user who may write reports and, on a restricted report, already qualifies for it (D21: naming
/// someone never opens a restricted report to them); assisting officers get no access. Badges are set by another
/// administrator and are unique in the agency.
/// </summary>
public sealed class OfficersOfRecordTests : OrganizationHarness
{
    private readonly Guid _analystA = Guid.NewGuid();
    private readonly Dictionary<Guid, string> _roles = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        // Names as the accounts give them, and another user's access from their role, as Identity would.
        services.AddScoped<IUserLookupService>(_ => new DirectoryNames(Directory, [AgencyA, AgencyB]));
        services.AddScoped<IUserRecordAccess>(sp => new RoleRecordAccess(
            _roles, sp.GetRequiredService<IAgencyRolePermissions>(), sp.GetRequiredService<IUserOrganization>()));
    }

    public OfficersOfRecordTests()
    {
        Directory.Add(_analystA, AgencyA, "Ann Analyst", RoleNames.Analyst);
        _roles[OfficerA] = _roles[OfficerA2] = _roles[OfficerA3] = RoleNames.Officer;
        _roles[SupervisorA] = RoleNames.Supervisor;
        _roles[_analystA] = RoleNames.Analyst;
    }

    private static OfficerChoice Reporting(Guid userId) => new(OfficerOfRecordRoles.Reporting, userId);
    private static OfficerChoice Assisting(Guid userId) => new(OfficerOfRecordRoles.Assisting, userId);

    private async Task SetBadgeAsync(Guid userId, string? badge)
    {
        AsAdminA();
        await Send(new SetBadgeNumberCommand(userId, badge));
    }

    private async Task<Incident> IncidentByOfficerAAsync()
    {
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        return await CreateIncidentAsync();
    }

    private Task SaveOfficersAsync(Incident incident, params OfficerChoice[] officers) =>
        Send(Versioned(new SaveIncidentPageCommand(incident.Id, incident.Details, Officers: officers)));

    /// <summary>The report's author and officer-of-record grants (a restriction adds others of its own).</summary>
    private async Task<List<(Guid UserId, RecordAccessReason Reason)>> GrantsAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return (await db.RecordAccessGrants.AsNoTracking().IgnoreQueryFilters()
                .Where(g => g.RecordId == incidentId
                            && (g.Reason == RecordAccessReason.Author || g.Reason == RecordAccessReason.OfficerOfRecord))
                .Select(g => new { g.UserId, g.Reason }).ToListAsync())
            .Select(g => (g.UserId, g.Reason)).OrderBy(g => g.Reason).ToList();
    }

    [Fact]
    public async Task A_new_report_names_its_writer_the_reporting_officer_with_their_badge()
    {
        await SetBadgeAsync(OfficerA, " b-12 ");
        var incident = await IncidentByOfficerAAsync();

        var shown = await Send(new GetIncidentByIdQuery(incident.Id));
        var reporting = Assert.Single(shown!.Officers);
        Assert.Equal((OfficerOfRecordRoles.Reporting, (Guid?)OfficerA, "Oscar Officer", (string?)"B-12", (string?)null),
            (reporting.Role, reporting.UserId, reporting.Name, reporting.BadgeNumber, reporting.OtherAgency));

        // The list carries them too, for its "Reporting officer" column.
        var listed = (await Send(new GetIncidentsPageQuery(PageSize: 50))).Page.Items.Single(i => i.Id == incident.Id);
        Assert.Equal(OfficerA, Assert.Single(listed.Officers).UserId);
    }

    [Fact]
    public async Task The_page_names_officers_in_order_and_the_grant_follows_the_reporting_officer()
    {
        await SetBadgeAsync(OfficerA2, "2002");
        var incident = await IncidentByOfficerAAsync();

        await SaveOfficersAsync(incident, Reporting(OfficerA2), Assisting(OfficerA3),
            new OfficerChoice(OfficerOfRecordRoles.Assisting, null, "Tom Trooper", "Texas DPS", "t-5"));

        var shown = (await Send(new GetIncidentByIdQuery(incident.Id)))!.Officers;
        Assert.Equal(["Olga Officer (#2002)", "Owen Officer", "Tom Trooper (#T-5), Texas DPS"],
            shown.Select(o => OfficerOfRecord.Describe(o.Name, o.BadgeNumber, o.OtherAgency)));
        Assert.Equal([OfficerOfRecordRoles.Reporting, OfficerOfRecordRoles.Assisting, OfficerOfRecordRoles.Assisting], shown.Select(o => o.Role));
        // The writer keeps their own grant; the reporting officer gets one; assisting officers none.
        Assert.Equal([(OfficerA, RecordAccessReason.Author), (OfficerA2, RecordAccessReason.OfficerOfRecord)], await GrantsAsync(incident.Id));

        await SaveOfficersAsync(incident, Reporting(OfficerA3),
            new OfficerChoice(OfficerOfRecordRoles.Assisting, null, "Tom Trooper", "Texas DPS", "T-5"));

        Assert.Equal([(OfficerA, RecordAccessReason.Author), (OfficerA3, RecordAccessReason.OfficerOfRecord)], await GrantsAsync(incident.Id));
        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.AsNoTracking()
            .Where(a => a.AggregateId == incident.Id && a.ActionType == "OfficersChanged").OrderBy(a => a.OccurredOnUtc).Select(a => a.Message).ToListAsync();
        Assert.Equal([
            "Officers of record changed: reporting officer Olga Officer (#2002) named; assisting officer Owen Officer named; "
            + "assisting officer Tom Trooper (#T-5), Texas DPS named; reporting officer Oscar Officer taken off.",
            "Officers of record changed: reporting officer Owen Officer named; reporting officer Olga Officer (#2002) taken off; "
            + "assisting officer Owen Officer taken off.",
        ], audit);
    }

    [Fact]
    public async Task The_rebuild_gives_the_reporting_officer_their_grant_back_and_takes_a_stale_one_away()
    {
        var incident = await IncidentByOfficerAAsync();
        await SaveOfficersAsync(incident, Reporting(OfficerA2));
        await using (var db = CreateDb())
        {
            // The reporting officer's grant lost, and one left behind for someone no longer named.
            db.Set<RecordAccessGrant>().RemoveRange(await db.Set<RecordAccessGrant>().IgnoreQueryFilters()
                .Where(g => g.RecordId == incident.Id && g.Reason == RecordAccessReason.OfficerOfRecord).ToListAsync());
            db.Set<RecordAccessGrant>().Add(new RecordAccessGrant(JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, incident.Id, OfficerA3,
                RecordAccessReason.OfficerOfRecord, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        ActAs(Guid.Empty, Guid.Empty);
        await using (var db = CreateDb())
            await new Shared.Infrastructure.Persistence.RecordRestrictionMaintenance(db).RecomputeAsync(null, CancellationToken.None);

        Assert.Equal([(OfficerA, RecordAccessReason.Author), (OfficerA2, RecordAccessReason.OfficerOfRecord)], await GrantsAsync(incident.Id));
    }

    [Theory]
    [InlineData(PermissionScope.Own)]
    [InlineData(PermissionScope.Assigned)]
    public async Task At_own_or_assigned_scope_the_reporting_officer_works_on_the_report_until_replaced(PermissionScope scope)
    {
        AsAdminA();
        await SetRolePermissionsAsync(AgencyA, RoleNames.Officer, RolePermissions.For(RoleNames.Officer).Union(RolePermissions.Legacy(RoleNames.Officer))
            .Select(p => p == Permissions.IncidentWrite ? PermissionScopes.Grant(p, scope) : p).ToList());
        var incident = await IncidentByOfficerAAsync();

        ActAs(OfficerA2, AgencyA, RoleNames.Officer);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(Versioned(new SaveIncidentPageCommand(incident.Id, incident.Details with { Description = "Olga's wording" }))));

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        await SaveOfficersAsync(incident, Reporting(OfficerA2));
        ActAs(OfficerA2, AgencyA, RoleNames.Officer);
        await Send(Versioned(new SaveIncidentPageCommand(incident.Id, incident.Details with { Description = "Olga's wording" })));

        // Olga hands the report back; she cannot change it any more, and its writer still can.
        await SaveOfficersAsync(incident, Reporting(OfficerA));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(Versioned(new SaveIncidentPageCommand(incident.Id, incident.Details with { Description = "Olga again" }))));
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        await Send(Versioned(new SaveIncidentPageCommand(incident.Id, incident.Details with { Description = "Oscar's wording" })));
    }

    [Fact]
    public async Task At_own_scope_the_arresting_officer_works_on_the_arrest_until_replaced()
    {
        // PR 2: the arrest's arresting officer holds the same grant, which own scope reads for an arrest as for a report.
        AsAdminA();
        await SetRolePermissionsAsync(AgencyA, RoleNames.Officer, RolePermissions.For(RoleNames.Officer).Union(RolePermissions.Legacy(RoleNames.Officer))
            .Select(p => p == Permissions.ArrestWrite ? PermissionScopes.Grant(p, PermissionScope.Own) : p).ToList());
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var arrest = new ArrestFactory().Create(JurisdictionId, AgencyA, null, DateTime.UtcNow.AddHours(-2), "AR-OWN-1", null);
        await using (var db = CreateDb())
        {
            db.Arrests.Add(arrest);
            await db.SaveChangesAsync();
        }

        async Task NameArrestingAsync(Guid userId, string name)
        {
            await using var db = CreateDb();
            await db.OfficersOfRecord.Where(o => o.OwnerId == arrest.Id).ExecuteDeleteAsync();
            db.OfficersOfRecord.Add(OfficerOfRecord.ForUser(OfficerOwner.Of(arrest), OfficerOfRecordRoles.Arresting, userId, name, null, 0, OfficerA, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        ActAs(OfficerA2, AgencyA, RoleNames.Officer);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new AcquireArrestLockCommand(arrest.Id)));

        await NameArrestingAsync(OfficerA2, "Olga Officer");
        await Send(new AcquireArrestLockCommand(arrest.Id));
        await Send(new ReleaseArrestLockCommand(arrest.Id));
        Assert.Contains((OfficerA2, RecordAccessReason.OfficerOfRecord), await GrantsAsync(arrest.Id));

        // Replaced, she works on it no longer; its writer still does.
        await NameArrestingAsync(OfficerA3, "Owen Officer");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new AcquireArrestLockCommand(arrest.Id)));
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        await Send(new AcquireArrestLockCommand(arrest.Id));
    }

    [Fact]
    public async Task Who_may_not_be_named()
    {
        var incident = await IncidentByOfficerAAsync();

        // A user of another agency, or no user at all.
        Assert.Equal("officers.user.unknown", (await Assert.ThrowsAsync<DomainException>(() => SaveOfficersAsync(incident, Reporting(OfficerA), Assisting(OfficerB)))).Code);
        Assert.Equal("officers.user.unknown", (await Assert.ThrowsAsync<DomainException>(() => SaveOfficersAsync(incident, Reporting(Guid.NewGuid())))).Code);
        // An account with no name, which would show its email or sign-in name on the report and its print.
        var nameless = Guid.NewGuid();
        Directory.AddNameless(nameless, AgencyA, "nameless.signin", RoleNames.Officer);
        Assert.Equal("officers.user.unnamed", (await Assert.ThrowsAsync<DomainException>(() => SaveOfficersAsync(incident, Reporting(OfficerA), Assisting(nameless)))).Code);
        // A member of the agency whose account is of another jurisdiction cannot work in it, so is not named either.
        var outsider = Guid.NewGuid();
        Directory.AddFromAnotherJurisdiction(outsider, AgencyA, "Xavier Elsewhere", RoleNames.Officer);
        Assert.Equal("officers.user.unknown", (await Assert.ThrowsAsync<DomainException>(() => SaveOfficersAsync(incident, Reporting(OfficerA), Assisting(outsider)))).Code);
        Assert.DoesNotContain(outsider, (await Send(new GetOfficerChoicesQuery())).Select(c => c.UserId));
        // A user who may not write reports is not the reporting officer, but may assist.
        var cannot = await Assert.ThrowsAsync<DomainException>(() => SaveOfficersAsync(incident, Reporting(_analystA)));
        Assert.Equal(("officers.reporting.cannot-act", "Ann Analyst cannot be the reporting officer: they may not work on this report."), (cannot.Code, cannot.Message));
        await SaveOfficersAsync(incident, Reporting(OfficerA), Assisting(_analystA));
        // The report keeps a reporting officer.
        Assert.Equal("officers.reporting.required", (await Assert.ThrowsAsync<DomainException>(() => SaveOfficersAsync(incident, Assisting(_analystA)))).Code);

        // The writer, who is also the reporting officer, holds both grants; the analyst none.
        Assert.Equal([(OfficerA, RecordAccessReason.Author), (OfficerA, RecordAccessReason.OfficerOfRecord)], await GrantsAsync(incident.Id));
    }

    [Fact]
    public async Task Naming_an_officer_never_opens_a_restricted_report_to_them()
    {
        var incident = await IncidentByOfficerAAsync();
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incident.Id, RestrictionCategories.Sensitive, "Officer-involved shooting."));

        // Officer A wrote it and still works on it; Officer A2 does not hold the Sensitive category.
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var refused = await Assert.ThrowsAsync<DomainException>(() => SaveOfficersAsync(incident, Reporting(OfficerA2)));
        Assert.Equal("officers.reporting.cannot-act", refused.Code);
        Assert.DoesNotContain("restrict", refused.Message, StringComparison.OrdinalIgnoreCase);

        // As an assisting officer she is named, and the report stays closed to her.
        await SaveOfficersAsync(incident, Reporting(OfficerA), Assisting(OfficerA2));
        ActAs(OfficerA2, AgencyA, RoleNames.Officer);
        Assert.Null(await Send(new GetIncidentByIdQuery(incident.Id)));
        Assert.DoesNotContain(await GrantsAsync(incident.Id), g => g.UserId == OfficerA2);

        // The supervisor, who holds the category, may be the reporting officer.
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        await SaveOfficersAsync(incident, Reporting(SupervisorA), Assisting(OfficerA2));
        Assert.Contains((SupervisorA, RecordAccessReason.OfficerOfRecord), await GrantsAsync(incident.Id));
    }

    [Fact]
    public async Task The_choices_list_the_agencys_people_with_their_badges_and_who_may_report()
    {
        await SetBadgeAsync(OfficerA3, "3003");
        ActAs(OfficerA, AgencyA, RoleNames.Officer);

        var choices = await Send(new GetOfficerChoicesQuery());

        Assert.DoesNotContain(choices, c => c.UserId == OfficerB);
        Assert.Equal(("3003", true), choices.Where(c => c.UserId == OfficerA3).Select(c => (c.BadgeNumber, c.CanReport)).Single());
        Assert.False(choices.Single(c => c.UserId == _analystA).CanReport);
        Assert.Equal(choices.Select(c => c.Name).Order(StringComparer.OrdinalIgnoreCase), choices.Select(c => c.Name));
    }

    [Fact]
    public async Task A_badge_is_set_by_another_administrator_and_is_unique_in_the_agency()
    {
        await SetBadgeAsync(OfficerA, "a-1");
        // The same number in other capitals is the same number.
        Assert.Equal("personnel.badge.taken", (await Assert.ThrowsAsync<DomainException>(() => SetBadgeAsync(OfficerA2, " A-1"))).Code);
        // Nobody sets their own; another agency's user is not found.
        Assert.Contains("Nobody sets their own", (await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetBadgeNumberCommand(AdminA, "9")))).Message);
        Assert.Equal("User record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => SetBadgeAsync(OfficerB, "9"))).Message);
        // Clearing someone with no personnel record yet changes nothing.
        await SetBadgeAsync(OfficerA3, null);

        var personnel = await Send(new GetPersonnelQuery());
        Assert.Equal("A-1", personnel.Single(p => p.UserId == OfficerA).BadgeNumber);
        Assert.Null(personnel.Single(p => p.UserId == OfficerA3).BadgeNumber);

        await SetBadgeAsync(OfficerA, null);
        await SetBadgeAsync(OfficerA2, "A-1");
        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.AsNoTracking().Where(a => a.ActionType == "BadgeChanged").Select(a => a.Message).ToListAsync();
        Assert.Equal(3, audit.Count);
        Assert.Contains(audit, m => m.StartsWith("Oscar Officer: Badge or ID number set to A-1", StringComparison.Ordinal));
        Assert.Contains(audit, m => m.StartsWith("Oscar Officer: Badge or ID number A-1 cleared", StringComparison.Ordinal));
        Assert.Contains(audit, m => m.StartsWith("Olga Officer: Badge or ID number set to A-1", StringComparison.Ordinal));
    }

    /// <summary>Names as the agencies' user directory lists them.</summary>
    private sealed class DirectoryNames(FakeUserDirectory directory, Guid[] agencies) : IUserLookupService
    {
        public async Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken cancellationToken = default) =>
            (await GetDisplayNamesAsync([userId], cancellationToken)).GetValueOrDefault(userId);

        public async Task<Dictionary<Guid, string>> GetDisplayNamesAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken = default)
        {
            var ids = userIds.ToHashSet();
            var names = new Dictionary<Guid, string>();
            foreach (var agency in agencies)
                foreach (var user in (await directory.GetAgencyUsersAsync(agency, cancellationToken)).Where(u => ids.Contains(u.UserId)))
                    names[user.UserId] = user.DisplayName;
            return names;
        }

        /// <summary>Names only, as the accounts service gives them: a user with no name is left out (the harness has one jurisdiction).</summary>
        public async Task<Dictionary<Guid, string>> GetNamesInJurisdictionAsync(IEnumerable<Guid> userIds, Guid jurisdictionId, CancellationToken cancellationToken = default)
        {
            var ids = userIds.ToHashSet();
            var names = new Dictionary<Guid, string>();
            foreach (var agency in agencies)
                foreach (var user in (await directory.GetAgencyUsersAsync(agency, cancellationToken)).Where(u => ids.Contains(u.UserId) && u.HasName))
                    names[user.UserId] = user.DisplayName;
            return names;
        }
    }

    /// <summary>A user's access from their role in the agency and their units, as <c>UserRecordAccess</c> gives it from Identity.</summary>
    private sealed class RoleRecordAccess(Dictionary<Guid, string> roles, IAgencyRolePermissions agencyRoles, IUserOrganization organization)
        : IUserRecordAccess
    {
        public Task<RecordAccess> ForAsync(Guid agencyId, Guid userId, CancellationToken cancellationToken = default)
        {
            if (!roles.TryGetValue(userId, out var role))
                return Task.FromResult(RecordAccess.For(agencyId, userId, static _ => false));
            bool IsInRole(string r) => r == role;
            return Task.FromResult(RecordAccess.For(
                agencyId, userId,
                permission => agencyRoles.IsGranted(agencyId, userId, permission, IsInRole),
                () => organization.For(agencyId, userId).UnitsAndAncestors,
                permission => agencyRoles.ScopeOf(agencyId, userId, permission, IsInRole),
                () => organization.ScopesByUnit(agencyId)
                    ? new ScopeUnits(true, [.. organization.For(agencyId, userId).UnitSubtree], [.. organization.For(agencyId, userId).DivisionSubtree])
                    : new ScopeUnits(false, [], [])));
        }
    }
}
