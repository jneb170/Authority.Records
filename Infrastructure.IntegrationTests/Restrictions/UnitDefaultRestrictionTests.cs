using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Organization.Commands;
using Modules.Records.Application.Organization.Queries;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.3, PR 4c: a unit's default restriction. A unit whose records are Sensitive or Internal from their creation
/// restricts each incident, arrest and citation created with it as the owning unit, through the ledger, in the creating
/// save, with the unit on the record's access list, so the unit's members keep sight of it and everyone else who does not
/// qualify is told it does not exist. Setting or clearing a default is the decision of a holder of the category (D37).
/// </summary>
public sealed class UnitDefaultRestrictionTests : MasterIndexHarness
{
    private static readonly Guid Detective = Guid.NewGuid();
    private static readonly Guid Partner = Guid.NewGuid();
    private static readonly Guid Patrol = Guid.NewGuid();
    private static readonly Guid Supervisor = Guid.NewGuid();
    private static readonly Guid Commander = Guid.NewGuid();

    private readonly Organizations _organization = new();

    protected override void ConfigureServices(IServiceCollection services) =>
        services.AddSingleton<IUserOrganization>(_organization);

    private void As(Guid user, string role)
    {
        ActAs(user, AgencyA);
        ActWith(RolePermissions.For(role));
    }

    /// <summary>A unit of agency A ("Vice"), with the detective and their partner assigned to it, and patrol to another.</summary>
    private async Task<(Guid Vice, Guid Elsewhere)> UnitsAsync()
    {
        Guid vice, elsewhere;
        await using (var db = CreateDb())
        {
            var unit = OrgUnit.Create(JurisdictionId, AgencyA, "Vice", "VICE", OrgUnitKind.Unit, null, null);
            var other = OrgUnit.Create(JurisdictionId, AgencyA, "Patrol", "PAT", OrgUnitKind.Division, null, null);
            db.OrgUnits.AddRange(unit, other);
            await db.SaveChangesAsync();
            (vice, elsewhere) = (unit.Id, other.Id);
        }
        _organization.Assign(Detective, vice);
        _organization.Assign(Partner, vice);
        _organization.Assign(Patrol, elsewhere);
        return (vice, elsewhere);
    }

    private async Task<Guid> IncidentByAsync(Guid user)
    {
        As(user, RoleNames.Officer);
        return await CreateIncidentAsync();
    }

    private async Task<bool> SeesAsync(Guid incidentId, Guid user, string role)
    {
        As(user, role);
        var byId = await Send(new GetIncidentByIdQuery(incidentId)) is not null;
        var listed = (await Send(new GetIncidentsPageQuery())).Page.Items.Any(i => i.Id == incidentId);
        Assert.Equal(byId, listed);
        return byId;
    }

    private async Task SetDefaultAsync(Guid unitId, string? category, string? reason, Guid by, IReadOnlySet<string> permissions)
    {
        ActAs(by, AgencyA);
        ActWith(permissions);
        await Send(new SetUnitDefaultRestrictionCommand(unitId, category, reason));
    }

    /// <summary>The Supervisor role, which holds record.restrict and restricted.sensitive, with restricted.internal added.</summary>
    private static IReadOnlySet<string> InternalAffairs =>
        RolePermissions.For(RoleNames.Supervisor).Append(Permissions.RestrictedInternal).ToHashSet(StringComparer.Ordinal);

    [Fact]
    public async Task A_record_created_by_a_member_of_a_unit_whose_records_are_Sensitive_carries_it_with_the_unit_on_its_list()
    {
        var (vice, _) = await UnitsAsync();
        await SetDefaultAsync(vice, RestrictionCategories.Sensitive, "Informants are named in these reports.", Supervisor,
            RolePermissions.For(RoleNames.Supervisor));

        var incidentId = await IncidentByAsync(Detective);

        // The unit's members see it through the unit on its list, and holders of restricted.sensitive by role; patrol does not.
        Assert.True(await SeesAsync(incidentId, Detective, RoleNames.Officer));
        Assert.True(await SeesAsync(incidentId, Partner, RoleNames.Officer));
        Assert.True(await SeesAsync(incidentId, Commander, RoleNames.Command));
        Assert.False(await SeesAsync(incidentId, Patrol, RoleNames.Officer));
        Assert.False(await SeesAsync(incidentId, Guid.NewGuid(), RoleNames.Records)); // restricted.juvenile only

        await using var db = CreateDb();
        Assert.Equal(RecordRestrictions.Sensitive, (await db.RestrictedRecords.SingleAsync(r => r.RecordId == incidentId)).Flags);
        var entry = await db.RecordRestrictionLedger.SingleAsync(r => r.RecordId == incidentId);
        // Applied by whoever set the unit's default: the decision was theirs, not the detective's.
        Assert.Equal((RecordRestrictions.Sensitive, Supervisor, "Default of unit Vice: Informants are named in these reports."),
            (entry.Flag, entry.AppliedBy, entry.Reason));
        var listed = await db.RecordAccessListEntries.SingleAsync(e => e.RecordId == incidentId);
        Assert.Equal((vice, (Guid?)null), (listed.UnitId!.Value, listed.UserId));

        // Each change has its row in the creating save, naming the category and the unit, and not the reason.
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.AggregateId == incidentId && (a.EventType == "RecordRestrictionApplied" || a.EventType == "RecordAccessListChanged"))
            .ToListAsync();
        var applied = Assert.Single(rows, r => r.EventType == "RecordRestrictionApplied");
        Assert.Contains("\"unitDefault\":true", applied.Payload);
        Assert.Contains(vice.ToString(), applied.Payload);
        Assert.Equal(Detective, applied.UserId);
        Assert.Contains(vice.ToString(), Assert.Single(rows, r => r.EventType == "RecordAccessListChanged").Payload);
        Assert.DoesNotContain("Informants", string.Concat(rows.Select(r => r.Message + r.Payload)));

        // The unit's own change is a Warning row naming the category, by the supervisor.
        var unitRow = await db.AuditLogReadModels.IgnoreQueryFilters()
            .SingleAsync(a => a.AggregateId == vice && a.ActionType == "DefaultRestriction");
        Assert.Equal(("Warning", Supervisor), (unitRow.Severity, unitRow.UserId));
        Assert.Contains("Vice's records are Sensitive from their creation", unitRow.Message);
    }

    [Fact]
    public async Task A_record_created_by_someone_outside_the_unit_or_with_no_unit_is_not_restricted()
    {
        var (vice, _) = await UnitsAsync();
        await SetDefaultAsync(vice, RestrictionCategories.Internal, "Complaints against officers.", Supervisor, InternalAffairs);

        var byPatrol = await IncidentByAsync(Patrol);
        var byUnassigned = await IncidentByAsync(UserA);

        Assert.True(await SeesAsync(byPatrol, Guid.NewGuid(), RoleNames.Officer));
        Assert.True(await SeesAsync(byUnassigned, Guid.NewGuid(), RoleNames.Officer));
        await using var db = CreateDb();
        Assert.False(await db.RestrictedRecords.AnyAsync(r => r.RecordId == byPatrol || r.RecordId == byUnassigned));
        Assert.False(await db.RecordRestrictionLedger.AnyAsync(r => r.RecordId == byPatrol || r.RecordId == byUnassigned));
    }

    [Fact]
    public async Task Internal_from_creation_reaches_citations_too_and_is_seen_only_by_the_unit_and_restricted_internal()
    {
        var (vice, _) = await UnitsAsync();
        await SetDefaultAsync(vice, RestrictionCategories.Internal, "Complaints against officers.", Supervisor, InternalAffairs);

        As(Detective, RoleNames.Officer);
        var number = await Send(new CreateCitationCommand("Speeding", TestAgencyTime.Now.AddHours(-1), []));

        await using var db = CreateDb();
        var citationId = await db.Citations.IgnoreQueryFilters().Where(c => c.RecordNumber == number).Select(c => c.Id).SingleAsync();
        Assert.Equal(RecordRestrictions.Internal, (await db.RestrictedRecords.SingleAsync(r => r.RecordId == citationId)).Flags);
        Assert.Equal(vice, (await db.RecordAccessListEntries.SingleAsync(e => e.RecordId == citationId)).UnitId);

        // A supervisor holds restricted.sensitive, not restricted.internal: the citation does not exist for them.
        As(Supervisor, RoleNames.Supervisor);
        Assert.Null(await Send(new Modules.Records.Application.Citations.Queries.GetCitationById.GetCitationByIdQuery(citationId)));
        As(Partner, RoleNames.Officer);
        Assert.NotNull(await Send(new Modules.Records.Application.Citations.Queries.GetCitationById.GetCitationByIdQuery(citationId)));
        As(Commander, RoleNames.Command);
        Assert.NotNull(await Send(new Modules.Records.Application.Citations.Queries.GetCitationById.GetCitationByIdQuery(citationId)));
    }

    [Fact]
    public async Task Clearing_the_default_stops_it_for_new_records_and_leaves_those_created_before_restricted()
    {
        var (vice, _) = await UnitsAsync();
        await SetDefaultAsync(vice, RestrictionCategories.Sensitive, "Informants.", Supervisor, RolePermissions.For(RoleNames.Supervisor));
        var before = await IncidentByAsync(Detective);

        await SetDefaultAsync(vice, null, "The unit no longer handles informants.", Supervisor, RolePermissions.For(RoleNames.Supervisor));
        var after = await IncidentByAsync(Detective);

        Assert.False(await SeesAsync(before, Patrol, RoleNames.Officer));
        Assert.True(await SeesAsync(after, Patrol, RoleNames.Officer));

        As(Supervisor, RoleNames.Supervisor);
        var unit = Assert.Single(await Send(new GetOrgUnitsQuery()), u => u.Id == vice);
        Assert.Null(unit.DefaultRestriction);
        await using var db = CreateDb();
        var stored = await db.OrgUnits.SingleAsync(u => u.Id == vice);
        Assert.Equal((RecordRestrictions.None, (string?)null), (stored.DefaultRestriction, stored.DefaultRestrictionReason));
    }

    [Fact]
    public async Task Nobody_sets_or_clears_a_default_of_a_category_they_do_not_hold_by_role()
    {
        var (vice, _) = await UnitsAsync();

        // A supervisor holds record.restrict and restricted.sensitive, not restricted.internal.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SetDefaultAsync(
            vice, RestrictionCategories.Internal, "Complaints.", Supervisor, RolePermissions.For(RoleNames.Supervisor)));
        // Command holds every restricted.* but not record.restrict; the administrator holds neither (D27).
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SetDefaultAsync(
            vice, RestrictionCategories.Sensitive, "Informants.", Commander, RolePermissions.For(RoleNames.Command)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SetDefaultAsync(
            vice, RestrictionCategories.Sensitive, "Informants.", Guid.NewGuid(), RolePermissions.For(RoleNames.Admin)));

        // Once Internal is set by someone who holds it, a supervisor may neither clear it nor replace it with Sensitive,
        // since either lets new records reach those Internal keeps out.
        await SetDefaultAsync(vice, RestrictionCategories.Internal, "Complaints.", Guid.NewGuid(), InternalAffairs);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SetDefaultAsync(
            vice, null, "No longer needed.", Supervisor, RolePermissions.For(RoleNames.Supervisor)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SetDefaultAsync(
            vice, RestrictionCategories.Sensitive, "Informants.", Supervisor, RolePermissions.For(RoleNames.Supervisor)));

        await using var db = CreateDb();
        Assert.Equal(RecordRestrictions.Internal, (await db.OrgUnits.SingleAsync(u => u.Id == vice)).DefaultRestriction);
    }

    [Fact]
    public async Task Setting_or_clearing_a_default_needs_a_reason_and_another_agencys_unit_is_not_found()
    {
        var (vice, _) = await UnitsAsync();

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => SetDefaultAsync(
            vice, RestrictionCategories.Sensitive, " ", Supervisor, RolePermissions.For(RoleNames.Supervisor)));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => SetDefaultAsync(
            vice, "Juvenile", "Because.", Supervisor, RolePermissions.For(RoleNames.Supervisor)));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => SetDefaultAsync(
            vice, null, null, Supervisor, RolePermissions.For(RoleNames.Supervisor)));

        ActAs(Supervisor, AgencyB);
        ActWith(RolePermissions.For(RoleNames.Supervisor));
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new SetUnitDefaultRestrictionCommand(vice, RestrictionCategories.Sensitive, "Not ours.")));
        Assert.Equal("Unit record not found.", refused.Message);
    }

    [Fact]
    public async Task Lifting_the_default_from_one_record_ends_its_list_as_for_any_restriction_a_person_applied()
    {
        var (vice, _) = await UnitsAsync();
        await SetDefaultAsync(vice, RestrictionCategories.Sensitive, "Informants.", Supervisor, RolePermissions.For(RoleNames.Supervisor));
        var incidentId = await IncidentByAsync(Detective);

        As(Supervisor, RoleNames.Supervisor);
        await Send(new LiftRecordRestrictionCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "No informant named."));

        Assert.True(await SeesAsync(incidentId, Patrol, RoleNames.Officer));
        await using var db = CreateDb();
        Assert.False(await db.RecordAccessListEntries.AnyAsync(e => e.RecordId == incidentId));
        Assert.False(await db.RestrictedRecords.AnyAsync(r => r.RecordId == incidentId));
    }

    [Fact]
    public async Task The_units_place_on_the_list_lets_its_members_past_its_own_category_only_never_past_a_juveniles()
    {
        var (vice, _) = await UnitsAsync();
        await SetDefaultAsync(vice, RestrictionCategories.Sensitive, "Informants.", Supervisor, RolePermissions.For(RoleNames.Supervisor));
        var clerk = Guid.NewGuid(); // a records clerk in the unit: restricted.juvenile, not restricted.sensitive
        _organization.Assign(clerk, vice);

        // The detective arrests a fifteen-year-old: the arrest is Juvenile and Sensitive from the save that creates it.
        As(Detective, RoleNames.Officer);
        var nameId = await CreateNameAsync("RIVERA", "JO" + Guid.NewGuid().ToString("N")[..6], DateTime.UtcNow.Date.AddYears(-15).AddDays(-10));
        var today = DateTime.UtcNow.Date;
        var number = await Send(new CreateArrestCommand(nameId, new DateTime(today.Year, today.Month, today.Day, 10, 0, 0, DateTimeKind.Unspecified).AddDays(-1),
            [], NextIncidentNumber("AR-")));
        Guid arrestId;
        await using (var db = CreateDb())
        {
            arrestId = await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == number).Select(a => a.Id).SingleAsync();
            Assert.Equal(RecordRestrictions.Juvenile | RecordRestrictions.Sensitive, (await db.RestrictedRecords.SingleAsync(r => r.RecordId == arrestId)).Flags);
            Assert.Equal((int)RecordRestrictions.Sensitive, (await db.RecordAccessListEntries.SingleAsync(e => e.RecordId == arrestId)).LimitedTo);
        }

        async Task<bool> SeesArrestAsync(Guid user, string role)
        {
            As(user, role);
            return await Send(new GetArrestByIdQuery(arrestId)) is not null;
        }

        // The unit's place lifts Sensitive, not Juvenile: an officer colleague does not see it, a clerk colleague who holds
        // restricted.juvenile does, and so do the arrest's author and holders of both categories.
        Assert.False(await SeesArrestAsync(Partner, RoleNames.Officer));
        Assert.True(await SeesArrestAsync(clerk, RoleNames.Records));
        Assert.False(await SeesArrestAsync(Guid.NewGuid(), RoleNames.Records)); // a clerk outside the unit lacks Sensitive
        Assert.True(await SeesArrestAsync(Detective, RoleNames.Officer));
        Assert.True(await SeesArrestAsync(Commander, RoleNames.Command));

        // The colleague's look is refused and recorded as one, not counted as qualified by the unit.
        As(Partner, RoleNames.Officer);
        Assert.Null(await Send(new GetArrestByIdQuery(arrestId)));
        await DrainRefusalChecksAsync();
        await using var after = CreateDb();
        Assert.True(await after.AuditLogReadModels.IgnoreQueryFilters()
            .AnyAsync(a => a.EventType == "RestrictedRecordRefused" && a.UserId == Partner && a.AggregateId == arrestId));

        // The restrictions view says what the unit's place lifts.
        As(Commander, RoleNames.Command);
        var view = await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Arrest, arrestId));
        Assert.Equal(["Sensitive"], Assert.Single(view!.Units).LimitedTo);

        // Nor does the audit viewer show the colleague the arrest's rows (were they given audit.read), and a save of theirs
        // that touches the arrest (here, linking it to their own report) gives them no part in it (D44).
        ActAs(Partner, AgencyA);
        ActWith(RolePermissions.For(RoleNames.Officer).Append(Permissions.AuditRead).ToHashSet(StringComparer.Ordinal));
        var rows = (await Send(new Modules.Records.Application.Admin.Queries.GetAuditLogs.GetJurisdictionAuditLogsQuery(
            new Modules.Records.Application.Admin.Queries.GetAuditLogs.AuditLogSearchRequest(PageSize: 200)))).Items
            .Where(r => r.AggregateId == arrestId).ToList();
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.True(r.RecordRestricted, r.ActionType));

        var partnersReport = await IncidentByAsync(Partner);
        await using (var db = CreateDb())
        {
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, partnersReport, arrestId, Partner));
            await db.SaveChangesAsync();
        }
        await using (var db = CreateDb())
            Assert.False(await db.RecordAccessGrants.AnyAsync(g => g.RecordId == arrestId && g.UserId == Partner));
        Assert.False(await SeesArrestAsync(Partner, RoleNames.Officer));
    }

    [Fact]
    public async Task Setting_the_list_keeps_the_units_place_limited_while_it_stays_and_naming_it_again_opens_every_category()
    {
        var (vice, _) = await UnitsAsync();
        await SetDefaultAsync(vice, RestrictionCategories.Sensitive, "Informants.", Supervisor, RolePermissions.For(RoleNames.Supervisor));
        var incidentId = await IncidentByAsync(Detective);
        UserAgencies[Partner] = AgencyA;

        async Task<int?> LimitAsync()
        {
            await using var db = CreateDb();
            return (await db.RecordAccessListEntries.SingleAsync(e => e.RecordId == incidentId && e.UnitId == vice)).LimitedTo;
        }

        // A supervisor adds a user and keeps the unit: the unit's place still lifts Sensitive only.
        As(Supervisor, RoleNames.Supervisor);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Partner], [vice]));
        Assert.Equal((int)RecordRestrictions.Sensitive, await LimitAsync());

        // Taken off and named again by a holder of every category the record carries, it is a person's entry.
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Partner], []));
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Partner], [vice]));
        Assert.Null(await LimitAsync());
    }

    [Fact]
    public async Task Lifting_the_units_category_ends_its_place_so_the_list_does_not_name_a_mark_lifted_before()
    {
        var (vice, _) = await UnitsAsync();
        await SetDefaultAsync(vice, RestrictionCategories.Internal, "Complaints against officers.", Supervisor, InternalAffairs);
        var incidentId = await IncidentByAsync(Detective);
        ActAs(Commander, AgencyA);
        ActWith(InternalAffairs);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "Names an informant."));
        await Send(new LiftRecordRestrictionCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Internal, "Not a complaint."));

        // A supervisor who opens Sensitive records, and never knew of the other mark, manages the list as it is now.
        As(Guid.NewGuid(), RoleNames.Supervisor);
        var told = (await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, incidentId)))!;
        Assert.Equal(RestrictionCategories.Sensitive, Assert.Single(told.Ledger).Category);
        Assert.Equal(Commander, Assert.Single(told.Users).UserId);
        Assert.Empty(told.Units);
        Assert.DoesNotContain("Internal", System.Text.Json.JsonSerializer.Serialize(told));

        await using var db = CreateDb();
        var ended = Assert.Single(await db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.AggregateId == incidentId && a.EventType == "RecordAccessListChanged" && a.UserId == Commander).ToListAsync(),
            a => a.Message.Contains("ended with it"));
        Assert.Contains($"\"unitsRemoved\":[\"{vice}\"]", ended.Payload);
    }

    /// <summary>Who is assigned where today: a primary unit, which new records are stamped with, and the units it covers.</summary>
    private sealed class Organizations : IUserOrganization
    {
        private readonly Dictionary<Guid, Guid> _primary = [];

        public void Assign(Guid userId, Guid unitId) => _primary[userId] = unitId;

        public UserOrganization For(Guid agencyId, Guid userId) => For(agencyId, userId, TodayIn(agencyId));

        public UserOrganization For(Guid agencyId, Guid userId, DateOnly on)
        {
            if (!_primary.TryGetValue(userId, out var unit))
                return UserOrganization.Unassigned(agencyId, userId, on);
            var set = new HashSet<Guid> { unit };
            return new UserOrganization(agencyId, userId, on, unit, set, new HashSet<Guid>(), set, new HashSet<Guid>(), set, set);
        }

        public DateOnly TodayIn(Guid agencyId) => DateOnly.FromDateTime(DateTime.UtcNow);

        public void Invalidate(Guid agencyId) { }
    }
}
