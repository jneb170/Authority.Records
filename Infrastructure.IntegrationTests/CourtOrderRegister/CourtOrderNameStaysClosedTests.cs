using System.Text;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Common.Locks.GetLockTakeoverNotice;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// A name record that only a closed record hid stays hidden once an order destroys that record (roadmap 1.20 PR 7b-4, item 7): otherwise carrying the order out
/// would show everybody whom it was about.
/// </summary>
public sealed class CourtOrderNameStaysClosedTests : CourtOrderEndingHarness
{
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);

    /// <summary>Whether the name index gives the signed-in reader the name record, opened by its id and searched for by its surname.</summary>
    private async Task<bool> FindsAsync(Guid nameId, string last)
    {
        var byId = await Send(new GetNameByIdQuery(nameId)) is not null;
        Assert.Equal(byId, (await Send(new SearchNamesQuery(NameContains: last))).Any(n => n.Id == nameId));
        return byId;
    }

    private async Task<(bool Clerk, bool Custodian)> FindAsync(Guid nameId, string last)
    {
        AsClerk();
        var clerk = await FindsAsync(nameId, last);
        AsCustodian();
        return (clerk, await FindsAsync(nameId, last));
    }

    private async Task NewArrestAsync(Guid nameId, string number) =>
        await Send(new CreateArrestCommand(nameId, DateTime.UtcNow.Date.AddDays(-2).AddHours(10), [], number));

    [Fact]
    public async Task The_name_of_a_record_kept_closed_is_a_custodians_before_and_after_a_later_order_destroys_the_record()
    {
        var (removed, kept) = await TwoArrestsAsync();
        Assert.Equal((true, true), await FindAsync(kept.NameId, "Harrowgate"));
        var order = await ConfirmedRetainingAsync(removed, kept);
        await CarryOutAsync(order.OrderId);
        Assert.Equal((false, true), await FindAsync(kept.NameId, "Harrowgate"));
        BackUp();

        await DestroyedAsync(kept.ArrestId);

        Assert.Equal((false, true), await FindAsync(kept.NameId, "Harrowgate"));
        Assert.Equal(Sealed, await MarksOfAsync(kept.NameId));
        // The custodian of one agency is not another's.
        ActAs(Guid.NewGuid(), AgencyB);
        Assert.False(await FindsAsync(kept.NameId, "Harrowgate"));
        AsCustodian();
        // The first order's own arrest was open to everybody, and so is whom it was of.
        Assert.Equal((true, true), await FindAsync(removed.NameId, "Quillfeather"));
        Assert.Equal(None, await MarksOfAsync(removed.NameId));

        // A backup from between the two orders: the removal is repeated, and the name stays closed again.
        await RestoreAsync();
        Assert.Equal(None, await MarksOfAsync(kept.NameId));
        await CheckAsync();
        Assert.Equal((false, true), await FindAsync(kept.NameId, "Harrowgate"));

        // A new record of the person that is open to everybody says who they are.
        await NewArrestAsync(kept.NameId, "AR-26-NEW");
        Assert.Equal((true, true), await FindAsync(kept.NameId, "Harrowgate"));
    }

    /// <summary>The name is closed by a mark of its own, which is no record's seal; "restricted" would say all the same that a court had sealed the record (roadmap 1.20 PR 10d).</summary>
    [Fact]
    public async Task What_the_custodian_did_with_the_name_afterwards_reads_as_a_sealed_records()
    {
        var (removed, kept) = await TwoArrestsAsync();
        await CarryOutAsync((await ConfirmedRetainingAsync(removed, kept)).OrderId);
        await DestroyedAsync(kept.ArrestId);
        AsCustodian();
        Assert.NotNull(await Send(new GetNameByIdQuery(kept.NameId)));
        async Task<List<AuditLogEntryDto>> RowsAsync(long? number = null) => [.. (await Send(new GetJurisdictionAuditLogsQuery(
            new AuditLogSearchRequest(RecordNumber: number, PageSize: 200, FromUtc: DateTime.UtcNow.AddDays(-1), ToUtc: DateTime.UtcNow.AddDays(1))))).Items];
        var view = (await RowsAsync()).First(r => r.EventType == nameof(GetNameByIdQuery));
        Assert.Equal(AuditSubjects.Name, view.RecordType);

        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(Permissions.All.Except([Permissions.RestrictedSealed]).ToHashSet());
        var shown = (await RowsAsync()).Single(r => r.Id == view.Id);
        Assert.Equal((AuditLogQueryExecutor.SealedRecordType, AuditLogQueryExecutor.SealedMessage, (long?)null), (shown.RecordType, shown.Message, shown.RecordNumber));
        Assert.DoesNotContain(await RowsAsync(await NumberOfAsync(kept.NameId)), r => r.Id == view.Id);
    }

    private async Task<long> NumberOfAsync(Guid nameId)
    {
        await using var db = CreateDb();
        return await db.Names.IgnoreQueryFilters().Where(n => n.Id == nameId).Select(n => (long)n.RecordNumber).SingleAsync();
    }

    [Fact]
    public async Task The_name_stays_closed_when_the_backup_is_from_before_the_record_was_sealed()
    {
        var (removed, kept) = await TwoArrestsAsync();
        BackUp();
        var order = await ConfirmedRetainingAsync(removed, kept);
        await CarryOutAsync(order.OrderId);
        await DestroyedAsync(kept.ArrestId);

        await RestoreAsync();
        await CheckAsync();

        await using (var db = CreateDb())
            Assert.False(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == kept.ArrestId || a.Id == removed.ArrestId));
        Assert.Equal((false, true), await FindAsync(kept.NameId, "Harrowgate"));
        Assert.Equal((true, true), await FindAsync(removed.NameId, "Quillfeather"));
    }

    [Fact]
    public Task A_name_that_a_new_record_opens_is_as_any_other_to_whoever_works_on_it() => ReopenedNameIsAsAnyOtherAsync();

    /// <summary>Two people with a new arrest each: a sealed arrest of the first was destroyed, and the second never had another.</summary>
    private async Task<((Guid NameId, Guid ArrestId) Marked, (Guid NameId, Guid ArrestId) Plain)> TwoReopenedAsync(DateTime? bornOn = null)
    {
        AsCustodian();
        var gone = await ArrestAsync("AR-26-GONE", "Fennimore", "Tobias", bornOn);
        await WithoutTextAsync(gone.IncidentId);
        await SealedAsync((CourtOrders.ArrestRecord, gone.ArrestId));
        await DestroyedAsync(gone.ArrestId);
        Assert.True((await MarksOfAsync(gone.NameId)).HasFlag(Sealed));
        var marked = await QuietNewArrestAsync(gone.NameId);
        var other = await CreateNameAsync("Vexley", "Orson", bornOn ?? new DateTime(1979, 4, 5));
        Assert.Equal(None, await MarksOfAsync(other));
        return ((gone.NameId, marked), (other, await QuietNewArrestAsync(other)));

        async Task<Guid> QuietNewArrestAsync(Guid nameId)
        {
            await NewArrestAsync(nameId, $"AR-26-{nameId.ToString("N")[..8]}");
            await using var db = CreateDb();
            return await db.Arrests.IgnoreQueryFilters().Where(a => a.NameId == nameId).Select(a => a.Id).SingleAsync();
        }
    }

    /// <summary>
    /// A certificate counts what the system held of each record, and a clerk prints it: of a name that a new record opened it says no more than of any other. A child's
    /// is closed by the new arrest too, so that the name has a row for each of the two.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_certificate_of_a_later_order_does_not_say_that_the_name_had_a_mark(bool isAChild)
    {
        var (marked, plain) = await TwoReopenedAsync(isAChild ? DateTime.UtcNow.Date.AddYears(-14).AddDays(-10) : null);
        async Task<string> CertificateAsync((Guid NameId, Guid ArrestId) person)
        {
            AsClerk();
            var orderId = await LogAsync(Today.AddDays(-5));
            foreach (var (type, id) in ((string, Guid)[])[(CourtOrders.ArrestRecord, person.ArrestId), (CourtOrders.NameRecord, person.NameId)])
                await Send(new AddCourtOrderScopeLineCommand(orderId, null, type, id, CourtOrders.Remove, Instruction: "Adviser: remove it."));
            AsCustodian();
            await ConfirmAsync(orderId);
            AsClerk();
            await ReadTextsAsync(orderId);
            await CarryOutAsync(orderId);
            var done = (await Send(new PrintCourtOrderCertificateCommand(orderId))).Sections.Single(s => s.Code == "records");
            return string.Join("\n", done.Blocks.OfType<ReportTable>().Last().Rows.Select(r => string.Join(" | ", r)));
        }

        var ofAnybody = await CertificateAsync(plain);

        Assert.Contains("2 | ", ofAnybody);
        Assert.Equal(ofAnybody, await CertificateAsync(marked));
    }

    /// <summary>Somebody whose lock on the name is taken over is told by whom and why, as with any name; and of one they do not find any more, nothing.</summary>
    /// <summary>The name keeps the flags of the record that is gone. Its own print and the name list are not under that record's order.</summary>
    [Fact]
    public async Task No_print_of_a_name_says_that_a_destroyed_record_behind_it_was_under_nondisclosure()
    {
        AsCustodian();
        var arrest = await QuietArrestAsync("AR-26-NDA");
        await CarryOutAsync(await NondisclosureAsync(arrest.NameId, (CourtOrders.ArrestRecord, arrest.ArrestId), (CourtOrders.IncidentRecord, arrest.IncidentId)));
        await DestroyedAsync(arrest.ArrestId);
        Assert.Equal(RecordRestrictions.Nondisclosed, await MarksOfAsync(arrest.NameId));

        async Task SaysNothingAsync()
        {
            Assert.DoesNotContain(NondisclosureMarking.Restricted, (await Send(new PrintNameReportCommand(Id: arrest.NameId))).Header.Marking);
            var list = await Send(new ExportNameListCommand(new GetNamesPageQuery(new NameSearchCriteria(NameContains: "Quillfeather"))));
            Assert.Equal([arrest.NameId], list.Records.Select(r => r.Id));
            Assert.DoesNotContain(NondisclosureMarking.Restricted, Encoding.UTF8.GetString(list.Content));
        }

        AsClerk();
        await SaysNothingAsync();
        await NewArrestAsync(arrest.NameId, "AR-26-NEW");
        AsClerk();
        await SaysNothingAsync();
    }

    [Fact]
    public async Task Who_took_over_the_lock_of_a_reopened_name_is_said_as_of_any_other()
    {
        var (marked, plain) = await TwoReopenedAsync();
        foreach (var name in new[] { plain.NameId, marked.NameId })
        {
            await TakenOverAsync(name);
            Assert.Equal("Shift change", (await Send(new GetLockTakeoverNoticeQuery(name)))?.Reason);
        }

        AsCustodian();
        await SealedAsync((CourtOrders.ArrestRecord, marked.ArrestId));
        AsClerk();
        Assert.Null(await Send(new GetNameByIdQuery(marked.NameId)));
        Assert.Null(await Send(new GetLockTakeoverNoticeQuery(marked.NameId)));
        Assert.NotNull(await Send(new GetLockTakeoverNoticeQuery(plain.NameId)));
    }

    /// <summary>A merge made of the records can be undone: then the name the destroyed record was written with is the one that stays closed.</summary>
    [Fact]
    public async Task Undoing_a_merge_leaves_closed_the_name_that_the_destroyed_record_was_written_with()
    {
        var order = await RetainedAsync();
        // The survivor is on nothing but the record the merge brings: it is closed only by that.
        var survivor = await CreateNameAsync("Harrowgate", "Lionel", new DateTime(1988, 7, 3));
        await MergeAsync(survivor, order.Kept.NameId);
        Assert.Equal((false, true), await FindAsync(survivor, "Harrowgate"));

        await DestroyedAsync(order.Kept.ArrestId);

        Assert.Equal((false, true), await FindAsync(survivor, "Harrowgate"));
        Assert.Equal((None, Sealed), (await MarksOfAsync(survivor), await MarksOfAsync(order.Kept.NameId)));
        Guid mergeId;
        await using (var db = CreateDb())
            mergeId = await db.NameMerges.Where(m => m.RetiredNameId == order.Kept.NameId).Select(m => m.Id).SingleAsync();
        await Send(new UnmergeNameCommand(mergeId, "Two people."));
        AsClerk();
        Assert.Equal((false, true), (await Send(new GetNameByIdQuery(order.Kept.NameId)) is not null, await Send(new GetNameByIdQuery(survivor)) is not null));
        AsCustodian();
        Assert.NotNull(await Send(new GetNameByIdQuery(order.Kept.NameId)));
    }

    [Fact]
    public async Task A_juveniles_name_stays_closed_once_an_ordinary_order_destroys_their_only_arrest()
    {
        AsCustodian();
        var child = await ArrestAsync("AR-26-JV1", "Fennimore", "Tobias", DateTime.UtcNow.Date.AddYears(-14).AddDays(-10));
        var adult = await ArrestAsync("AR-26-AD1", "Harrowgate", "Linus");
        await WithoutTextAsync(child.IncidentId);
        await WithoutTextAsync(adult.IncidentId);
        async Task<(bool Child, bool Adult)> OfficerFindsAsync()
        {
            ActAs(UserB, AgencyA);
            ActWith(Officer);
            var found = (await FindsAsync(child.NameId, "Fennimore"), await FindsAsync(adult.NameId, "Harrowgate"));
            AsCustodian();
            return found;
        }
        Assert.Equal((false, true), await OfficerFindsAsync());

        await DestroyedAsync(child.ArrestId, adult.ArrestId);

        Assert.Equal((false, true), await OfficerFindsAsync());
        Assert.Equal((RecordRestrictions.Juvenile, None), (await MarksOfAsync(child.NameId), await MarksOfAsync(adult.NameId)));
        Assert.True(await FindsAsync(child.NameId, "Fennimore"));
    }

    /// <summary>
    /// What was not sealed never opens a name that a sealed record closes: by the mark that a destroyed juvenile's arrest leaves, whoever sees every juvenile's
    /// records would find somebody whose one record left a court has sealed.
    /// </summary>
    [Fact]
    public async Task A_mark_that_is_no_seal_opens_nothing_beside_a_record_that_is_sealed()
    {
        AsCustodian();
        var child = await ArrestAsync("AR-26-JV2", "Fennimore", "Tobias", DateTime.UtcNow.Date.AddYears(-14).AddDays(-10));
        await WithoutTextAsync(child.IncidentId);
        await NewArrestAsync(child.NameId, "AR-26-JV3");
        Guid other;
        await using (var db = CreateDb())
            other = await db.Arrests.IgnoreQueryFilters().Where(a => a.NameId == child.NameId && a.Id != child.ArrestId).Select(a => a.Id).SingleAsync();
        await SealedAsync((CourtOrders.ArrestRecord, other));
        Assert.Equal((true, true), await FindAsync(child.NameId, "Fennimore")); // by the arrest that is not sealed

        await DestroyedAsync(child.ArrestId);

        Assert.Equal(RecordRestrictions.Juvenile, await MarksOfAsync(child.NameId));
        Assert.Equal((false, true), await FindAsync(child.NameId, "Fennimore"));
    }

    /// <summary>One mark stands for what two agencies had: a custodian of the one whose record was sealed finds the name by it, and nobody of the other.</summary>
    [Fact]
    public async Task The_mark_of_a_name_goes_to_the_agency_whose_sealed_record_was_destroyed()
    {
        var order = await RetainedAsync();
        await using (var db = CreateDb())
        {
            db.Add(RestrictedRecord.NameStillClosed(order.Kept.NameId, JurisdictionId, AgencyB, RecordRestrictions.Juvenile, DateTime.UtcNow));
            db.Add(new JuvenileOnlyNameRecord(order.Kept.NameId, order.Kept.NameId, CourtOrders.NameRecord, JurisdictionId, AgencyB, recordDeleted: true, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        await DestroyedAsync(order.Kept.ArrestId);

        Assert.Equal(RecordRestrictions.Juvenile | Sealed, await MarksOfAsync(order.Kept.NameId));
        Assert.Equal((false, true), await FindAsync(order.Kept.NameId, "Harrowgate"));
        ActAs(Guid.NewGuid(), AgencyB);
        Assert.False(await FindsAsync(order.Kept.NameId, "Harrowgate"));
    }

    [Fact]
    public async Task Nothing_is_left_of_a_name_record_that_is_on_the_order_too()
    {
        var order = await RetainedAsync();
        var second = await ConfirmedAsync((CourtOrders.ArrestRecord, order.Kept.ArrestId), (CourtOrders.NameRecord, order.Kept.NameId));

        await CarryOutAsync(second);

        await using var db = CreateDb();
        Assert.False(await db.Names.IgnoreQueryFilters().AnyAsync(n => n.Id == order.Kept.NameId));
        Assert.Equal(None, await MarksOfAsync(order.Kept.NameId));
        Assert.False(await db.JuvenileOnlyNameRecords.AnyAsync(j => j.NameId == order.Kept.NameId));
    }
}
