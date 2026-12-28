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
    private static readonly Guid Affairs = Guid.NewGuid();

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

    [Fact]
    public async Task Who_only_took_part_in_a_record_is_told_it_is_marked_and_not_why_by_whom_or_who_else_may_look()
    {
        var incidentId = await IncidentAsync();
        UserNames[Affairs] = "Ida Affairs";
        UserNames[Supervisor] = "Sam Supervisor";
        UserAgencies[Affairs] = UserAgencies[Listed] = AgencyA;
        As(Affairs, RoleNames.InternalAffairs);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Internal, "Complaint against the reporting officer."));
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Affairs, Listed], []));

        // Its author still opens it, and so does the officer named on its list: neither by a role that opens Internal records.
        foreach (var (reader, role) in new[] { (UserA, RoleNames.Officer), (Listed, RoleNames.Officer), (UserA, RoleNames.Supervisor) })
        {
            As(reader, role);
            var told = (await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, incidentId)))!;
            Assert.Equal([RestrictionCategories.Internal], told.Categories);
            Assert.Empty(told.Ledger);
            Assert.Empty(told.Users);
            Assert.Empty(told.Units);
            Assert.True(told.DetailsWithheld);
            Assert.False(told.CanRestrict);
            Assert.Empty(told.CanLift);
            Assert.DoesNotContain("Ida", System.Text.Json.JsonSerializer.Serialize(told));
        }

        // A role that opens Internal records is told everything, whether or not it may change it.
        foreach (var (reader, role) in new[] { (Affairs, RoleNames.InternalAffairs), (Commander, RoleNames.Command) })
        {
            As(reader, role);
            var told = (await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, incidentId)))!;
            Assert.Equal(("Complaint against the reporting officer.", "Ida Affairs"), (Assert.Single(told.Ledger).Reason, told.Ledger[0].AppliedByName));
            Assert.Equal(new[] { Affairs, Listed }.Order(), told.Users.Select(u => u.UserId).Order());
            Assert.False(told.DetailsWithheld);
        }

        // Lifted, it is open to everybody again, and its author is not told that it was ever marked.
        As(Affairs, RoleNames.InternalAffairs);
        await Send(new LiftRecordRestrictionCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Internal, "Not sustained."));
        As(UserA, RoleNames.Officer);
        var after = (await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, incidentId)))!;
        Assert.Empty(after.Categories);
        Assert.Empty(after.Ledger);
        Assert.False(after.DetailsWithheld);
        As(Commander, RoleNames.Command);
        Assert.Equal("Not sustained.", Assert.Single((await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, incidentId)))!.Ledger).LiftReason);
    }

    [Fact]
    public async Task Each_mark_is_told_to_the_roles_that_open_its_kind_and_to_whoever_put_it_on()
    {
        var incidentId = await IncidentAsync();
        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);
        // The supervisor holds restricted.sensitive, not restricted.internal, and marks it Internal as well.
        await RestrictAsync(incidentId, RestrictionCategories.Internal);
        As(Supervisor, RoleNames.Supervisor);
        var own = (await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, incidentId)))!;
        Assert.Equal([RestrictionCategories.Sensitive, RestrictionCategories.Internal], own.Ledger.Select(l => l.Category));
        Assert.Empty(own.Users); // who else opens an Internal record is for the roles that open them
        Assert.True(own.DetailsWithheld);

        // Another supervisor, on its list, is told of the Sensitive mark in full and of the Internal one only that it is there.
        UserAgencies[Listed] = AgencyA;
        ActAs(Commander, AgencyA);
        ActWith(RolePermissions.For(RoleNames.Command).Append(Permissions.RecordRestrict).ToHashSet(StringComparer.Ordinal));
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Listed], []));
        As(Listed, RoleNames.Supervisor);
        var other = (await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, incidentId)))!;
        Assert.Equal([RestrictionCategories.Sensitive, RestrictionCategories.Internal], other.Categories);
        Assert.Equal(RestrictionCategories.Sensitive, Assert.Single(other.Ledger).Category);
        Assert.Equal([RestrictionCategories.Sensitive], other.CanLift);
        Assert.Empty(other.Users);
        Assert.True(other.DetailsWithheld);

        // Whoever lifted a mark is still told of it once their role no longer opens its kind; the one on the list never was.
        As(Affairs, RoleNames.InternalAffairs);
        await Send(new LiftRecordRestrictionCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Internal, "Not sustained."));
        As(Affairs, RoleNames.Supervisor);
        Assert.Equal([RestrictionCategories.Sensitive, RestrictionCategories.Internal],
            (await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, incidentId)))!.Ledger.Select(l => l.Category));
        // Whoever put it on keeps what they wrote, and is not told who lifted it or why.
        UserNames[Affairs] = "Ida Affairs";
        As(Supervisor, RoleNames.Supervisor);
        var marker = (await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, incidentId)))!;
        var theirs = Assert.Single(marker.Ledger, l => l.Category == RestrictionCategories.Internal);
        Assert.Equal(("Officer-involved shooting.", null, null, null), (theirs.Reason, theirs.LiftedBy, theirs.LiftedByName, theirs.LiftReason));
        Assert.NotNull(theirs.LiftedAtUtc);
        As(Listed, RoleNames.Supervisor);
        var since = (await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, incidentId)))!;
        Assert.Equal(RestrictionCategories.Sensitive, Assert.Single(since.Ledger).Category);
        Assert.False(since.DetailsWithheld);
    }

    [Fact]
    public async Task The_list_is_for_whose_role_opens_the_marks_people_put_on_whether_or_not_it_opens_the_others()
    {
        var incidentId = await IncidentAsync();
        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);
        await using (var db = CreateDb())
        {
            var carried = await db.RestrictedRecords.IgnoreQueryFilters().SingleAsync(r => r.RecordId == incidentId);
            db.Entry(carried).Property(r => r.Restrictions).CurrentValue |= (int)RecordRestrictions.Juvenile;
            await db.SaveChangesAsync();
        }

        // Its author, now in a role that opens Sensitive records and not juvenile ones.
        ActAs(UserA, AgencyA);
        ActWith(RolePermissions.For(RoleNames.Officer).Append(Permissions.RestrictedSensitive).ToHashSet(StringComparer.Ordinal));
        var told = (await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, incidentId)))!;
        Assert.Equal(["Juvenile", RestrictionCategories.Sensitive], told.Categories);
        Assert.Equal(Supervisor, Assert.Single(told.Users).UserId);
        Assert.Single(told.Ledger);
        Assert.False(told.DetailsWithheld);
    }

    [Fact]
    public async Task A_list_changed_since_it_was_read_is_not_replaced_so_nobody_taken_off_comes_back()
    {
        var incidentId = await IncidentAsync();
        UserAgencies[Listed] = UserAgencies[Member] = UserAgencies[Supervisor] = AgencyA;
        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);
        Task SetAsync(Guid[] to, Guid[]? from, Guid[]? fromUnits = null) =>
            AsSupervisorSend(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, to, [], from, fromUnits));
        async Task<IEnumerable<Guid>> ListAsync()
        {
            As(Supervisor, RoleNames.Supervisor);
            return (await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, incidentId)))!.Users.Select(u => u.UserId).Order();
        }

        await SetAsync([Supervisor, Listed], [Supervisor], []);
        await SetAsync([Supervisor], [Listed, Supervisor], []); // Listed is taken off, in one window

        // Another window still holds the list with them on it.
        foreach (var refused in new[] { () => SetAsync([Supervisor, Listed, Member], [Supervisor, Listed], []), () => SetAsync([Supervisor, Member], [Supervisor], [Guid.NewGuid()]) })
            Assert.Equal(RecordAccessListCodes.Changed, (await Assert.ThrowsAsync<DomainException>(refused)).Code);
        Assert.Equal([Supervisor], await ListAsync());

        await SetAsync([Supervisor, Member], [Supervisor], []);
        Assert.Equal(new[] { Supervisor, Member }.Order(), await ListAsync());
    }

    [Fact]
    public async Task The_marks_of_a_record_are_told_to_whoever_opens_it_with_whether_they_may_mark_it()
    {
        var incidentId = await IncidentAsync();
        async Task<RecordRestrictionMarksDto?> MarksAsync(Guid reader, string role)
        {
            As(reader, role);
            return await Send(new GetRecordRestrictionMarksQuery(RestrictableRecordTypes.Incident, incidentId));
        }

        Assert.Equal((0, true), ((await MarksAsync(Supervisor, RoleNames.Supervisor))!.Categories.Count, (await MarksAsync(Supervisor, RoleNames.Supervisor))!.CanRestrict));
        Assert.False((await MarksAsync(Officer, RoleNames.Officer))!.CanRestrict);

        await RestrictAsync(incidentId, RestrictionCategories.Internal);
        Assert.Null(await MarksAsync(Officer, RoleNames.Officer));
        Assert.Null(await MarksAsync(Guid.NewGuid(), RoleNames.Supervisor));
        foreach (var (reader, role) in new[] { (UserA, RoleNames.Officer), (Supervisor, RoleNames.Supervisor), (Commander, RoleNames.Command) })
        {
            var marks = (await MarksAsync(reader, role))!;
            Assert.Equal([RestrictionCategories.Internal], marks.Categories);
            Assert.False(marks.CanRestrict); // no record.restrict, or no restricted.internal
        }
        Assert.True((await MarksAsync(Affairs, RoleNames.InternalAffairs))!.CanRestrict);
        await Assert.ThrowsAsync<ValidationException>(() => Send(new GetRecordRestrictionMarksQuery("Case", incidentId)));
    }

    [Fact]
    public async Task An_access_list_that_names_somebody_who_left_or_a_unit_since_closed_says_whom_to_take_off()
    {
        var incidentId = await IncidentAsync();
        Guid unit;
        await using (var db = CreateDb())
        {
            var squad = OrgUnit.Create(JurisdictionId, AgencyA, "Burglary", "BUR", OrgUnitKind.Unit, null, null);
            db.OrgUnits.Add(squad);
            await db.SaveChangesAsync();
            unit = squad.Id;
        }
        UserNames[Listed] = "Lee Listed";
        UserAgencies[Listed] = UserAgencies[Supervisor] = AgencyA;
        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);
        As(Supervisor, RoleNames.Supervisor);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Supervisor, Listed], [unit]));

        UserAgencies[Listed] = AgencyB;
        await using (var db = CreateDb())
        {
            (await db.OrgUnits.SingleAsync(u => u.Id == unit)).Deactivate(hasActiveChildren: false, hasCurrentOrFutureAssignments: false);
            await db.SaveChangesAsync();
        }
        As(Supervisor, RoleNames.Supervisor);
        var stranger = Guid.NewGuid();
        UserNames[stranger] = "Sid Stranger";
        var refused = await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Supervisor, Listed, stranger], [unit])));
        Assert.Equal(
            ["Burglary is no longer an active unit. Take it off the list.", "Choose users of your agency.", "Lee Listed is no longer a user of your agency. Take them off the list."],
            refused.Errors.Select(e => e.ErrorMessage).Order(StringComparer.Ordinal));
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Supervisor], []));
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
