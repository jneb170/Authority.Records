using System.Text;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Citations.Commands.UnlinkCitationFromIncident;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Reports.Public;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>Orders over the situations a records unit meets (roadmap 1.20 PR 4b), beside the plain arrest of the other tests.</summary>
public sealed class CourtOrderExecutorScenarioTests : CourtOrderExecutorHarness
{
    /// <summary>Tables that name a removed record until something else reaches them: the trail, and the orders themselves.</summary>
    private static readonly string[] Reached = [.. MayNameIt, "CourtOrderSetAsides"];

    [Fact]
    public async Task A_whole_matter_goes_report_case_filing_copies_files_and_the_person()
    {
        var r = await ArrestAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "Taken from the till."));
        var citation = await CitationAsync(r.NameId, "CT-26-CO1", r.IncidentNumber);
        var caseId = await OpenCaseAsync(r.IncidentId);
        var filing = await FileAsync(caseId, r.NameId, r.ArrestId);
        await IssueReleaseCopyAsync(await DraftReleaseCopyAsync(r.IncidentId));
        await WithoutRequestTextAsync();
        await AddFileAsync(AttachmentOwnerTypes.Incident, r.IncidentId);
        await AddFileAsync(AttachmentOwnerTypes.Citation, citation);
        await AddFileAsync(AttachmentOwnerTypes.Case, caseId);
        await AddFileAsync(AttachmentOwnerTypes.Name, r.NameId);
        await Send(new PrintArrestReportCommand(Id: r.ArrestId, Recipient: "Harris County DA"));
        await Send(new PrintNameReportCommand(Id: r.NameId));
        await DeliverOutboxAsync();
        Assert.Equal(4, RecordFiles.Files.Count);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId),
            (CourtOrders.CitationRecord, citation), (CourtOrders.CaseRecord, caseId), (CourtOrders.NameRecord, r.NameId));

        await CarryOutAsync(orderId);

        object[] gone = [r.ArrestId, r.IncidentId, citation, caseId, r.NameId, filing, "AR-26-CO1", "CT-26-CO1", "from the till", "Larkspur"];
        Assert.Empty(await TracesAsync(gone, Reached));
        // The person's name is left where the order keeps it, and in the trail; nowhere else.
        Assert.Equal(["CourtOrders.SubjectName"], await TracesAsync(["Quillfeather"], "AuditTrailEntries", "AuditEntrySubjects"));
        Assert.Empty(RecordFiles.Files);
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        await Send(new RebuildReadModelsCommand());
        Assert.Empty(await TracesAsync(gone, Reached));

        await using var db = CreateDb();
        Assert.Equal(5, (await db.CourtOrders.SingleAsync(o => o.Id == orderId)).ScopeLines.Count(l => l.JournalEntryId != null));
        await using var accounts = CreateAccountsDb();
        Assert.Equal(5, await accounts.CourtOrderJournalEntries.CountAsync(e => e.CompletedAtUtc != null));
        // The copies outlive the rows they were read from, with who has them.
        var kinds = (await CopiesAsync(orderId)).Copies.Select(c => c.Kind).ToList();
        Assert.Contains(CourtOrders.ProsecutorFilingCopy, kinds);
        Assert.Contains(CourtOrders.ReleasedCopy, kinds);
        Assert.Equal(2, kinds.Count(k => k == CourtOrders.PrintedCopy));
    }

    [Fact]
    public async Task A_locked_a_waiting_and_a_deleted_arrest_go_all_the_same_and_saving_one_afterwards_finds_nothing()
    {
        var locked = await ArrestAsync("AR-26-LOCK");
        var waiting = await ArrestAsync("AR-26-WAIT", "Fennimore", "Fenn");
        var deleted = await ArrestAsync("AR-26-GONE", "Holder", "Hal");
        Assert.All((Record[])[locked, waiting, deleted], r => WithoutTextAsync(r.IncidentId).GetAwaiter().GetResult());
        await Send(new AcquireArrestLockCommand(locked.ArrestId));
        await Send(new SoftDeleteArrestCommand(deleted.ArrestId));
        Guid version;
        await using (var db = CreateDb())
        {
            await db.Arrests.Where(a => a.Id == waiting.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.ReviewStatus, ReviewStatuses.Pending));
            version = await db.Arrests.Where(a => a.Id == locked.ArrestId).Select(a => a.ContentVersion).SingleAsync();
        }
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, locked.ArrestId), (CourtOrders.ArrestRecord, waiting.ArrestId),
            (CourtOrders.ArrestRecord, deleted.ArrestId));

        await CarryOutAsync(orderId);

        Assert.Empty(await TracesAsync([locked.ArrestId, waiting.ArrestId, deleted.ArrestId], Reached));
        // The page that was open on the locked one saves to nothing, and brings nothing back.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new SaveArrestPageCommand(
            locked.ArrestId, locked.NameId, DateTime.UtcNow.Date.AddDays(-30), null, "AR-26-LOCK", ExpectedVersion: version)));
        await using var after = CreateDb();
        Assert.Empty(await after.Arrests.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task A_record_kept_in_ordinary_use_is_done_and_nothing_about_it_changes()
    {
        var r = await ArrestAsync();
        var citation = await CitationAsync(r.NameId, "CT-26-KEEP");
        await WithoutTextAsync(r.IncidentId);
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.CitationRecord, citation, CourtOrders.Retain,
            Note: "Paragraph 6 of the order.", RetainClosed: false));
        await ConfirmAsync(orderId);
        await using var db = CreateDb();
        var before = await db.Citations.AsNoTracking().Where(c => c.Id == citation).Select(c => c.ContentVersion).SingleAsync();

        await CarryOutAsync(orderId);

        Assert.Equal(before, await db.Citations.AsNoTracking().Where(c => c.Id == citation).Select(c => c.ContentVersion).SingleAsync());
        Assert.Equal(1, await db.CitationReadModels.CountAsync(c => c.Id == citation));
        var lines = (await db.CourtOrders.AsNoTracking().SingleAsync(o => o.Id == orderId)).ScopeLines;
        Assert.All(lines, l => Assert.NotNull(l.DoneAtUtc));
        Assert.Null(lines.Single(l => l.RecordId == citation).JournalEntryId);
        await using var accounts = CreateAccountsDb();
        Assert.Equal(r.ArrestId, System.Text.Json.JsonSerializer.Deserialize<CourtOrderJournalContent>(
            (await accounts.CourtOrderJournalEntries.SingleAsync()).Content, System.Text.Json.JsonSerializerOptions.Web)!.RecordId);
    }

    [Fact]
    public async Task What_was_released_or_published_of_a_report_that_stays_loses_the_arrest()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var withArrest = await DraftReleaseCopyAsync(r.IncidentId);
        await IssueReleaseCopyAsync(withArrest);
        var withoutArrest = await DraftReleaseCopyAsync(r.IncidentId, key => !key.StartsWith("arrest.", StringComparison.Ordinal));
        await IssueReleaseCopyAsync(withoutArrest);
        var other = Guid.NewGuid();
        await PublishBlotterAsync(r, other);
        await using (var db = CreateDb())
        {
            Assert.Equal(2, await db.ReleaseCopyFiles.CountAsync());
        }
        await WithoutRequestTextAsync();
        Assert.Contains("ReleaseCopyDecisions.ElementKey", await TracesAsync([r.ArrestId]));

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        Assert.Empty(await TracesAsync([r.ArrestId, "AR-26-CO1"], Reached));
        await using var after = CreateDb();
        // Both copies' rows stay: that they were released is the agency's record. Only the file the arrest was left in goes.
        Assert.Equal(2, await after.ReleaseCopies.CountAsync());
        Assert.Equal([withoutArrest], await after.ReleaseCopyFiles.Select(f => f.CopyId).ToListAsync());
        Assert.Empty(await after.IssuedPublicOutputFiles.ToListAsync());
        var issued = Assert.Single(await after.IssuedPublicOutputs.ToListAsync());
        Assert.Equal([other], issued.Records.Select(x => x.RecordId));
        var content = PublicOutputContent.Deserialize<BlotterContent>((await after.PreparedPublicOutputs.SingleAsync()).ContentJson);
        Assert.Equal([other], content.Rows.Select(x => x.RecordId));
    }

    [Fact]
    public async Task What_was_released_of_a_report_the_arrest_was_taken_off_since_loses_the_arrest_too()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await IssueReleaseCopyAsync(await DraftReleaseCopyAsync(r.IncidentId));
        await WithoutRequestTextAsync();
        await Send(new UnlinkArrestFromIncidentCommand(r.ArrestId, r.IncidentId));
        await using (var db = CreateDb())
        {
            Assert.Empty(await db.IncidentArrestLinks.ToListAsync());
            Assert.Equal(1, await db.ReleaseCopyFiles.CountAsync());
        }

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        Assert.Empty(await TracesAsync([r.ArrestId, "AR-26-CO1"], Reached));
        await using var after = CreateDb();
        Assert.Equal(1, await after.ReleaseCopies.CountAsync());
        Assert.Empty(await after.ReleaseCopyFiles.ToListAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_age_asked_about_on_another_rows_of_a_published_blotter_does_not_keep_the_record(bool ofCitation)
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var citation = await CitationAsync(r.NameId, "CT-26-AGE", r.IncidentNumber);
        // The incident's row, held until the ages of the person arrested and of the person cited were confirmed (D39).
        var person = $"name.{r.NameId:N}";
        var row = new BlotterRowContent($"incident.{r.IncidentId:D}", AuditSubjects.Incident, r.IncidentId, "26-OTHER", BlotterTreatment.Full,
            [
                new BlotterHeldPerson($"arrest.{r.ArrestId}.{person}", "A person arrested", true),
                new BlotterHeldPerson($"citation.{citation}.{person}", "A person cited", true),
            ],
            false, new BlotterPrintedRow("Incident", "26-OTHER", "Monday", "Theft", null, "Open", null));
        await using (var db = CreateDb())
        {
            var now = DateTime.UtcNow;
            var file = Encoding.UTF8.GetBytes("the blotter as published");
            var prepared = PreparedPublicOutput.PrepareBlotter(JurisdictionId, AgencyA, Today,
                PublicOutputContent.Serialize(new BlotterContent(Today, [row], "", [])), new string('a', PublicOutputs.Sha256Length), 1, 0, [], UserA, now);
            var issued = IssuedPublicOutput.Issue(prepared, Guid.NewGuid(), "P-2026-000778", IssuedPublicOutputFile.HashOf(file),
                [(AuditSubjects.Incident, r.IncidentId)], [], null, UserB, now);
            prepared.MarkIssued(issued.Id);
            db.PreparedPublicOutputs.Add(prepared);
            db.IssuedPublicOutputs.Add(issued);
            db.IssuedPublicOutputFiles.Add(IssuedPublicOutputFile.For(issued, file, now));
            await db.SaveChangesAsync();
        }
        var (type, gone, kept) = ofCitation ? (CourtOrders.CitationRecord, citation, "A person arrested") : (CourtOrders.ArrestRecord, r.ArrestId, "A person cited");

        await CarryOutAsync(await ConfirmedAsync((type, gone)));

        Assert.Empty(await TracesAsync([gone], Reached));
        await using var after = CreateDb();
        var left = Assert.Single(PublicOutputContent.Deserialize<BlotterContent>((await after.PreparedPublicOutputs.SingleAsync()).ContentJson).Rows);
        Assert.Equal((r.IncidentId, kept), (left.RecordId, Assert.Single(left.HeldPeople).Label));
        // Nothing of the person was printed on that row, so the file as published stays.
        Assert.Equal(1, await after.IssuedPublicOutputFiles.CountAsync());
    }

    [Fact]
    public async Task What_was_confirmed_of_a_citation_on_a_released_copy_goes_with_the_citation()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var citation = await CitationAsync(await CreateNameAsync("Cited", "Cora", null), "CT-26-AGE", r.IncidentNumber);
        var copyId = await DraftReleaseCopyAsync(r.IncidentId);
        var asked = (await Send(new GetReleaseCopyQuery(copyId)))!.RequiredConfirmations;
        Assert.Contains(asked, c => c.Key.Contains(citation.ToString("D"), StringComparison.Ordinal));
        await Send(new SetReleaseCopyDecisionsCommand(copyId, null, [], asked.Select(c => new ReleaseConfirmationEntry(ReleaseCopies.AgeConfirmation, c.Key)).ToList()));
        await IssueReleaseCopyAsync(copyId);
        await WithoutRequestTextAsync();
        await Send(new UnlinkCitationFromIncidentCommand(citation, r.IncidentId));
        Assert.Contains("ReleaseCopyConfirmations.Key", await TracesAsync([citation]));

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.CitationRecord, citation)));

        Assert.Empty(await TracesAsync([citation], Reached));
        await using var after = CreateDb();
        // The copy never showed the citation: its file stays.
        Assert.Equal((1, 1), (await after.ReleaseCopies.CountAsync(), await after.ReleaseCopyFiles.CountAsync()));
    }

    [Fact]
    public async Task The_trail_does_not_say_which_record_that_stays_an_order_reached()
    {
        // The one juvenile on the report: with the arrest gone it is no longer a juvenile's, and its flag is computed again.
        var r = await ArrestAsync(born: DateTime.UtcNow.Date.AddYears(-15));
        await WithoutTextAsync(r.IncidentId);
        await using (var db = CreateDb())
            Assert.True(await db.RestrictedRecords.AnyAsync(x => x.RecordId == r.IncidentId && (x.Restrictions & (int)RecordRestrictions.Juvenile) != 0));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        HashSet<Guid> already;
        await using (var db = CreateDb())
            already = [.. await db.AuditLogReadModels.Select(a => a.Id).ToListAsync()];

        await CarryOutAsync(orderId);
        await DeliverOutboxAsync();

        await using var after = CreateDb();
        Assert.False(await after.RestrictedRecords.AnyAsync(x => x.RecordId == r.IncidentId && (x.Restrictions & (int)RecordRestrictions.Juvenile) != 0));
        var written = (await after.AuditLogReadModels.AsNoTracking().ToListAsync()).Where(a => !already.Contains(a.Id)).ToList();
        Assert.Contains(written, a => a.ActionType == "RecordRestrictionsRecomputed");
        var text = System.Text.Json.JsonSerializer.Serialize(written.Select(a => new { a.AggregateId, a.RestrictedRecordId, a.Message, a.Payload, Subjects = a.Subjects.Select(s => s.RecordId) }));
        Assert.All((Guid[])[r.IncidentId, r.ArrestId, r.NameId], id => Assert.DoesNotContain(id.ToString("D"), text, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_copy_of_an_incident_is_shown_only_to_who_can_open_the_incident_whatever_became_of_it()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await IssueReleaseCopyAsync(await DraftReleaseCopyAsync(r.IncidentId));
        await WithoutRequestTextAsync();
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, r.IncidentId, RestrictionCategories.Sensitive, "Officer involved."));
        await using (var db = CreateDb()) // the reason is a text too, on a report that stays
            await db.Database.ExecuteSqlRawAsync("UPDATE \"RecordRestrictionLedger\" SET \"Reason\" = ''");
        var without = Clerk.Where(p => p != Permissions.RestrictedSensitive).ToHashSet();
        async Task<(int Shown, int HiddenCopies, int HiddenLines)> ReleasedAsync(Guid orderId, IReadOnlySet<string> permissions)
        {
            ActAs(UserB, AgencyA); // who did not write the report
            ActWith(permissions);
            var list = await CopiesAsync(orderId);
            ActAs(UserA, AgencyA);
            ActWith(Clerk);
            return (list.Copies.Count(c => c.Kind == CourtOrders.ReleasedCopy), list.HiddenCopyCount, list.HiddenLineCount);
        }

        // The incident is on the order too, beside its arrest, which this clerk can open.
        var both = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        Assert.Equal((1, 0, 0), await ReleasedAsync(both, Clerk));
        Assert.Equal((0, 1, 1), await ReleasedAsync(both, without));

        // It is not on this one, and the copy says so once the order is carried out.
        var first = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(first);
        Assert.Equal((1, 0, 0), await ReleasedAsync(first, Clerk));
        Assert.Equal((0, 1, 0), await ReleasedAsync(first, without));

        // A later order takes the incident: nobody can be asked whether they could open it, and the copy is on that order's list.
        var second = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId));
        await CarryOutAsync(second);
        Assert.Equal((0, 1, 0), await ReleasedAsync(first, without));
        Assert.Equal((1, 0, 0), await ReleasedAsync(second, Clerk));
        Assert.Equal((0, 0, 1), await ReleasedAsync(second, without));
    }

    /// <summary>A records request is a record of its own and stays, so its words too wait for the review of PR 5.</summary>
    private async Task WithoutRequestTextAsync()
    {
        await using var db = CreateDb();
        await db.ReleaseRequests.ExecuteUpdateAsync(s => s.SetProperty(x => x.Description, string.Empty).SetProperty(x => x.ClosingSummary, (string?)null));
        await db.Database.ExecuteSqlRawAsync("UPDATE \"ReleaseRequestEntries\" SET \"Note\" = NULL");
    }

    private async Task PublishBlotterAsync(Record r, Guid other)
    {
        var now = DateTime.UtcNow;
        BlotterRowContent Row(string type, Guid id, string number) => new($"{type.ToLowerInvariant()}.{id:D}", type, id, number, BlotterTreatment.Full, [], false,
            new BlotterPrintedRow(type, number, "Monday", "Theft", null, null, null));
        var file = Encoding.UTF8.GetBytes("the blotter as published");
        var sha = IssuedPublicOutputFile.HashOf(file);
        await using var db = CreateDb();
        var prepared = PreparedPublicOutput.PrepareBlotter(JurisdictionId, AgencyA, Today,
            PublicOutputContent.Serialize(new BlotterContent(Today, [Row(AuditSubjects.Arrest, r.ArrestId, "AR-26-CO1"), Row(AuditSubjects.Incident, other, "26-OTHER")], "", [])),
            new string('a', PublicOutputs.Sha256Length), 2, 0, [], UserA, now);
        var issued = IssuedPublicOutput.Issue(prepared, Guid.NewGuid(), "P-2026-000777", sha,
            [(AuditSubjects.Arrest, r.ArrestId), (AuditSubjects.Incident, other)], [], null, UserB, now);
        prepared.MarkIssued(issued.Id);
        db.PreparedPublicOutputs.Add(prepared);
        db.IssuedPublicOutputs.Add(issued);
        db.IssuedPublicOutputFiles.Add(IssuedPublicOutputFile.For(issued, file, now));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task A_photograph_that_is_another_arrests_too_stays_that_arrests()
    {
        var r = await ArrestWithEverythingAsync();
        var second = await ArrestAsync("AR-26-SEC", "Harbinger", "Odalys", new DateTime(1971, 2, 4));
        await using (var db = CreateDb())
        {
            db.MugshotLinks.Add(new MugshotLink(JurisdictionId, r.PhotoId, MugshotOwnerTypes.Arrest, second.ArrestId, UserA, isPrimary: true, 0));
            await db.SaveChangesAsync();
        }

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        await using var after = CreateDb();
        Assert.Equal(1, await after.Mugshots.CountAsync(m => m.Id == r.PhotoId));
        Assert.Equal(1, await after.MugshotLinks.CountAsync(l => l.MugshotId == r.PhotoId && l.OwnerId == second.ArrestId));
        Assert.Contains(StoredFiles.Files.Keys, k => k.Contains(r.PhotoId.ToString("N"), StringComparison.OrdinalIgnoreCase));
        Assert.Empty(await TracesAsync([r.ArrestId], Reached));
    }

    [Fact]
    public async Task A_file_that_will_not_delete_keeps_the_order_open_and_is_tried_again()
    {
        var r = await ArrestWithEverythingAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        RecordFiles.FailDelete = _ => new IOException("The disk is read-only.");

        await CarryOutAsync(orderId); // the records are gone for good: this is not a refusal

        Assert.Null(await Send(new GetArrestByIdQuery(r.ArrestId)));
        Assert.Equal(CourtOrders.Confirmed, (await GetAsync(orderId)).Status);
        await using (var db = CreateDb())
        {
            var left = Assert.Single(await db.CourtOrderPendingFiles.ToListAsync());
            Assert.Equal((CourtOrderPendingFile.RecordFileStore, 1), (left.Store, left.Attempts));
        }
        Assert.Single(StoredFiles.Files); // the photograph, in the other store, went

        RecordFiles.FailDelete = null;
        await AfterCommit.RunAsync(null, CancellationToken.None);

        Assert.Empty(RecordFiles.Files);
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        await using var after = CreateDb();
        Assert.Empty(await after.CourtOrderPendingFiles.ToListAsync());
    }

    [Fact]
    public async Task A_line_on_a_restricted_record_stays_hidden_from_whoever_could_not_open_it()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var plain = await CitationAsync(r.NameId, "CT-26-PLAIN");
        await Send(new PrintArrestReportCommand(Id: r.ArrestId, Recipient: "Harris County DA"));
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, r.ArrestId, RestrictionCategories.Sensitive, "Officer involved."));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.CitationRecord, plain));

        await CarryOutAsync(orderId);

        Assert.All((await GetAsync(orderId)).ScopeLines, l => Assert.True(l.Readable));
        Assert.Contains((await CopiesAsync(orderId)).Copies, c => c.Recipient == "Harris County DA");

        ActWith(Clerk.Where(p => p != Permissions.RestrictedSensitive).ToHashSet());
        var seen = (await GetAsync(orderId)).ScopeLines;
        var hidden = Assert.Single(seen, l => !l.Readable);
        Assert.Equal((null, null, null), (hidden.RecordType, hidden.RecordId, hidden.RecordNumber));
        Assert.Equal(plain, Assert.Single(seen, l => l.Readable).RecordId);
        Assert.DoesNotContain((await CopiesAsync(orderId)).Copies, c => c.Recipient == "Harris County DA");
    }
}
