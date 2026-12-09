using FluentValidation;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Restrictions;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.3, PR 4c: Sensitive and Internal applied and lifted by a person through the ledger, and the access list
/// (users, and units that cover their members and the units beneath), as the four kinds of reader see them.
/// </summary>
public sealed class RecordRestrictionLedgerTests : MasterIndexHarness
{
    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid Supervisor = Guid.NewGuid();
    private static readonly Guid Commander = Guid.NewGuid();
    private static readonly Guid Listed = Guid.NewGuid();
    private static readonly Guid Member = Guid.NewGuid();

    private readonly Organizations _organization = new();

    protected override void ConfigureServices(IServiceCollection services) =>
        services.AddSingleton<IUserOrganization>(_organization);

    private void As(Guid user, string role)
    {
        ActAs(user, AgencyA);
        ActWith(RolePermissions.For(role));
    }

    /// <summary>UserA's open incident; UserA is its author.</summary>
    private async Task<Guid> IncidentAsync()
    {
        As(UserA, RoleNames.Officer);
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

    private async Task RestrictAsync(Guid incidentId, string category, Guid by = default)
    {
        As(by == Guid.Empty ? Supervisor : by, RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, category, "Officer-involved shooting."));
    }

    [Fact]
    public async Task Sensitive_applied_by_a_supervisor_hides_the_record_from_those_who_do_not_qualify_and_lifting_shows_it_again()
    {
        var incidentId = await IncidentAsync();
        Assert.True(await SeesAsync(incidentId, Officer, RoleNames.Officer));

        // The supervisor sees it as its author's colleague, applies Sensitive and is put on its access list.
        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);

        Assert.False(await SeesAsync(incidentId, Officer, RoleNames.Officer));
        Assert.False(await SeesAsync(incidentId, Officer, RoleNames.Records)); // restricted.juvenile only
        Assert.True(await SeesAsync(incidentId, UserA, RoleNames.Officer)); // the author
        Assert.True(await SeesAsync(incidentId, Commander, RoleNames.Command)); // restricted.sensitive
        Assert.True(await SeesAsync(incidentId, Supervisor, RoleNames.Supervisor));

        await using (var db = CreateDb())
        {
            var row = await db.RestrictedRecords.SingleAsync(r => r.RecordId == incidentId);
            Assert.Equal(RecordRestrictions.Sensitive, row.Flags);
            var grant = await db.RecordAccessGrants.SingleAsync(g => g.RecordId == incidentId && g.Reason == RecordAccessReason.AccessList);
            Assert.Equal(Supervisor, grant.UserId);
            var audit = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.AggregateId == incidentId && a.EventType == "RecordRestrictionApplied");
            Assert.Equal("Change", audit.Category);
            Assert.Equal(Supervisor, audit.UserId);
            Assert.DoesNotContain("shooting", audit.Payload + audit.Message, StringComparison.OrdinalIgnoreCase);
        }

        As(Supervisor, RoleNames.Supervisor);
        await Send(new LiftRecordRestrictionCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "Review closed."));
        Assert.True(await SeesAsync(incidentId, Officer, RoleNames.Officer));

        As(Supervisor, RoleNames.Supervisor);
        var view = await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, incidentId));
        Assert.NotNull(view);
        Assert.Empty(view!.Categories);
        var entry = Assert.Single(view.Ledger);
        Assert.Equal(("Sensitive", "Officer-involved shooting.", "Review closed."), (entry.Category, entry.Reason, entry.LiftReason));
        Assert.Equal(Supervisor, entry.LiftedBy);
        Assert.Empty(view.Users); // the list ended with the last restriction
        Assert.True(view.CanRestrict);

        await using var after = CreateDb();
        Assert.False(await after.RestrictedRecords.AnyAsync(r => r.RecordId == incidentId));
        Assert.True(await after.AuditLogReadModels.IgnoreQueryFilters().AnyAsync(a => a.AggregateId == incidentId && a.EventType == "RecordRestrictionLifted"));
    }

    [Fact]
    public async Task Internal_is_seen_by_holders_of_restricted_internal_only_and_survives_later_saves_and_a_rebuild()
    {
        var incidentId = await IncidentAsync();
        await RestrictAsync(incidentId, RestrictionCategories.Internal);

        Assert.True(await SeesAsync(incidentId, Commander, RoleNames.Command));
        Assert.False(await SeesAsync(incidentId, Guid.NewGuid(), RoleNames.Supervisor)); // restricted.sensitive, not internal
        Assert.False(await SeesAsync(incidentId, Officer, RoleNames.Officer));

        // A later save that recomputes the record's flags keeps the ledger's category, and so does the rebuild.
        await using (var db = CreateDb())
        {
            var stamps = (await db.RestrictedRecords.SingleAsync(r => r.RecordId == incidentId)).Flags;
            Assert.Equal(RecordRestrictions.Internal, stamps);
        }
        ActAs(Guid.Empty, Guid.Empty);
        await using (var db = CreateDb())
            await new RecordRestrictionMaintenance(db).RecomputeAsync(null, CancellationToken.None);
        await using (var db = CreateDb())
        {
            Assert.Equal(RecordRestrictions.Internal, (await db.RestrictedRecords.SingleAsync(r => r.RecordId == incidentId)).Flags);
            Assert.True(await db.RecordAccessGrants.AnyAsync(g => g.RecordId == incidentId && g.UserId == Supervisor && g.Reason == RecordAccessReason.AccessList));
        }
        Assert.False(await SeesAsync(incidentId, Officer, RoleNames.Officer));
        Assert.True(await SeesAsync(incidentId, Supervisor, RoleNames.Supervisor));
    }

    [Fact]
    public async Task A_rebuild_restores_an_access_list_grant_that_went_missing_and_ends_one_for_a_user_taken_off()
    {
        var incidentId = await IncidentAsync();
        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);
        await using (var db = CreateDb())
        {
            db.Set<RecordAccessGrant>().Remove(await db.Set<RecordAccessGrant>().SingleAsync(g => g.RecordId == incidentId && g.Reason == RecordAccessReason.AccessList));
            db.Set<RecordAccessGrant>().Add(new RecordAccessGrant(JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, incidentId, Officer, RecordAccessReason.AccessList, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        ActAs(Guid.Empty, Guid.Empty);
        await using (var db = CreateDb())
            await new RecordRestrictionMaintenance(db).RecomputeAsync(null, CancellationToken.None);

        await using var after = CreateDb();
        var listed = await after.RecordAccessGrants.Where(g => g.RecordId == incidentId && g.Reason == RecordAccessReason.AccessList).Select(g => g.UserId).ToListAsync();
        Assert.Equal([Supervisor], listed);
    }

    [Fact]
    public async Task The_access_list_shows_the_record_to_a_user_on_it_and_to_members_of_a_unit_on_it_or_beneath_it()
    {
        var incidentId = await IncidentAsync();
        Guid division, squad, other;
        await using (var db = CreateDb())
        {
            var top = OrgUnit.Create(JurisdictionId, AgencyA, "Investigations", "INV", OrgUnitKind.Division, null, null);
            var child = OrgUnit.Create(JurisdictionId, AgencyA, "Crimes Against Persons", "CAP", OrgUnitKind.Unit, null, top);
            var elsewhere = OrgUnit.Create(JurisdictionId, AgencyA, "Patrol", "PAT", OrgUnitKind.Division, null, null);
            db.OrgUnits.AddRange(top, child, elsewhere);
            await db.SaveChangesAsync();
            (division, squad, other) = (top.Id, child.Id, elsewhere.Id);
        }
        UserAgencies[Listed] = AgencyA;

        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);
        As(Supervisor, RoleNames.Supervisor);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Listed], [division]));

        // A member of a unit beneath the listed division is covered; a member of another division is not.
        _organization.Covering[Member] = [squad, division];
        var outsider = Guid.NewGuid();
        _organization.Covering[outsider] = [other];
        Assert.True(await SeesAsync(incidentId, Listed, RoleNames.Officer));
        Assert.True(await SeesAsync(incidentId, Member, RoleNames.Officer));
        Assert.False(await SeesAsync(incidentId, outsider, RoleNames.Officer));
        // The supervisor took themselves off the list; restricted.sensitive still qualifies them.
        Assert.True(await SeesAsync(incidentId, Supervisor, RoleNames.Supervisor));
        await using (var db = CreateDb())
            Assert.False(await db.RecordAccessGrants.AnyAsync(g => g.RecordId == incidentId && g.UserId == Supervisor && g.Reason == RecordAccessReason.AccessList));

        // Taking them off hides it again.
        As(Commander, RoleNames.Command);
        Assert.NotNull(await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, incidentId)));
        ActWith(RolePermissions.For(RoleNames.Command).Append(Permissions.RecordRestrict).ToHashSet(StringComparer.Ordinal));
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [], []));
        Assert.False(await SeesAsync(incidentId, Listed, RoleNames.Officer));
        Assert.False(await SeesAsync(incidentId, Member, RoleNames.Officer));

        await using var after = CreateDb();
        var changes = await after.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.AggregateId == incidentId && a.EventType == "RecordAccessListChanged").CountAsync();
        Assert.Equal(3, changes); // the supervisor added on marking it, the list set, the list emptied
    }

    [Fact]
    public async Task A_user_who_sees_a_record_through_a_unit_on_its_list_and_works_on_it_keeps_it_as_a_contributor()
    {
        var incidentId = await IncidentAsync();
        Guid unit;
        await using (var db = CreateDb())
        {
            var squad = OrgUnit.Create(JurisdictionId, AgencyA, "Fraud", "FRD", OrgUnitKind.Unit, null, null);
            db.OrgUnits.Add(squad);
            await db.SaveChangesAsync();
            unit = squad.Id;
        }
        UserAgencies[Supervisor] = AgencyA;
        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);
        As(Supervisor, RoleNames.Supervisor);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Supervisor], [unit]));

        var worker = Guid.NewGuid();
        _organization.Covering[worker] = [unit];
        Assert.True(await SeesAsync(incidentId, worker, RoleNames.Officer));
        As(worker, RoleNames.Officer);
        var nameId = await CreateNameAsync("CONTACT", "LEE" + Guid.NewGuid().ToString("N")[..6], DateTime.UtcNow.Date.AddYears(-50));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));

        await using (var db = CreateDb())
            Assert.True(await db.RecordAccessGrants.AnyAsync(g => g.RecordId == incidentId && g.UserId == worker && g.Reason == RecordAccessReason.Contributor));
        // The unit leaves the list; the work they did keeps the record theirs.
        As(Supervisor, RoleNames.Supervisor);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Supervisor], []));
        Assert.True(await SeesAsync(incidentId, worker, RoleNames.Officer));
    }

    [Fact]
    public async Task An_access_list_takes_only_the_agencys_own_users_and_active_units()
    {
        var incidentId = await IncidentAsync();
        UserAgencies[Listed] = AgencyB;
        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);
        As(Supervisor, RoleNames.Supervisor);
        await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Listed], [])));
        await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [], [Guid.NewGuid()])));
    }

    [Fact]
    public async Task A_record_its_user_cannot_see_cannot_be_restricted_lifted_or_listed_and_reads_as_not_found()
    {
        var incidentId = await IncidentAsync();
        await RestrictAsync(incidentId, RestrictionCategories.Internal);

        // A second supervisor, who holds record.restrict but not restricted.internal and is not on the list.
        var other = Guid.NewGuid();
        As(other, RoleNames.Supervisor);
        Assert.Null(await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, incidentId)));
        var lift = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new LiftRecordRestrictionCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Internal, "Not mine to lift.")));
        Assert.Contains("not found", lift.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [other], [])));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "Also sensitive.")));

        // Another agency's record is not found either.
        As(Supervisor, RoleNames.Supervisor);
        ActAs(Supervisor, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "Wrong agency.")));
    }

    [Fact]
    public async Task Applying_a_category_twice_lifting_one_not_applied_and_Juvenile_or_Sealed_by_hand_are_refused()
    {
        var incidentId = await IncidentAsync();
        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);

        As(Supervisor, RoleNames.Supervisor);
        var twice = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "Again.")));
        Assert.Equal(RecordRestriction.AlreadyAppliedCode, twice.Code);
        await Send(new LiftRecordRestrictionCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "Done."));
        var notApplied = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new LiftRecordRestrictionCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "Not applied.")));
        Assert.Equal(RecordRestriction.NotAppliedCode, notApplied.Code);
        foreach (var category in new[] { "Juvenile", "Sealed", "" })
            await Assert.ThrowsAsync<ValidationException>(() =>
                Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, category, "By hand.")));
        await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Internal, " ")));

        // An officer does not hold record.restrict.
        As(UserA, RoleNames.Officer);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Internal, "Author.")));
    }

    [Fact]
    public async Task The_audit_viewer_withholds_the_text_of_rows_about_a_restricted_record_from_a_reader_who_may_not_see_it()
    {
        var incidentId = await IncidentAsync();
        // A person linked to the report: the link's row is not typed Incident, and names the report only in its payload.
        var nameId = await CreateNameAsync("WITNESS", "PAT" + Guid.NewGuid().ToString("N")[..6], DateTime.UtcNow.Date.AddYears(-40));
        var witness = await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, witness));
        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);

        // Every row that names the report, by its subject or in its payload, as a reader who sees it in full finds them.
        As(Commander, RoleNames.Command);
        var naming = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items
            .Where(r => r.AggregateId == incidentId || r.Payload.Contains(incidentId.ToString(), StringComparison.OrdinalIgnoreCase))
            .Select(r => r.Id)
            .ToHashSet();
        Assert.NotEmpty(naming);
        As(Guid.NewGuid(), RoleNames.Admin);
        var all = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items;
        Assert.All(all.Where(r => naming.Contains(r.Id)), r => Assert.True(r.RecordRestricted, r.ActionType));
        Assert.Contains(all, r => naming.Contains(r.Id) && r.AggregateId != incidentId); // the link's own row is among them
        var byId = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(SearchText: incidentId.ToString(), FromUtc: DateTime.UtcNow.AddDays(-15), ToUtc: DateTime.UtcNow.AddDays(15), PageSize: 200)))).Items;
        Assert.DoesNotContain(byId, r => naming.Contains(r.Id));

        async Task<IReadOnlyList<AuditLogEntryDto>> RowsAsync(Guid user, string role, string? text = null)
        {
            As(user, role);
            var result = await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(SearchText: text, FromUtc: DateTime.UtcNow.AddDays(-15), ToUtc: DateTime.UtcNow.AddDays(15), PageSize: 200)));
            return result.Items.Where(r => r.AggregateId == incidentId).ToList();
        }

        // An administrator reads the audit trail but holds no restricted.sensitive: who did what to which record, and no more.
        var admin = await RowsAsync(Guid.NewGuid(), RoleNames.Admin);
        Assert.NotEmpty(admin);
        Assert.All(admin, r =>
        {
            Assert.True(r.RecordRestricted);
            Assert.Equal(AuditLogQueryExecutor.RestrictedMessage, r.Message);
            Assert.Equal(string.Empty, r.Payload);
            Assert.Null(r.NavigationUrl);
        });
        Assert.Contains(admin, r => r.ActionType == "RecordRestrictionApplied" && r.RecordNumber is not null && r.UserId == Supervisor);
        // Nor does a search for its words find it.
        Assert.Empty(await RowsAsync(Guid.NewGuid(), RoleNames.Admin, "marked Sensitive"));

        // Command qualifies, and reads the rows in full.
        var command = await RowsAsync(Commander, RoleNames.Command);
        Assert.All(command, r => Assert.False(r.RecordRestricted));
        Assert.Contains(command, r => r.Message.Contains("marked Sensitive"));
        Assert.NotEmpty(await RowsAsync(Commander, RoleNames.Command, "marked Sensitive"));

        // Lifted, the rows read in full for the administrator too.
        As(Supervisor, RoleNames.Supervisor);
        await Send(new LiftRecordRestrictionCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "Done."));
        Assert.All(await RowsAsync(Guid.NewGuid(), RoleNames.Admin), r => Assert.False(r.RecordRestricted));
    }

    [Fact]
    public async Task Nobody_lifts_a_category_or_sets_a_list_beyond_what_they_hold_and_a_list_ends_with_the_last_restriction()
    {
        var incidentId = await IncidentAsync();
        var noList = await Assert.ThrowsAsync<DomainException>(() =>
            AsSupervisorSend(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Supervisor], [])));
        Assert.Equal("record.access-list.not-restricted", noList.Code);

        // A supervisor marks it Internal, which they do not hold: they stay on the list, but may not lift it or set the list,
        // and the read says so rather than offer what would be refused.
        await RestrictAsync(incidentId, RestrictionCategories.Internal);
        As(Supervisor, RoleNames.Supervisor);
        var advice = await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, incidentId));
        Assert.False(advice!.CanRestrict);
        Assert.Empty(advice.CanLift);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => AsSupervisorSend(
            new LiftRecordRestrictionCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Internal, "Mine to lift?")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => AsSupervisorSend(
            new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Supervisor, Listed], [])));

        // The author sees it through their part in it, which is not a permission: with record.restrict they still may not
        // mark it further or name who else sees it.
        ActAs(UserA, AgencyA);
        ActWith(RolePermissions.For(RoleNames.Officer).Append(Permissions.RecordRestrict).ToHashSet(StringComparer.Ordinal));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "Also.")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [UserA], [])));

        // A holder of both lifts it; it was the last, so its list ends and nobody keeps a place on it.
        UserAgencies[Listed] = AgencyA;
        UserAgencies[Supervisor] = AgencyA;
        var both = RolePermissions.For(RoleNames.Command).Append(Permissions.RecordRestrict).ToHashSet(StringComparer.Ordinal);
        ActAs(Commander, AgencyA);
        ActWith(both);
        var holder = await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, incidentId));
        Assert.True(holder!.CanRestrict);
        Assert.Equal([RestrictionCategories.Internal], holder.CanLift);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Supervisor, Listed], []));
        await Send(new LiftRecordRestrictionCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Internal, "Closed."));
        await using var db = CreateDb();
        Assert.False(await db.RecordAccessListEntries.AnyAsync(e => e.RecordId == incidentId));
        Assert.False(await db.RecordAccessGrants.AnyAsync(g => g.RecordId == incidentId && g.Reason == RecordAccessReason.AccessList));
    }

    private async Task AsSupervisorSend(MediatR.IRequest request)
    {
        As(Supervisor, RoleNames.Supervisor);
        await Send(request);
    }

    [Fact]
    public async Task Two_saves_stamping_the_same_restriction_row_at_once_are_answered_as_a_conflict()
    {
        var incidentId = await IncidentAsync();
        await using var db = CreateDb();
        db.Set<RecordRestriction>().Add(RecordRestriction.Apply(JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, incidentId,
            RecordRestrictions.Sensitive, "First.", Supervisor, DateTime.UtcNow));
        db.Set<RecordRestriction>().Add(RecordRestriction.Apply(JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, incidentId,
            RecordRestrictions.Sensitive, "Second, at the same moment.", Commander, DateTime.UtcNow));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
    }

    /// <summary>Who each user's units cover today, as the test sets it: their units and every unit above them.</summary>
    private sealed class Organizations : IUserOrganization
    {
        public Dictionary<Guid, Guid[]> Covering { get; } = [];

        public UserOrganization For(Guid agencyId, Guid userId) => For(agencyId, userId, TodayIn(agencyId));

        public UserOrganization For(Guid agencyId, Guid userId, DateOnly on)
        {
            if (!Covering.TryGetValue(userId, out var units))
                return UserOrganization.Unassigned(agencyId, userId, on);
            var set = new HashSet<Guid>(units);
            return new UserOrganization(agencyId, userId, on, null, set, new HashSet<Guid>(), set, new HashSet<Guid>(), set, set);
        }

        public DateOnly TodayIn(Guid agencyId) => DateOnly.FromDateTime(DateTime.UtcNow);

        public void Invalidate(Guid agencyId) { }
    }
}
