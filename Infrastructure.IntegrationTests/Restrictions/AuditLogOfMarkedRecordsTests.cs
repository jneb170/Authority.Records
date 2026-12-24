using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;
using Modules.Records.Domain.Entities.Organization;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.3, PR 4c: what the audit log says of who marked a record Sensitive or Internal, and who else may open it. Somebody who took part
/// in the record and whose role does not open such records is not told, as its own screen does not tell them; everybody else still reads who did
/// it and when, never what the entry says.
/// </summary>
public sealed class AuditLogOfMarkedRecordsTests : AuditLogOfRecordsHarness
{
    private static readonly Guid Commander = Guid.NewGuid();
    private static readonly Guid Holder = Guid.NewGuid();
    private static readonly Guid Listed = Guid.NewGuid();
    private static readonly Guid Outsider = Guid.NewGuid();

    /// <summary>The rows written about who may open a record, and those only a marked one gets.</summary>
    private static readonly string[] AboutAccess =
    [
        "RecordRestrictionApplied", "RecordRestrictionLifted", "RecordAccessListChanged", "RecordAccessGranted", "RecordAccessGrantEnded", "RecordLockReleased",
        IRestrictedRecordAccessLog.Opened, IRestrictedRecordAccessLog.Refused,
    ];

    private readonly Organizations _organization = new();

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IUserOrganization>(_organization);

    private void As(Guid user, string role)
    {
        (UserRoles[user], UserAgencies[user]) = (role, AgencyA);
        ActAs(user, AgencyA);
        // Who marks records here opens both kinds; the default roles that mark one open Sensitive alone.
        ActWith(role == RoleNames.Command ? RolePermissions.For(role).Append(Permissions.RecordRestrict).ToHashSet(StringComparer.Ordinal) : RolePermissions.For(role));
    }

    /// <summary>A report whose author, UserA, is since an administrator, with the lock an officer took on it.</summary>
    private async Task<Guid> ReportAsync()
    {
        As(UserA, RoleNames.Officer);
        var incidentId = await CreateIncidentAsync();
        As(Holder, RoleNames.Officer);
        await Send(new AcquireIncidentLockCommand(incidentId));
        return incidentId;
    }

    private async Task MarkAsync(Guid incidentId, string category, Guid by)
    {
        As(by, RoleNames.Command);
        await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, incidentId));
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, category, "An officer is looked into."));
    }

    private Task LiftAsync(Guid incidentId, string category) =>
        Send(new LiftRecordRestrictionCommand(RestrictableRecordTypes.Incident, incidentId, category, "Closed."));

    /// <summary>Marked twice, listed, opened by who was listed, refused to who was not, and refused to who may not mark it.</summary>
    private async Task MarkListAndLookAsync(Guid incidentId)
    {
        await MarkAsync(incidentId, RestrictionCategories.Sensitive, Commander);
        await MarkAsync(incidentId, RestrictionCategories.Internal, Commander);
        As(Listed, RoleNames.Officer);
        As(Commander, RoleNames.Command);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Commander, Listed], []));
        await Assert.ThrowsAnyAsync<Exception>(() => MarkAsync(incidentId, RestrictionCategories.Sensitive, Commander)); // marked already
        As(Listed, RoleNames.Officer);
        Assert.NotNull(await Send(new GetIncidentByIdQuery(incidentId)));
        As(Outsider, RoleNames.Officer);
        Assert.Null(await Send(new GetIncidentByIdQuery(incidentId)));
        await DrainRefusalChecksAsync();
    }

    private async Task<List<AuditLogEntryDto>> ReadAsync(Guid by, string role, AuditLogSearchRequest? asked = null)
    {
        As(by, role);
        return (await RowsAsync(asked)).Where(r => r.Category != AuditCategories.AuditRead).ToList();
    }

    private async Task<List<AuditLogEntryDto>> StoredAsync(Guid recordId)
    {
        AsCustodian();
        return (await RowsAsync()).Where(r => r.AggregateId == recordId).ToList();
    }

    [Fact]
    public async Task Somebody_who_took_part_reads_no_more_of_the_record_after_it_was_marked_listed_and_opened_again_than_who_looked()
    {
        var incidentId = await ReportAsync();
        var before = await ReadAsync(UserA, RoleNames.Admin);
        // The grants for a part in the record (its author's) are there from the start, and stay.
        var parts = before.Where(r => AboutAccess.Contains(r.EventType)).ToList();
        Assert.NotEmpty(parts);
        Assert.All(parts, r => Assert.True(IsOfAPart(r)));
        await MarkListAndLookAsync(incidentId);

        async Task AssertToldNothingAsync(string when)
        {
            var added = (await ReadAsync(UserA, RoleNames.Admin)).ExceptBy(before.Select(r => r.Id), r => r.Id).ToList();
            Assert.True(added.All(r => r.ActionType == nameof(AuditKind.View) && (r.UserId == Listed || r.UserId == Outsider)),
                $"{when}: " + string.Join("; ", added.Select(r => $"{r.EventType} by {r.ActorDisplayName}: {r.Message}")));
            Assert.Equal(2, added.Count);
            // Nothing that finds a row finds one of these, or offers it to choose.
            As(UserA, RoleNames.Admin);
            var all = await Send(new GetJurisdictionAuditLogsQuery(Asked(new(Category: AuditLogCategoryFilters.Changes))));
            Assert.Equal(["RecordAccessGranted"], all.AvailableActionTypes.Intersect(AboutAccess));
            Assert.Equal(all.Items.Count, all.TotalCount);
            Assert.Empty(await ReadAsync(UserA, RoleNames.Admin, new(UserId: Commander)));
            foreach (var action in AboutAccess)
                Assert.All(await ReadAsync(UserA, RoleNames.Admin, new(ActionType: action)), r => Assert.Contains(parts, p => p.Id == r.Id));
            foreach (var text in new[] { "Sensitive", "access list", "lock was released" })
                Assert.Empty(await ReadAsync(UserA, RoleNames.Admin, new(SearchText: text)));
        }

        await AssertToldNothingAsync("marked");
        // The log holds them all, and each way of being told was there to be kept back.
        var stored = await StoredAsync(incidentId);
        Assert.Empty(AboutAccess.Except([.. stored.Select(r => r.ActionType), .. stored.Select(r => r.EventType)]).Except(["RecordRestrictionLifted", "RecordAccessGrantEnded"]));
        Assert.Contains(stored, r => r.ActionType == "LockReleased" && r.UserId == Commander);
        Assert.Contains(stored, r => r.EventType == nameof(RestrictRecordCommand) && r.UserId == Commander);
        Assert.Contains(stored, r => r.EventType == nameof(GetRecordRestrictionsQuery) && r.UserId == Commander);
        foreach (var request in stored.Where(r => r.UserId == Commander).Select(r => r.CorrelationId).Distinct())
            Assert.Empty(await ReadAsync(UserA, RoleNames.Admin, new(CorrelationId: request)));

        // Nor once the marks are lifted: that it was ever marked is told nowhere else.
        As(Commander, RoleNames.Command);
        await LiftAsync(incidentId, RestrictionCategories.Internal);
        await AssertToldNothingAsync("one lifted");
        As(Commander, RoleNames.Command);
        await LiftAsync(incidentId, RestrictionCategories.Sensitive);
        await AssertToldNothingAsync("both lifted");
    }

    [Fact]
    public async Task Everybody_else_reads_who_did_it_and_when_and_never_what_it_says_also_after_it_was_lifted()
    {
        var incidentId = await ReportAsync();
        await MarkListAndLookAsync(incidentId);
        var marked = await ReadAsync(Reader, RoleNames.Admin);
        As(Commander, RoleNames.Command);
        await LiftAsync(incidentId, RestrictionCategories.Internal);
        await LiftAsync(incidentId, RestrictionCategories.Sensitive);

        foreach (var (rows, message) in new[]
                 {
                     (marked, AuditLogQueryExecutor.RestrictedMessage),
                     (await ReadAsync(Reader, RoleNames.Admin), AuditLogRestrictionRows.WithheldMessage),
                 })
        {
            var stored = (await StoredAsync(incidentId)).Where(r => AboutAccess.Contains(r.EventType) || AboutAccess.Contains(r.ActionType)).ToDictionary(r => r.Id);
            var shown = rows.Where(r => stored.ContainsKey(r.Id) && !IsOfAPart(stored[r.Id])).ToList();
            Assert.All(shown, r =>
            {
                Assert.Equal((message, string.Empty, true), (r.Message, r.Payload, r.RecordRestricted));
                Assert.Equal((stored[r.Id].UserId, stored[r.Id].OccurredOnUtc, stored[r.Id].EventType), (r.UserId, r.OccurredOnUtc, r.EventType));
            });
            Assert.Equal(2, shown.Count(r => r.EventType == "RecordRestrictionApplied" && r.UserId == Commander));
            Assert.Contains(shown, r => r.EventType == "RecordAccessListChanged");
            Assert.Contains(shown, r => r.EventType == IRestrictedRecordAccessLog.Opened && r.UserId == Listed);
        }

        // All of them now, and none is found by what it says.
        var all = (await StoredAsync(incidentId)).Where(r => AboutAccess.Contains(r.EventType)).Select(r => r.Id).ToHashSet();
        Assert.Equal(all, (await ReadAsync(Reader, RoleNames.Admin)).Where(r => all.Contains(r.Id)).Select(r => r.Id).ToHashSet());
        Assert.Empty(await ReadAsync(Reader, RoleNames.Admin, new(SearchText: "Sensitive")));
        // Nor by a platform administrator, who is of no agency.
        ActAs(Guid.NewGuid(), Guid.Empty);
        ActWith(RolePermissions.For(RoleNames.Super));
        var super = (await Send(new GetSuperAuditLogsQuery(Asked()))).Items.Where(r => r.EventType == "RecordRestrictionApplied").ToList();
        Assert.Equal(2, super.Count);
        Assert.All(super, r => Assert.Equal((AuditLogRestrictionRows.WithheldMessage, string.Empty), (r.Message, r.Payload)));
        // Whose role opens such records reads all of it.
        var full = await ReadAsync(Custodian, RoleNames.Command);
        Assert.Contains(full, r => r.EventType == "RecordRestrictionApplied" && r.Message.Contains("Internal", StringComparison.Ordinal));
        Assert.Contains(full, r => r.EventType == "RecordAccessListChanged" && r.Payload.Contains(Listed.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A grant for a part in the record, which says nothing of a mark or a list.</summary>
    private static bool IsOfAPart(AuditLogEntryDto row) =>
        row.EventType is "RecordAccessGranted" or "RecordAccessGrantEnded" && !row.Payload.Contains("AccessList", StringComparison.Ordinal);

    [Fact]
    public async Task A_mark_somebody_applied_or_lifted_themselves_they_read_and_not_the_list()
    {
        var incidentId = await ReportAsync();
        // The author marked it while a commander; another commander lifts it, once the author is an administrator.
        await MarkAsync(incidentId, RestrictionCategories.Internal, UserA);
        await MarkAsync(incidentId, RestrictionCategories.Sensitive, Commander);
        As(Commander, RoleNames.Command);
        await LiftAsync(incidentId, RestrictionCategories.Internal);

        var rows = (await ReadAsync(UserA, RoleNames.Admin)).Where(r => AboutAccess.Contains(r.EventType)).ToList();
        var applied = Assert.Single(rows, r => r.EventType == "RecordRestrictionApplied");
        Assert.Equal((UserA, true), (applied.UserId, applied.Payload.Contains("Internal", StringComparison.Ordinal)));
        Assert.Equal(Commander, Assert.Single(rows, r => r.EventType == "RecordRestrictionLifted").UserId);
        Assert.DoesNotContain(rows, r => r.EventType is "RecordAccessListChanged" or "RecordLockReleased");
        Assert.DoesNotContain(rows, r => r.EventType == "RecordAccessGranted" && r.Payload.Contains("AccessList", StringComparison.Ordinal));
        // Their own opening of the marks, and nobody else's.
        Assert.Equal(UserA, Assert.Single(await ReadAsync(UserA, RoleNames.Admin), r => r.EventType == nameof(GetRecordRestrictionsQuery)).UserId);
    }

    [Fact]
    public async Task A_juvenile_mark_a_part_and_a_lock_nobody_was_closed_out_of_stay_with_who_took_part()
    {
        var incidentId = await ReportAsync();
        As(UserA, RoleNames.Officer);
        var child = await CreateNameAsync("YOUNG", "SAM", DateTime.UtcNow.Date.AddYears(-14).AddDays(-10));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, child, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        var before = (await ReadAsync(UserA, RoleNames.Admin)).Select(r => r.Id).ToHashSet();
        Assert.Contains(await ReadAsync(UserA, RoleNames.Admin), r => r.EventType == "RecordRestrictionApplied" && r.Payload.Contains("Juvenile", StringComparison.Ordinal));
        Assert.Contains(await ReadAsync(UserA, RoleNames.Admin), r => r.EventType == "RecordAccessGranted" && r.Payload.Contains("Author", StringComparison.Ordinal));

        await MarkAsync(incidentId, RestrictionCategories.Internal, Commander);

        Assert.Equal(before, (await ReadAsync(UserA, RoleNames.Admin)).Select(r => r.Id).ToHashSet());
        // A record they took no part in is not theirs, and one never marked has its rows as before.
        As(Commander, RoleNames.Command);
        var other = await CreateIncidentAsync();
        await MarkAsync(other, RestrictionCategories.Internal, Commander);
        Assert.Contains(await ReadAsync(UserA, RoleNames.Admin), r => r.AggregateId == other && r.EventType == "RecordRestrictionApplied" && r.UserId == Commander);
    }

    [Fact]
    public async Task A_unit_on_the_list_is_kept_from_the_same_and_a_role_that_opens_the_units_own_records_reads_all()
    {
        var unit = await UnitAsync();
        var incidentId = await ReportAsync();
        await MarkAsync(incidentId, RestrictionCategories.Internal, Commander);
        Assert.Contains(await ReadAsync(Reader, RoleNames.Admin), r => r.EventType == "RecordRestrictionApplied");

        _organization.Assign(Reader, unit);
        As(Commander, RoleNames.Command);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Commander], [unit]));
        Assert.Empty((await ReadAsync(Reader, RoleNames.Admin)).Where(r => AboutAccess.Contains(r.EventType) && !IsOfAPart(r)));

        // The kind of mark, held for the records of their unit: this one is no unit's, so it is among them. Who asked about its marks
        // stays out while a kind is closed to them: the request's row does not say which one it was about.
        async Task<List<AuditLogEntryDto>> HeldForTheirUnitAsync(params string[] kinds)
        {
            ActWith(RolePermissions.For(RoleNames.Admin).Concat(kinds).ToHashSet(StringComparer.Ordinal), kinds.ToDictionary(k => k, _ => PermissionScope.Unit));
            return (await RowsAsync()).Where(r => r.AggregateId == incidentId).ToList();
        }
        var rows = await HeldForTheirUnitAsync(Permissions.RestrictedInternal);
        Assert.Contains(rows, r => r.EventType == "RecordRestrictionApplied" && r.Payload.Contains("Internal", StringComparison.Ordinal));
        Assert.Contains(rows, r => r.EventType == "RecordAccessListChanged" && r.Payload.Contains(unit.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(rows, r => r.EventType == nameof(GetRecordRestrictionsQuery));
        Assert.Contains(await HeldForTheirUnitAsync(Permissions.RestrictedInternal, Permissions.RestrictedSensitive),
            r => r.EventType == nameof(GetRecordRestrictionsQuery) && r.UserId == Commander);
    }

    [Fact]
    public async Task What_a_units_default_and_a_copied_mark_say_is_kept_from_who_wrote_the_record_it_came_with()
    {
        var unit = await UnitAsync();
        As(Commander, RoleNames.Command);
        ActWith(Permissions.All.ToHashSet());
        await Send(new SetUnitDefaultRestrictionCommand(
            unit, RestrictionCategories.Internal, "These reports are about officers."));
        _organization.Assign(UserA, unit);
        As(UserA, RoleNames.Officer);
        var ofUnit = await CreateIncidentAsync();

        _organization.Assign(UserA);
        var source = await ReportAsync();
        await MarkAsync(source, RestrictionCategories.Sensitive, Commander);
        var place = await CreateLocationAsync("Elm");
        As(UserA, RoleNames.Officer);
        var contact = TestFieldContacts.New(JurisdictionId, AgencyA, place, UserA, TestFieldContacts.Unidentified(30, 40, FieldContactPersonRole.Driver));
        await using (var db = CreateDb())
        {
            db.FieldContacts.Add(contact);
            await RestrictionCopy.AddToAsync(db, RestrictableRecordTypes.Incident, source, contact, UserA, CancellationToken.None);
            await db.SaveChangesAsync();
        }

        // Both are written by the author's own save, and name whose decision it was.
        foreach (var recordId in new[] { ofUnit, contact.Id })
        {
            var stored = await StoredAsync(recordId);
            Assert.Contains(stored, r => r.EventType == "RecordRestrictionApplied" && r.UserId == UserA && r.Payload.Contains(Commander.ToString(), StringComparison.OrdinalIgnoreCase));
            Assert.Contains(stored, r => r.EventType == "RecordAccessListChanged");
            Assert.Empty((await ReadAsync(UserA, RoleNames.Admin)).Where(r => r.AggregateId == recordId && AboutAccess.Contains(r.EventType) && !IsOfAPart(r)));
        }
    }

    private async Task<Guid> UnitAsync()
    {
        await using var db = CreateDb();
        var unit = OrgUnit.Create(JurisdictionId, AgencyA, "Professional Standards", "PSU", OrgUnitKind.Unit, null, null);
        db.OrgUnits.Add(unit);
        await db.SaveChangesAsync();
        return unit.Id;
    }

    /// <summary>The units each user is in, as the test sets them.</summary>
    private sealed class Organizations : IUserOrganization
    {
        private readonly Dictionary<Guid, Guid[]> _units = [];

        public void Assign(Guid user, params Guid[] units) => _units[user] = units;

        public UserOrganization For(Guid agencyId, Guid userId) => For(agencyId, userId, TodayIn(agencyId));

        public UserOrganization For(Guid agencyId, Guid userId, DateOnly on)
        {
            if (!_units.TryGetValue(userId, out var units) || units.Length == 0)
                return UserOrganization.Unassigned(agencyId, userId, on);
            var set = new HashSet<Guid>(units);
            return new UserOrganization(agencyId, userId, on, units[0], set, new HashSet<Guid>(), set, new HashSet<Guid>(), set, set);
        }

        public DateOnly TodayIn(Guid agencyId) => DateOnly.FromDateTime(DateTime.UtcNow);

        public void Invalidate(Guid agencyId) { }
    }
}
