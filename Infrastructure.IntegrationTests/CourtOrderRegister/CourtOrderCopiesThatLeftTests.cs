using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.LinkArrestToIncident;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Attachments.Commands.DownloadAttachment;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.Cases.Commands.FileCase;
using Modules.Records.Application.Cases.Commands.StartCaseFiling;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateInvolvement;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Factories;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The copies that left the agency (roadmap 1.20 PR 4, D30) through the real pipeline on SQLite: one list from every store that
/// says a record in the scope went out, each copy once, never what it said, and only for the records the clerk can open.
/// </summary>
public sealed class CourtOrderCopiesThatLeftTests : CourtOrderCarryOutHarness
{
    private async Task<Guid> LineOfAsync(Guid orderId, Guid recordId) =>
        (await GetAsync(orderId)).ScopeLines.Single(l => l.RecordId == recordId).Id;

    [Fact]
    public async Task A_print_and_an_exported_list_are_listed_with_who_made_them_for_whom_and_nothing_else_is()
    {
        UserNames[UserA] = "Pat Printer";
        var r = await ArrestAsync();
        var other = await ArrestAsync("AR-26-OTHER", "Bystander", "Ollie", new DateTime(1971, 2, 3));
        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Assert.Empty((await CopiesAsync(orderId)).Copies);

        await Send(new PrintArrestReportCommand(Id: r.ArrestId, Recipient: "Harris County DA"));
        await Send(new PrintArrestReportCommand(Id: other.ArrestId, Recipient: "Someone else"));
        await Send(new ExportArrestListCommand(new GetArrestsPageQuery()));
        await using (var db = CreateDb())
        {
            // One that was prepared and never handed over did not leave.
            db.RecordOutputs.Add(RecordOutput.Print(JurisdictionId, AgencyA, DateTime.UtcNow.Year, 9001, RecordOutputs.ArrestReport, RecordOutputs.Pdf,
                AuditSubjects.Arrest, r.ArrestId, r.ArrestRecordNumber, [], "Never", UserA, DateTime.UtcNow, prepared: true));
            await db.SaveChangesAsync();
        }

        var list = await CopiesAsync(orderId);

        Assert.Equal([CourtOrders.ExportedCopy, CourtOrders.PrintedCopy], list.Copies.Select(c => c.Kind).Order());
        var print = list.Copies.Single(c => c.Kind == CourtOrders.PrintedCopy);
        Assert.Equal(("Harris County DA", "Pat Printer", (Guid?)UserA, RecordOutputs.FormatLabel(RecordOutputs.Pdf)), (print.Recipient, print.ByName, print.ByUserId, print.Format));
        Assert.Matches(@"^P-\d{4}-000001$", print.Reference);
        Assert.Equal([await LineOfAsync(orderId, r.ArrestId)], print.LineIds);
        var export = list.Copies.Single(c => c.Kind == CourtOrders.ExportedCopy);
        Assert.Equal((null, RecordOutputs.FormatLabel(RecordOutputs.Csv)), (export.Recipient, export.Format));
        Assert.Equal(0, list.HiddenLineCount);
        Assert.NotEmpty(list.NotListed);
        // Nothing of what a copy said, nor another record's number.
        var json = System.Text.Json.JsonSerializer.Serialize(list);
        Assert.All(["Quillfeather", "AR-26-", "Bystander", other.ArrestId.ToString()], t => Assert.DoesNotContain(t, json));
    }

    /// <summary>The chain of custody of an item, and the record of a disposal, are printed for a court or counsel (1.11, D17): they are copies of the report's.</summary>
    [Fact]
    public async Task Prints_of_the_evidence_taken_on_a_report_are_listed_and_labels_and_receipts_are_not()
    {
        var r = await ArrestAsync();
        async Task<Guid> ItemOfAsync(Guid owner) =>
            await PlantAsync("EvidenceItems", ("OwnerType", InvolvementOwnerTypes.Arrest), ("OwnerId", owner), ("TagNumber", $"E-{owner:N}"));
        var (item, elsewhere) = (await ItemOfAsync(r.ArrestId), await ItemOfAsync(Guid.NewGuid()));
        var request = await PlantAsync("EvidenceDispositionRequests", ("RecordNumber", 8101));
        await PlantAsync("EvidenceDispositionItems", ("EvidenceDispositionRequestId", request), ("EvidenceItemId", item));
        await PlantAsync("EvidenceDispositionItems", ("EvidenceDispositionRequestId", request), ("EvidenceItemId", elsewhere));
        await using (var db = CreateDb())
        {
            var number = 9100;
            void Printed(string type, string of, Guid id, string recipient) => db.RecordOutputs.Add(RecordOutput.Print(
                JurisdictionId, AgencyA, DateTime.UtcNow.Year, ++number, type, RecordOutputs.Pdf, of, id, null, [], recipient, UserA, DateTime.UtcNow));
            Printed(RecordOutputs.EvidenceChain, AuditSubjects.EvidenceItem, item, "District court");
            Printed(RecordOutputs.EvidenceDisposition, AuditSubjects.EvidenceDisposition, request, "Defense counsel");
            Printed(RecordOutputs.EvidenceChain, AuditSubjects.EvidenceItem, elsewhere, "Someone else");
            Printed(RecordOutputs.EvidenceLabels, AuditSubjects.EvidenceItem, item, "Label printer");
            Printed(RecordOutputs.EvidenceReceipt, AuditSubjects.EvidenceItem, item, "Courier");
            await db.SaveChangesAsync();
        }
        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId));

        var list = await CopiesAsync(orderId);

        Assert.Equal(["Defense counsel", "District court"], list.Copies.Select(c => c.Recipient).Order());
        var line = await LineOfAsync(orderId, r.ArrestId);
        Assert.All(list.Copies, c => Assert.Equal((CourtOrders.PrintedCopy, line), (c.Kind, Assert.Single(c.LineIds))));
        Assert.Contains(list.NotListed, said => said.StartsWith("Labels and hand-off receipts for evidence", StringComparison.Ordinal));
    }

    [Fact]
    public async Task One_export_with_two_of_the_orders_records_is_one_copy_and_a_merged_names_prints_are_its_survivors()
    {
        var r = await ArrestAsync();
        var second = await ArrestAsync("AR-26-CO2", "Quillfeather", "M", new DateTime(1990, 4, 12));
        await Send(new PrintNameReportCommand(Id: second.NameId));
        await Send(new ExportArrestListCommand(new GetArrestsPageQuery()));
        await Send(new MergeNamesCommand(r.NameId, second.NameId, [], "Same person"));

        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.ArrestRecord, second.ArrestId), (CourtOrders.NameRecord, r.NameId));
        var copies = (await CopiesAsync(orderId)).Copies;

        Assert.Equal(new[] { await LineOfAsync(orderId, r.ArrestId), await LineOfAsync(orderId, second.ArrestId) }.Order(),
            Assert.Single(copies, c => c.Kind == CourtOrders.ExportedCopy).LineIds.Order());
        Assert.Equal([await LineOfAsync(orderId, r.NameId)], Assert.Single(copies, c => c.Kind == CourtOrders.PrintedCopy).LineIds);
    }

    [Fact]
    public async Task A_list_exported_with_one_record_in_it_is_a_copy()
    {
        // The trail keeps a file's only record on the row itself, and several records beside it.
        var r = await ArrestAsync();
        await Send(new ExportArrestListCommand(new GetArrestsPageQuery()));

        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId));

        Assert.Equal(CourtOrders.ExportedCopy, Assert.Single((await CopiesAsync(orderId)).Copies).Kind);
    }

    [Fact]
    public async Task A_deleted_records_copies_are_listed()
    {
        var r = await ArrestAsync();
        await Send(new PrintArrestReportCommand(Id: r.ArrestId, Recipient: "Harris County DA"));
        await Send(new SoftDeleteArrestCommand(r.ArrestId));

        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId));

        Assert.Equal("Harris County DA", Assert.Single((await CopiesAsync(orderId)).Copies).Recipient);
    }

    [Fact]
    public async Task A_filing_and_its_packet_are_copies_of_the_report_the_case_and_the_arrest()
    {
        var r = await ArrestAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "Taken from the till."));
        var filingId = await FileAsync(await OpenCaseAsync(r.IncidentId), r.NameId, r.ArrestId);
        await Send(new ExportFilingPacketCommand(filingId, 1));

        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        var copies = (await CopiesAsync(orderId)).Copies;

        Assert.Equal([CourtOrders.FilingPacketCopy, CourtOrders.ProsecutorFilingCopy], copies.Select(c => c.Kind).Order());
        var filed = copies.Single(c => c.Kind == CourtOrders.ProsecutorFilingCopy);
        Assert.Equal(("District Attorney", "Filing 1", (Guid?)UserA), (filed.Recipient, filed.Reference, filed.ByUserId));
        Assert.Equal("Filing 1, disclosure 1", copies.Single(c => c.Kind == CourtOrders.FilingPacketCopy).Reference);
        Assert.All(copies, c => Assert.Equal(2, c.LineIds.Count));
        Assert.DoesNotContain("Doyle", System.Text.Json.JsonSerializer.Serialize(copies));
    }

    [Fact]
    public async Task Another_defendants_filing_is_a_copy_only_when_its_packet_names_the_person()
    {
        // Two people arrested on one report; the prosecutor was sent the other one's filing. The packet lists the people on the report and
        // its arrests: the order's person is on it only once they are an involvement of the report or their arrest is on it.
        var r = await ArrestAsync();
        var otherName = await CreateNameAsync("Codefendant", "Cole", new DateTime(1985, 1, 1));
        await Send(new CreateArrestCommand(
            otherName, DateTime.UtcNow.Date.AddDays(-30).AddHours(11), [r.IncidentNumber], "AR-26-CO9"));
        Guid otherArrest;
        await using (var db = CreateDb())
            otherArrest = await db.Arrests.Where(a => a.NameId == otherName).Select(a => a.Id).SingleAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "Two people were seen."));
        var caseId = await OpenCaseAsync(r.IncidentId);
        await Send(new UnlinkArrestFromIncidentCommand(r.ArrestId, r.IncidentId));
        await FileAsync(caseId, otherName, otherArrest);
        await Send(new LinkArrestToIncidentCommand(r.ArrestId, r.IncidentId));

        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Assert.Empty((await CopiesAsync(orderId)).Copies);

        // A draft of the other one's next filing is taken out: nothing kept says whom it named, so it counts.
        var draft = await DraftFilingAsync(caseId, otherName, otherArrest);
        await Send(new ExportFilingPacketCommand(draft, null));
        var preview = Assert.Single((await CopiesAsync(orderId)).Copies);
        Assert.Equal((CourtOrders.FilingPacketCopy, "Filing 2, draft"), (preview.Kind, preview.Reference));

        // With their arrest on the report, which the packet lists though nothing is on it.
        await FileAsync(caseId, otherName, otherArrest);
        Assert.Equal(["Filing 3"], await FiledAsync());

        // Without it, but named on the report.
        await Send(new UnlinkArrestFromIncidentCommand(r.ArrestId, r.IncidentId));
        await Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, r.IncidentId, r.NameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        await FileAsync(caseId, otherName, otherArrest);
        await Send(new LinkArrestToIncidentCommand(r.ArrestId, r.IncidentId));
        Assert.Equal(["Filing 3", "Filing 4"], await FiledAsync());

        async Task<IEnumerable<string?>> FiledAsync() =>
            (await CopiesAsync(orderId)).Copies.Where(c => c.Kind == CourtOrders.ProsecutorFilingCopy).Select(c => c.Reference).Order();
    }

    /// <summary>
    /// A filing that names no arrest sends the narratives and files of those of its defendant's that were on the report (the owner's ruling of 26
    /// December 2026): it is a copy of the arrest once the arrest is off the report too.
    /// </summary>
    [Theory]
    [InlineData(OfArrest.Narrative)]
    [InlineData(OfArrest.File)]
    [InlineData(OfArrest.WordOfFile)]
    [InlineData(OfArrest.Photo)]
    [InlineData(OfArrest.Listed)]
    public async Task A_filing_that_was_sent_something_of_the_arrest_is_a_copy_of_it_whatever_it_names(OfArrest sent)
    {
        var r = await ArrestAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "Taken from the till."));
        await Send(new ExportFilingPacketCommand(await FileAndTakeOffReportAsync(r, sent), 1));

        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Assert.Equal([(CourtOrders.FilingPacketCopy, "Filing 1, disclosure 1"), (CourtOrders.ProsecutorFilingCopy, "Filing 1")],
            (await CopiesAsync(orderId)).Copies.Select(c => (c.Kind, c.Reference)).Order());
    }

    /// <summary>A filing sends the narratives and files of the report's citations too, whosever they are (the owner's second ruling of 26 December 2026).</summary>
    [Theory]
    [InlineData(OfArrest.Narrative)]
    [InlineData(OfArrest.File)]
    [InlineData(OfArrest.Listed)]
    public async Task A_filing_that_was_sent_something_of_a_citation_is_a_copy_of_it(OfArrest sent)
    {
        var r = await ArrestAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "Taken from the till."));

        var orderId = await OrderAsync((CourtOrders.CitationRecord, await FileWithCitationTakenOffReportAsync(r, sent)));
        Assert.Equal([(CourtOrders.FilingPacketCopy, "Filing 1, disclosure 1"), (CourtOrders.ProsecutorFilingCopy, "Filing 1")],
            (await CopiesAsync(orderId)).Copies.Select(c => (c.Kind, c.Reference)).Order());
    }

    [Fact]
    public async Task A_citations_form_its_files_and_its_report_accepted_by_hand_are_copies()
    {
        var r = await ArrestAsync();
        var citationId = await CitationAsync(r.NameId, "CT-26-CO1", r.IncidentNumber);
        long number;
        await using (var db = CreateDb())
            number = await db.Citations.Where(c => c.Id == citationId).Select(c => c.RecordNumber).SingleAsync();
        await Send(new RecordCitationFormPrintCommand(number));
        await Send(new DownloadAttachmentCommand(await AddFileAsync(AttachmentOwnerTypes.Citation, citationId)));
        await AcceptByHandAsync(citationId);
        // The incident is released: no copy of it ever holds a linked citation.
        await IssueReleaseCopyAsync(await DraftReleaseCopyAsync(r.IncidentId));

        var orderId = await OrderAsync((CourtOrders.CitationRecord, citationId));
        var copies = (await CopiesAsync(orderId)).Copies;

        Assert.Equal([CourtOrders.DownloadedFileCopy, CourtOrders.PrintedCopy, CourtOrders.StateReportCopy], copies.Select(c => c.Kind).Order(StringComparer.Ordinal));
        var accepted = copies.Single(c => c.Kind == CourtOrders.StateReportCopy);
        Assert.Equal((CourtOrderCopies.StateProgram, Today, "DPS-5512", (Guid?)UserB), (accepted.Recipient, accepted.On, accepted.Reference, accepted.ByUserId));
    }

    [Fact]
    public async Task An_issued_release_copy_names_the_requester_and_reaches_an_arrest_left_in_it()
    {
        var r = await ArrestAsync();
        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var copyId = await DraftReleaseCopyAsync(r.IncidentId);
        Assert.Empty((await CopiesAsync(orderId)).Copies); // a draft has not left
        await IssueReleaseCopyAsync(copyId);

        var released = Assert.Single((await CopiesAsync(orderId)).Copies);
        Assert.Equal((CourtOrders.ReleasedCopy, "Quentin Requesterly, The Daily Example", (Guid?)UserB), (released.Kind, released.Recipient, released.ByUserId));
        Assert.EndsWith(", copy 1", released.Reference);

        // With the report itself on the order, still one copy: the output log's row for it is not a second.
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        Assert.Equal(2, Assert.Single((await CopiesAsync(orderId)).Copies).LineIds.Count);
    }

    [Fact]
    public async Task An_issued_blotter_and_the_reports_to_the_state_are_copies()
    {
        var r = await ArrestAsync();
        var held = await ArrestAsync("AR-26-HELD", "Holder", "Hal", new DateTime(1960, 1, 1));
        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.ArrestRecord, held.ArrestId));
        var arrestLine = await LineOfAsync(orderId, r.ArrestId);
        await IssueBlotterAsync(r.ArrestId);
        await PrepareStateReportAsync(r.ArrestId, (held.ArrestId, held.ArrestRecordNumber));

        var copies = (await CopiesAsync(orderId)).Copies;
        var blotter = Assert.Single(copies); // the submission is prepared and has not left
        Assert.Equal((CourtOrders.MediaBlotterCopy, CourtOrderCopies.Public, "P-2026-000777"), (blotter.Kind, blotter.Recipient, blotter.Reference));
        Assert.Equal([arrestLine], blotter.LineIds);

        var sentOn = await SendStateReportAsync();
        var state = Assert.Single((await CopiesAsync(orderId)).Copies, c => c.Kind == CourtOrders.StateReportCopy);
        Assert.Equal((CourtOrderCopies.StateProgram, sentOn, (Guid?)UserB), (state.Recipient, state.On, state.ByUserId));
        Assert.Equal([arrestLine], state.LineIds);
    }

    [Fact]
    public async Task The_copies_of_a_record_the_clerk_cannot_open_are_counted_and_never_shown()
    {
        var r = await ArrestAsync("AR-26-JUV", "Quillfeather", "Marlowe", DateTime.UtcNow.Date.AddYears(-14));
        var adult = await ArrestAsync("AR-26-ADULT", "Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        await Send(new PrintArrestReportCommand(Id: r.ArrestId, Recipient: "Juvenile court"));
        await Send(new PrintArrestReportCommand(Id: adult.ArrestId, Recipient: "Harris County DA"));
        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.ArrestRecord, adult.ArrestId));

        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedJuvenile])));
        var seen = await CopiesAsync(orderId);
        Assert.Equal((1, "Harris County DA"), (seen.HiddenLineCount, Assert.Single(seen.Copies).Recipient));

        ActWith(new HashSet<string>(Clerk.Except([Permissions.CourtOrderCarryOut])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => CopiesAsync(orderId));
        ActWith(new HashSet<string>(Clerk.Except([Permissions.CourtOrderRead])));
        Assert.Null(await Send(new GetCourtOrderCopiesThatLeftQuery(orderId)));
        ActAs(UserB, AgencyB);
        ActWith(Clerk);
        Assert.Null(await Send(new GetCourtOrderCopiesThatLeftQuery(orderId)));
    }

    [Fact]
    public async Task The_copies_of_a_linked_report_the_clerk_cannot_open_are_counted_and_never_shown()
    {
        // The arrest is open to this clerk and its report is not: the filing's number and the requester are the report's.
        var r = await ArrestAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "Taken from the till."));
        await FileAsync(await OpenCaseAsync(r.IncidentId), r.NameId, r.ArrestId);
        await IssueReleaseCopyAsync(await DraftReleaseCopyAsync(r.IncidentId));
        await AcceptByHandAsync(r.IncidentId, NibrsReportSourceKind.Incident);
        await Send(new PrintArrestReportCommand(Id: r.ArrestId, Recipient: "Harris County DA"));
        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await Send(new RestrictRecordCommand(CourtOrders.IncidentRecord, r.IncidentId, nameof(RecordRestrictions.Internal), "Internal inquiry."));

        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedInternal])));
        var seen = await CopiesAsync(orderId);
        Assert.Equal((0, 3, CourtOrders.PrintedCopy), (seen.HiddenLineCount, seen.HiddenCopyCount, Assert.Single(seen.Copies).Kind));
        // Nor to one who reads no incidents at all.
        ActWith(new HashSet<string>(Clerk.Except([Permissions.IncidentRead])));
        Assert.Equal(3, (await CopiesAsync(orderId)).HiddenCopyCount);

        ActAs(UserA, AgencyA);
        ActWith(Clerk);
        var all = await CopiesAsync(orderId);
        Assert.Equal((0, 4), (all.HiddenCopyCount, all.Copies.Count));
    }

    [Fact]
    public async Task A_report_the_state_accepted_by_hand_is_a_copy_for_each_arrest_on_it_and_a_later_submission_is_another()
    {
        var r = await ArrestAsync();
        await AcceptByHandAsync(r.IncidentId, NibrsReportSourceKind.Incident);
        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId));

        var byHand = Assert.Single((await CopiesAsync(orderId)).Copies);
        Assert.Equal((CourtOrders.StateReportCopy, "DPS-5512", Today), (byHand.Kind, byHand.Reference, byHand.On));

        // Sent as well: both left.
        await PrepareStateReportAsync(r.ArrestId, (Guid.NewGuid(), 99), incident: r.IncidentId);
        await SendStateReportAsync();
        Assert.Equal(2, (await CopiesAsync(orderId)).Copies.Count(c => c.Kind == CourtOrders.StateReportCopy));

        // Keyed into the state's own system after that submission, as a correction is: still a copy of its own.
        await using (var db = CreateDb())
            await db.NibrsReportStates.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(x => x.AcceptedOn, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1))));
        Assert.Contains((await CopiesAsync(orderId)).Copies, c => c.Reference == "DPS-5512");

        // Accepted from that submission: the submission is the copy.
        await using (var db = CreateDb())
        {
            var accepted = await db.NibrsReportStates.IgnoreQueryFilters().Select(s => s.AcceptedAtUtc).SingleAsync();
            var submission = await db.NibrsSubmissions.SingleAsync();
            var item = submission.Items.Single(i => i.SourceId == r.IncidentId).Id;
            submission.RecordOutcome(item, NibrsSubmissionOutcome.Accepted, null, accepted);
            submission.MarkReportStateUpdated(item, accepted);
            await db.SaveChangesAsync();
        }
        Assert.DoesNotContain((await CopiesAsync(orderId)).Copies, c => c.Reference == "DPS-5512");
    }

    [Fact]
    public async Task A_release_copy_with_only_the_person_left_in_is_a_copy_of_their_arrest_and_their_citation()
    {
        var r = await ArrestAsync();
        var citationId = await CitationAsync(r.NameId, "CT-26-CO1", r.IncidentNumber);
        var involvement = await Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, r.IncidentId, r.NameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness"),
            DateTime.UtcNow.Date.AddDays(-30)));
        await IssueReleaseCopyAsync(await DraftReleaseCopyAsync(r.IncidentId, key => !key.StartsWith("arrest.", StringComparison.Ordinal)));
        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.CitationRecord, citationId));

        var copy = Assert.Single((await CopiesAsync(orderId)).Copies);
        Assert.Equal((CourtOrders.ReleasedCopy, 2), (copy.Kind, copy.LineIds.Count));

        // The report has since given them another role, which ends the row the copy was made from, then taken them off.
        var moved = await Send(new UpdateInvolvementCommand(
            MasterIndexTypes.Name, involvement, await RoleAsync(PicklistTypes.NameInvolvementRole, "ReportingParty"), null));
        Assert.NotEqual(involvement, moved);
        Assert.Equal(2, Assert.Single((await CopiesAsync(orderId)).Copies).LineIds.Count);
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, moved));
        Assert.Equal(2, Assert.Single((await CopiesAsync(orderId)).Copies).LineIds.Count);
    }

    [Fact]
    public async Task Reading_the_list_leaves_the_order_alone_on_the_trail()
    {
        var r = await ArrestAsync();
        await Send(new PrintArrestReportCommand(Id: r.ArrestId, Recipient: "Harris County DA"));
        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await CopiesAsync(orderId);

        await using var db = CreateDb();
        var row = await db.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects)
            .SingleAsync(a => a.RequestName == nameof(GetCourtOrderCopiesThatLeftQuery));
        Assert.Equal([orderId], Named(row));
        Assert.All([.. Typed, "Harris County DA", r.ArrestId.ToString()], t => Assert.DoesNotContain(t, row.Message + row.Payload));
    }

    /// <summary>Roadmap 1G.0 PR 12a (D32, D38): the interface engine's ledger is one more store that says a record went out.</summary>
    [Fact]
    public async Task A_message_to_another_system_is_listed_for_the_record_and_for_a_person_it_named_and_one_held_back_is_not()
    {
        var r = await ArrestAsync();
        var other = await ArrestAsync("AR-26-OTHER", "Bystander", "Ollie", new DateTime(1971, 2, 3));
        var connection = InterfaceConnection.Create(JurisdictionId, AgencyA, "loopback", "Jail booking", UserA, DateTime.UtcNow);
        var county = new InterfaceLedgerDestination("Example County Sheriff", "TX0570000", InterfaceDestinationKind.Jail);
        InterfaceLedgerEntry Sent(Guid arrestId, params Guid[] people) => InterfaceLedgerEntry.HandedOver(connection, county, "arrest-for-booking", 1, Guid.NewGuid(),
            RestrictableRecordTypes.Arrest, arrestId, 3, "TX-1", [], ["last-name"], people, DateTime.UtcNow);
        // One the other system never answered about counts as well: it may have it.
        InterfaceLedgerEntry aboutIt = Sent(r.ArrestId, r.NameId), aboutAnother = Sent(other.ArrestId, other.NameId);
        aboutAnother.Answered(InterfaceLedgerOutcome.Sent);
        await using (var db = CreateDb())
        {
            db.InterfaceConnections.Add(connection);
            db.InterfaceLedgerEntries.AddRange(aboutIt, aboutAnother, InterfaceLedgerEntry.Withheld(connection, county, "arrest-for-booking", 1,
                RestrictableRecordTypes.Arrest, r.ArrestId, 4, "TX-1", [InterfaceWithheldReason.NotApproved], DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        // By the arrest the message is about.
        var ofArrest = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var copy = Assert.Single((await CopiesAsync(ofArrest)).Copies);
        Assert.Equal((CourtOrders.InterfaceMessageCopy, "Example County Sheriff", $"Message {aboutIt.MessageId:D}"), (copy.Kind, copy.Recipient, copy.Reference));
        Assert.Equal([await LineOfAsync(ofArrest, r.ArrestId)], copy.LineIds);

        // By the person it named, where the order is about the name and not the arrest.
        var ofPerson = await OrderAsync((CourtOrders.NameRecord, other.NameId));
        Assert.Equal($"Message {aboutAnother.MessageId:D}", Assert.Single((await CopiesAsync(ofPerson)).Copies).Reference);
    }

    /// <summary>Roadmap 1G.0 PR 14b: the print of that ledger names the record on paper, though its subject in the output log is the agency.</summary>
    [Fact]
    public async Task A_print_of_what_was_sent_to_other_systems_is_a_copy_of_each_record_it_names_and_of_no_other()
    {
        var r = await ArrestAsync();
        var other = await ArrestAsync("AR-26-OTHER", "Bystander", "Ollie", new DateTime(1971, 2, 3));
        var connection = InterfaceConnection.Create(JurisdictionId, AgencyA, "loopback", "Jail booking", UserA, DateTime.UtcNow);
        var county = new InterfaceLedgerDestination("Example County Sheriff", "TX0570000", InterfaceDestinationKind.Jail);
        await using (var db = CreateDb())
        {
            db.InterfaceConnections.Add(connection);
            db.InterfaceLedgerEntries.AddRange(new[] { r.ArrestId, other.ArrestId }.Select((id, i) => InterfaceLedgerEntry.Withheld(connection, county, "arrest-for-booking", 1,
                RestrictableRecordTypes.Arrest, id, 4, "TX-1", [i == 0 ? InterfaceWithheldReason.NotApproved : InterfaceWithheldReason.AgeNotKnown], DateTime.UtcNow)));
            await db.SaveChangesAsync();
        }
        await Send(new PrintInterfaceLedgerCommand(Recipient: "County auditor"));
        await Send(new PrintInterfaceLedgerCommand(Reason: InterfaceWithheldReason.AgeNotKnown, Recipient: "Someone else"));

        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var copy = Assert.Single((await CopiesAsync(orderId)).Copies);
        Assert.Equal((CourtOrders.PrintedListCopy, "County auditor", (Guid?)UserA), (copy.Kind, copy.Recipient, copy.ByUserId));
        Assert.Equal([await LineOfAsync(orderId, r.ArrestId)], copy.LineIds);

        // A paper that names one record alone, which the trail keeps on the row itself.
        var ofOther = await OrderAsync((CourtOrders.ArrestRecord, other.ArrestId));
        Assert.Equal(["County auditor", "Someone else"], (await CopiesAsync(ofOther)).Copies.Select(c => c.Recipient).Order());
    }
}
