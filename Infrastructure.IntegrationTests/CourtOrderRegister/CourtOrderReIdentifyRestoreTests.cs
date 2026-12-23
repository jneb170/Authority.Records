using System.Text.Json;
using System.Text.Json.Nodes;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// A restored backup brings the wrongly named person back onto an arrest that an order took them off (roadmap 1.20 PR 8b, D17, D29): the check takes
/// them off again and gives the arrest to whoever it was given to, or hides it, and never leaves it as the backup had it.
/// </summary>
public sealed class CourtOrderReIdentifyRestoreTests : CourtOrderRestoreHarness
{
    private readonly TestFieldKeys _keys = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IFieldProtector>(_ => _keys.Protector);
    }

    public override void Dispose()
    {
        base.Dispose();
        _keys.Dispose();
    }

    /// <summary>What is the wrongly named person's own: their name record stays, with a photograph that no arrest brought.</summary>
    private static readonly string[] OwnRecord =
        ["Names", "NameReadModels", "NameMatchKeyReadModels", "MugshotLinks", "MugshotLinkReadModels", "UserRecordChanges", "OutboxMessages", "AuditTrailEntries",
            "AuditEntrySubjects", "CourtOrders", .. MayNameIt];

    /// <summary>An arrest with everything of its own and a filing, put right by an order, and a backup from just before it was carried out or logged.</summary>
    private async Task<(Arrested Record, Guid Filing, Guid OrderId)> PutRightAsync(Guid? real, string basis = CourtOrders.GivenFalsely, bool backUpOrder = true)
    {
        var r = await ArrestWithEverythingAsync();
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        var filing = await FileAsync(await OpenCaseAsync(r.IncidentId), r.NameId, r.ArrestId);
        await DeliverOutboxAsync();
        if (!backUpOrder)
            BackUp();
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real, basis: basis);
        await DecideAsync(orderId, lineId, [.. (await RowsAsync(orderId, lineId)).Rows.Select(d => (d.RowId, real is null ? CourtOrders.DeleteRow : CourtOrders.MoveRow))]);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");
        await DecideFilesAsync(orderId);
        if (backUpOrder)
            BackUp();
        await CarryOutAsync(orderId);
        Assert.Equal([], await PlacesAsync(r));
        return (r, filing, orderId);
    }

    /// <summary>Where the arrest and what was made of it still say the person, or another row of the same.</summary>
    private Task<List<string>> PlacesAsync(Arrested r) => TracesAsync([r.NameId, "Quillfeather", "Wexcombe"], OwnRecord);

    private async Task<CourtOrderJournalEntry> EntryOfArrestAsync()
    {
        await using var accounts = CreateAccountsDb();
        return await accounts.CourtOrderJournalEntries.AsNoTracking().SingleAsync(e => e.Disposition == CourtOrders.ReIdentify);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_wrong_person_who_is_back_on_the_arrest_is_taken_off_it_again_and_the_right_one_is_on_it(bool hasOrder)
    {
        var real = await RealAsync();
        var (r, filing, orderId) = await PutRightAsync(real, backUpOrder: hasOrder);
        await RestoreAsync();
        Assert.NotEqual([], await PlacesAsync(r));

        Assert.Equal(new CourtOrderRestoreReport(Entries: 1, RemovedAgain: 1, Unresolved: 0, Held: 0, Damaged: 0), await CheckAsync());

        Assert.Equal([], await PlacesAsync(r));
        await using var db = CreateDb();
        Assert.Equal((Guid?)real, (await db.Arrests.SingleAsync(a => a.Id == r.ArrestId)).NameId);
        Assert.Equal((Guid?)real, (await db.ArrestReadModels.SingleAsync(a => a.Id == r.ArrestId)).NameId);
        var copy = await db.ArrestNameSnapshots.SingleAsync(s => s.ArrestId == r.ArrestId);
        Assert.Equal(((Guid?)real, "Vexley"), (copy.SourceNameId, copy.LastOrBusinessName));
        Assert.Equal((filing, real), await db.CaseFilings.Select(f => ValueTuple.Create(f.Id, f.DefendantNameId)).SingleAsync());
        Assert.Equal(0, await db.CaseFilingPackets.CountAsync());
        // What was somebody else's detail and went to the right one goes to them again.
        Assert.Equal(["Harbour"], await db.Names.Where(n => n.Id == real).SelectMany(n => n.Aliases).Select(a => a.LastOrBusinessName).ToListAsync());
        Assert.Equal(["Harbin"], await db.Names.Where(n => n.Id == r.OtherNameId).SelectMany(n => n.Aliases).Select(a => a.LastOrBusinessName).ToListAsync());
        Assert.Equal([r.PhotoId], await db.MugshotLinks.Where(l => l.OwnerId == r.ArrestId).Select(l => l.MugshotId).ToListAsync());
        Assert.Equal(RecordRestrictions.None, await MarksOfAsync(r.ArrestId));
        if (hasOrder)
            Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);

        // And the arrest that stays is not taken for something that came back.
        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());
        await using var after = CreateDb();
        Assert.Equal((Guid?)real, (await after.Arrests.SingleAsync(a => a.Id == r.ArrestId)).NameId);
    }

    /// <summary>The police had the wrong person, and nobody knows whom they wanted: the photographs go again, from the disk too.</summary>
    [Fact]
    public async Task What_was_deleted_with_the_wrong_person_is_deleted_again()
    {
        var (r, _, _) = await PutRightAsync(null, CourtOrders.ClericalError);
        await RestoreAsync();
        Assert.Equal(2, StoredFiles.Files.Count);

        Assert.Equal(new CourtOrderRestoreReport(1, 1, 0, 0, 0), await CheckAsync());

        Assert.Equal([], await PlacesAsync(r));
        await using var db = CreateDb();
        Assert.Null((await db.Arrests.SingleAsync(a => a.Id == r.ArrestId)).NameId);
        Assert.Equal([r.KeptPhotoId], await db.Mugshots.IgnoreQueryFilters().Select(m => m.Id).ToListAsync());
        Assert.Contains(r.KeptPhotoId.ToString("N"), Assert.Single(StoredFiles.Files.Keys), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await db.CaseFilings.IgnoreQueryFilters().CountAsync());
    }

    /// <summary>The backup is from before anybody entered who was really arrested: the arrest is nobody's, and the prosecutor's filing waits for a person.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Where_the_backup_does_not_have_whoever_was_arrested_the_place_is_left_empty_and_somebody_is_told(bool hasFiling)
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        if (hasFiling)
        {
            await TellAsync(r.IncidentId, "Report", "Taken from the till.");
            await FileAsync(await OpenCaseAsync(r.IncidentId), r.NameId, r.ArrestId);
        }
        await DeliverOutboxAsync();
        BackUp();
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId, await RealAsync());
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);
        await RestoreAsync();

        var report = await CheckAsync();

        if (hasFiling)
        {
            Assert.Equal(new CourtOrderRestoreReport(1, RemovedAgain: 0, Unresolved: 1, Held: 1, 0), report);
            Assert.True((await MarksOfAsync(r.ArrestId)).HasFlag(RecordRestrictions.HeldForCourtOrder));
            return;
        }
        Assert.Equal(new CourtOrderRestoreReport(1, 1, 0, 0, 0), report);
        Assert.Equal([], await TracesAsync([r.NameId, "Quillfeather"], OwnRecord));
        Assert.Contains("somebody has to read it",
            Assert.Single(await RowsOfTheCheckAsync(), a => a.ActionType == IntegrityActions.RestoredRecordsRemoved).Message, StringComparison.Ordinal);
        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());
    }

    /// <summary>
    /// The arrest names somebody again and nothing says whether it is the wrong person or whoever it named before them: nobody is taken off on a guess, and
    /// nobody is shown it.
    /// </summary>
    [Fact]
    public async Task An_arrest_that_names_somebody_nothing_says_who_is_hidden()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await DeliverOutboxAsync();
        BackUp();
        await using (var db = CreateDb()) // the arrest's copy was made again after the backup, as another row
            await db.Database.ExecuteSqlAsync($"UPDATE \"ArrestNameSnapshots\" SET \"Id\" = {Guid.NewGuid()} WHERE \"ArrestId\" = {r.ArrestId}");
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId, await RealAsync());
        await ConfirmAsync(orderId);
        await CarryOutAsync(orderId);
        await RestoreAsync();

        for (var time = 0; time < 2; time++)
        {
            Assert.Equal(new CourtOrderRestoreReport(1, RemovedAgain: 0, Unresolved: 1, Held: 1, 0), await CheckAsync());
            Assert.True((await MarksOfAsync(r.ArrestId)).HasFlag(RecordRestrictions.HeldForCourtOrder));
        }
        await using var after = CreateDb();
        Assert.Equal((Guid?)r.NameId, (await after.Arrests.IgnoreQueryFilters().SingleAsync(a => a.Id == r.ArrestId)).NameId);
    }

    /// <summary>Who was arrested became known after the order, and was entered on the arrest: that is not the wrong person come back.</summary>
    [Fact]
    public async Task An_arrest_somebody_was_entered_on_since_the_order_is_left_as_it_is()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId);
        await ConfirmAsync(orderId);
        await CarryOutAsync(orderId);
        var real = await RealAsync();
        await Send(new AcquireArrestLockCommand(r.ArrestId));
        var arrest = (await Send(new GetArrestByIdQuery(r.ArrestId)))!;
        await Send(Versioned(new SaveArrestPageCommand(r.ArrestId, real, arrest.ArrestedAt, arrest.ArrestTypeId, arrest.ArrestNum ?? string.Empty)));
        BackUp();
        await RestoreAsync();

        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());

        await using var db = CreateDb();
        Assert.Equal((Guid?)real, (await db.Arrests.SingleAsync(a => a.Id == r.ArrestId)).NameId);
        Assert.Equal(RecordRestrictions.None, await MarksOfAsync(r.ArrestId));
    }

    [Fact]
    public async Task The_wrong_person_who_is_back_on_the_report_and_its_filing_is_taken_off_them_again()
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.PersonId, r.ArrestId);
        await DeliverOutboxAsync();
        var real = await CreateNameAsync("Larkwright", "Tobin", new DateTime(1988, 8, 8));
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.PersonId, real);
        var report = await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.ReIdentify, r.PersonId,
            Instruction: "Adviser: do.", InvolvementIds: [r.Suspect, r.Witness], IdentityBasis: CourtOrders.GivenFalsely, SubstituteNameId: real));
        await DecideAsync(orderId, report, [.. (await RowsAsync(orderId, report)).Rows.Select(d => (d.RowId, CourtOrders.KeepRow))]);
        await LineAsync(orderId, caseId, r.PersonId, real, CourtOrders.CaseRecord, instruction: "Adviser: do.");
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        BackUp();
        await CarryOutAsync(orderId);
        await RestoreAsync();
        Assert.NotEmpty(await PlacesOfPersonAsync(r));

        Assert.Equal(new CourtOrderRestoreReport(3, 3, 0, 0, 0), await CheckAsync());

        Assert.Empty(await PlacesOfPersonAsync(r));
        await using var db = CreateDb();
        Assert.Equal(real, (await db.CaseFilings.SingleAsync()).DefendantNameId);
        Assert.Equal(2, await db.NameInvolvements.CountAsync(x => x.OwnerId == r.IncidentId && x.NameId == real));
        var incident = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == r.IncidentId);
        Assert.Equal([(1, (Guid?)real), (2, r.OtherId)], incident.Offenders.OrderBy(o => o.SequenceNumber).Select(o => (o.SequenceNumber, o.NameId)));
        Assert.Equal(new CourtOrderRestoreReport(3, 0, 0, 0, 0), await CheckAsync());
    }

    // ---- The journal ----

    /// <summary>
    /// It holds what the order did by id: enough to do it again, and nothing of who was wrongly named. A version of the system that does not know such a
    /// line reads that it cannot carry it out, by its format, and hides the record.
    /// </summary>
    [Fact]
    public async Task The_journal_says_who_took_the_place_and_not_whose_it_was()
    {
        var real = await RealAsync();
        var (r, filing, _) = await PutRightAsync(real);

        var entry = await EntryOfArrestAsync();

        Assert.Equal(3, entry.Format);
        var content = JsonDocument.Parse(entry.Content).RootElement;
        Assert.Equal((CourtOrders.GivenFalsely, real), (content.GetProperty("identity").GetProperty("basis").GetString(), content.GetProperty("identity").GetProperty("substituteNameId").GetGuid()));
        Assert.Contains(filing.ToString(), entry.Content, StringComparison.OrdinalIgnoreCase);
        foreach (var never in new object[] { r.NameId, "Quillfeather", "Marlowe", "Vexley", "Wexcombe", "Harbour", "Feather" })
            Assert.DoesNotContain(never.ToString()!, entry.Content, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What this system would not have written is not acted on: the arrest is hidden, and nothing of it is changed.</summary>
    [Theory]
    [InlineData("the whole arrest goes")]
    [InlineData("a name record goes")]
    [InlineData("without how it happened")]
    [InlineData("a basis nobody knows")]
    [InlineData("in a format that has no identity")]
    [InlineData("a row moved that did not go")]
    public async Task An_entry_this_system_would_not_have_written_hides_the_arrest_and_changes_nothing(string how)
    {
        var (r, _, _) = await PutRightAsync(await RealAsync());
        var entry = await EntryOfArrestAsync();
        await RewriteAsync(json =>
        {
            switch (how)
            {
                case "the whole arrest goes": json["rows"]!["Arrests"] = new JsonArray(r.ArrestId.ToString("D")); break;
                case "a name record goes": json["rows"]!["Names"] = new JsonArray(r.NameId.ToString("D")); break;
                case "without how it happened": json.Remove("identity"); break;
                case "a basis nobody knows": json["identity"]!["basis"] = "Because"; break;
                case "a row moved that did not go": json["identity"]!["moved"]!["NameAliases"] = new JsonArray(Guid.NewGuid().ToString("D")); break;
            }
        }, format: how.Contains("format", StringComparison.Ordinal) ? 2 : null, of: entry);
        await RestoreAsync();

        var report = await CheckAsync();

        Assert.Equal(0, report.RemovedAgain);
        Assert.True(report.Unresolved + report.Damaged > 0);
        Assert.True((await MarksOfAsync(r.ArrestId)).HasFlag(RecordRestrictions.HeldForCourtOrder));
        await using var db = CreateDb();
        Assert.Equal((Guid?)r.NameId, (await db.Arrests.IgnoreQueryFilters().SingleAsync(a => a.Id == r.ArrestId)).NameId);
        Assert.True(await db.Names.AnyAsync(n => n.Id == r.NameId));
    }
}
