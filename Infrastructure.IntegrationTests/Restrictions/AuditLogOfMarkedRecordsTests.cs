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
using Modules.Records.Application.ReadModels;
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
    public async Task Everybody_else_reads_who_did_it_and_when_and_not_what_it_says()
    {
        var incidentId = await ReportAsync();
        await MarkListAndLookAsync(incidentId);
        var stored = (await StoredAsync(incidentId)).Where(r => AboutAccess.Contains(r.EventType)).ToDictionary(r => r.Id);
        void AssertSaysWhoAndWhen(IEnumerable<AuditLogEntryDto> rows)
        {
            var shown = rows.Where(r => stored.ContainsKey(r.Id)).ToList();
            Assert.Equal(stored.Keys.ToHashSet(), shown.Select(r => r.Id).ToHashSet());
            Assert.All(shown, r =>
            {
                Assert.Equal((AuditLogQueryExecutor.RestrictedMessage, string.Empty, true), (r.Message, r.Payload, r.RecordRestricted));
                Assert.Equal((stored[r.Id].UserId, stored[r.Id].OccurredOnUtc, stored[r.Id].EventType), (r.UserId, r.OccurredOnUtc, r.EventType));
            });
            Assert.Equal(2, shown.Count(r => r.EventType == "RecordRestrictionApplied" && r.UserId == Commander));
        }

        AssertSaysWhoAndWhen(await ReadAsync(Reader, RoleNames.Admin));
        Assert.Contains(await ReadAsync(Reader, RoleNames.Admin), r => r.EventType == nameof(GetRecordRestrictionsQuery) && r.UserId == Commander);
        // A platform administrator is of no agency, and took part in nothing.
        ActAs(Guid.NewGuid(), Guid.Empty);
        ActWith(RolePermissions.For(RoleNames.Super));
        AssertSaysWhoAndWhen((await Send(new GetSuperAuditLogsQuery(Asked()))).Items);
        // Whose role opens such records reads all of it, having taken part or not.
        foreach (var user in new[] { Custodian, UserA })
        {
            var full = await ReadAsync(user, RoleNames.Command);
            Assert.Contains(full, r => r.EventType == "RecordRestrictionApplied" && r.Message.Contains("Internal", StringComparison.Ordinal));
            Assert.Contains(full, r => r.EventType == "RecordAccessListChanged" && r.Payload.Contains(Listed.ToString(), StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>A grant for a part in the record, which says nothing of a mark or a list.</summary>
    private static bool IsOfAPart(AuditLogEntryDto row) =>
        row.EventType is "RecordAccessGranted" or "RecordAccessGrantEnded" && !row.Payload.Contains("AccessList", StringComparison.Ordinal);

    [Fact]
    public async Task A_mark_somebody_applied_or_lifted_themselves_they_read_and_not_who_lifted_theirs_nor_the_list()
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
        Assert.DoesNotContain(rows, r => r.EventType is "RecordRestrictionLifted" or "RecordAccessListChanged" or "RecordLockReleased");
        Assert.DoesNotContain(rows, r => r.EventType == "RecordAccessGranted" && r.Payload.Contains("AccessList", StringComparison.Ordinal));
        // Their own opening of the marks, and nobody else's.
        Assert.Equal(UserA, Assert.Single(await ReadAsync(UserA, RoleNames.Admin), r => r.EventType == nameof(GetRecordRestrictionsQuery)).UserId);

        // One they lift, as a commander again, they read whole: who put it on, and that they took it off.
        As(UserA, RoleNames.Command);
        await LiftAsync(incidentId, RestrictionCategories.Sensitive);
        rows = (await ReadAsync(UserA, RoleNames.Admin)).Where(r => r.Payload.Contains("Sensitive", StringComparison.Ordinal)).ToList();
        Assert.Equal([("RecordRestrictionApplied", Commander), ("RecordRestrictionLifted", UserA)], rows.Select(r => (r.EventType, r.UserId!.Value)).Order());
    }

    /// <summary>
    /// Whoever marks a record writes its list, so a place on it takes no row from a reader of the log: they read who did it and when, as somebody
    /// with no part in the record does, though they open it.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Who_is_only_on_the_list_reads_who_did_it_and_when_and_not_what_it_says(bool byTheirUnit)
    {
        var incidentId = await ReportAsync();
        await MarkListAndLookAsync(incidentId);
        var unit = await UnitAsync();
        _organization.Assign(Reader, byTheirUnit ? [unit] : []);
        As(Reader, RoleNames.Admin);
        As(Commander, RoleNames.Command);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, byTheirUnit ? [Commander, Listed] : [Commander, Listed, Reader], byTheirUnit ? [unit] : []));

        await AssertReadsWhoAndWhenAsync(incidentId);

        // Once the last mark is lifted they read all of it, as everybody with no part in it does.
        As(Commander, RoleNames.Command);
        await LiftAsync(incidentId, RestrictionCategories.Internal);
        await LiftAsync(incidentId, RestrictionCategories.Sensitive);
        Assert.Contains(await ReadAsync(Reader, RoleNames.Admin), r => r.EventType == "RecordRestrictionApplied" && r.Payload.Contains("Internal", StringComparison.Ordinal));
    }

    /// <summary>The case and a task on it are given by others too, who can be whoever marked the record: they take no row either.</summary>
    [Theory]
    [InlineData(RecordAccessReason.Investigator)]
    [InlineData(RecordAccessReason.TaskAssignee)]
    public async Task Who_is_only_given_the_case_or_a_task_on_it_reads_the_same(RecordAccessReason given)
    {
        var incidentId = await ReportAsync();
        await MarkListAndLookAsync(incidentId);
        await GiveAsync(incidentId, given);

        await AssertReadsWhoAndWhenAsync(incidentId);
    }

    /// <summary>What somebody did to the record, or answers for, is a part in it: a mark can be about them.</summary>
    [Theory]
    [InlineData(RecordAccessReason.Contributor)]
    [InlineData(RecordAccessReason.OfficerOfRecord)]
    public async Task Who_worked_on_the_record_or_answers_for_it_is_told_nothing_whatever_else_they_were_given(RecordAccessReason part)
    {
        var incidentId = await ReportAsync();
        await MarkListAndLookAsync(incidentId);
        await GiveAsync(incidentId, RecordAccessReason.TaskAssignee);
        await GiveAsync(incidentId, part);

        var rows = await ReadAsync(Reader, RoleNames.Admin);
        Assert.Contains(rows, r => r.AggregateId == incidentId);
        Assert.DoesNotContain(rows, r => AboutAccess.Contains(r.EventType) && !IsOfAPart(r));
        Assert.DoesNotContain(rows, r => r.UserId == Commander && r.AggregateId == incidentId);
    }

    /// <summary>
    /// What somebody opened or was refused can name the record after another, as an export's row does, or be of a part of it, stamped with the
    /// record: neither is told to who took part in it.
    /// </summary>
    [Fact]
    public async Task Another_opening_that_names_the_record_second_or_by_a_part_is_not_told_to_who_took_part()
    {
        var incidentId = await ReportAsync();
        await MarkAsync(incidentId, RestrictionCategories.Internal, Commander);
        var other = await CreateIncidentAsync();
        AuditLogReadModel Opened(params AuditSubject[] of) =>
            Logged(AuditKind.Export, IRestrictedRecordAccessLog.Opened, IRestrictedRecordAccessLog.Opened, of);
        var second = Opened(AuditSubject.ById(AuditSubjects.Incident, other), AuditSubject.ById(AuditSubjects.Incident, incidentId));
        var byAPart = Opened(AuditSubject.ById(AuditSubjects.Case, Guid.NewGuid()));
        var another = Opened(AuditSubject.ById(AuditSubjects.Incident, other));
        await using (var db = CreateDb())
        {
            db.AuditLogReadModels.AddRange(second, byAPart, another);
            await db.SaveChangesAsync();
            await db.AuditLogReadModels.Where(r => r.Id == byAPart.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.RestrictedRecordId, incidentId));
        }

        var written = new[] { second.Id, byAPart.Id, another.Id };
        Assert.Equal([another.Id], (await ReadAsync(UserA, RoleNames.Admin)).Select(r => r.Id).Intersect(written));
        Assert.Equal(written.ToHashSet(), (await ReadAsync(Reader, RoleNames.Admin)).Select(r => r.Id).Intersect(written).ToHashSet());
    }

    private async Task GiveAsync(Guid incidentId, RecordAccessReason reason)
    {
        await using var db = CreateDb();
        db.Set<RecordAccessGrant>().Add(new RecordAccessGrant(JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, incidentId, Reader, reason, DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    /// <summary>The reader opens the record, and reads who marked and listed it and when, and not what those entries say.</summary>
    private async Task AssertReadsWhoAndWhenAsync(Guid incidentId)
    {
        var stored = (await StoredAsync(incidentId)).ToDictionary(r => r.Id);
        // They open the record, so every other row about it is as they always read it: a grant for a part, the report's own.
        bool SaysWho(AuditLogEntryDto r) => (AboutAccess.Contains(r.EventType) && !IsOfAPart(r)) || r.EventType == nameof(GetRecordRestrictionsQuery) || r.EventType == nameof(RestrictRecordCommand);
        var shown = (await ReadAsync(Reader, RoleNames.Admin)).Where(r => stored.ContainsKey(r.Id)).ToList();
        Assert.Equal(stored.Keys.ToHashSet(), shown.Select(r => r.Id).ToHashSet());
        Assert.All(shown, r =>
        {
            var full = stored[r.Id];
            Assert.Equal((full.UserId, full.OccurredOnUtc, full.EventType, full.RecordNumber), (r.UserId, r.OccurredOnUtc, r.EventType, r.RecordNumber));
            Assert.Equal(SaysWho(full) ? (AuditLogRestrictionRows.WithheldMessage, string.Empty, true) : (full.Message, full.Payload, false), (r.Message, r.Payload, r.RecordRestricted));
        });
        foreach (var eventType in AboutAccess.Except(["RecordRestrictionLifted", "RecordAccessGrantEnded"]))
            Assert.Contains(shown, r => r.EventType == eventType && r.Message == AuditLogRestrictionRows.WithheldMessage);
        Assert.Contains(await ReadAsync(Reader, RoleNames.Admin, new(UserId: Commander)), r => r.EventType == "RecordRestrictionApplied");
        // What is not shown is not found by its words.
        foreach (var text in new[] { "marked Sensitive", "marked Internal", "access list" })
            Assert.DoesNotContain(await ReadAsync(Reader, RoleNames.Admin, new(SearchText: text)), r => r.AggregateId == incidentId);

        // Opened with others, which the row names before it: an export's row says what let somebody see each.
        var other = await CreateIncidentAsync();
        var together = Logged(AuditKind.Export, IRestrictedRecordAccessLog.Opened, IRestrictedRecordAccessLog.Opened,
            AuditSubject.ById(AuditSubjects.Incident, other), AuditSubject.ById(AuditSubjects.Incident, incidentId));
        await using (var db = CreateDb())
        {
            db.AuditLogReadModels.Add(together);
            await db.SaveChangesAsync();
        }
        Assert.Equal(AuditLogRestrictionRows.WithheldMessage, Assert.Single(await ReadAsync(Reader, RoleNames.Admin), r => r.Id == together.Id).Message);

        // What they asked of it themselves they read.
        As(Reader, RoleNames.Admin);
        Assert.NotNull(await Send(new GetIncidentByIdQuery(incidentId)));
        var own = Assert.Single(await ReadAsync(Reader, RoleNames.Admin), r => r.EventType == IRestrictedRecordAccessLog.Opened && r.UserId == Reader);
        Assert.Equal(((await StoredAsync(incidentId)).Single(r => r.Id == own.Id).Message, false), (own.Message, own.RecordRestricted));
    }

    [Fact]
    public async Task Who_took_part_and_is_on_the_list_too_is_told_what_who_took_part_is()
    {
        var incidentId = await ReportAsync();
        await MarkAsync(incidentId, RestrictionCategories.Internal, Commander);
        var before = (await ReadAsync(UserA, RoleNames.Admin)).Select(r => (r.Id, r.Message)).ToHashSet();
        As(Commander, RoleNames.Command);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Commander, UserA], []));

        Assert.Equal(before, (await ReadAsync(UserA, RoleNames.Admin)).Select(r => (r.Id, r.Message)).ToHashSet());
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
    public async Task A_role_that_opens_the_records_of_the_readers_unit_reads_all_of_the_marks_it_opens()
    {
        var unit = await UnitAsync();
        var incidentId = await ReportAsync();
        await MarkAsync(incidentId, RestrictionCategories.Internal, Commander);
        As(Commander, RoleNames.Command);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Commander], [unit]));
        // Who wrote it, in the unit whose records their role opens.
        _organization.Assign(UserA, unit);
        ActAs(UserA, AgencyA);
        Assert.Empty((await ReadAsync(UserA, RoleNames.Admin)).Where(r => AboutAccess.Contains(r.EventType) && !IsOfAPart(r)));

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
