using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The inspection order (roadmap 1.20 PR 7c; decisions D19 and D21 and amendment B12 of <c>Documents/specs/3.3-sealing-and-expunction.md</c>): only a
/// custodian of records logs, sees or works one; it lists sealed records only; opened, each record is printed for the person the order names until its
/// last day, and every print is logged against the order; it closes by one custodian, or by itself once nothing it lists is sealed.
/// </summary>
public sealed class CourtOrderInspectionTests : CourtOrderSealHarness
{
    private const string Inspector = "Example County District Attorney, attn. Idris Vantongeren";
    private const string Purpose = "Review before the hearing of 14 January 2027 in cause JV-2026-0091";
    private const string Petitioner = "Calloway Thistlewood, petitioner";

    public CourtOrderInspectionTests() => AsCustodian();

    private static CourtOrderInspectionInput For(string kind = CourtOrderKinds.TexasProsecutor, DateOnly? endsOn = null, string? releasedTo = null) =>
        new(kind, Inspector, Purpose, endsOn ?? Today.AddDays(30), releasedTo);

    private async Task<Guid> LogInspectionAsync(CourtOrderInspectionInput? inspection = null, string kind = CourtOrderKinds.TexasJuvenileInspection) =>
        (await Send(new LogCourtOrderCommand(
            kind, Court, "JV-2026-0091", "Example", Today.AddDays(-10), null, SubjectName, new DateOnly(1990, 4, 12),
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail,
            Inspection: inspection ?? For()))).Id;

    private Task ListAsync(Guid orderId, string type, Guid recordId) =>
        Send(new AddCourtOrderScopeLineCommand(orderId, null, type, recordId, CourtOrders.Inspect));

    private async Task OpenAsync(Guid orderId) =>
        await Send(new OpenCourtOrderInspectionCommand(orderId, Guid.Parse((await GetAsync(orderId)).ScopeVersion)));

    /// <summary>An inspection order on the records given, opened.</summary>
    private async Task<Guid> OpenedAsync(CourtOrderInspectionInput? inspection, params (string Type, Guid Id)[] records)
    {
        var orderId = await LogInspectionAsync(inspection);
        foreach (var (type, id) in records)
            await ListAsync(orderId, type, id);
        await OpenAsync(orderId);
        return orderId;
    }

    private async Task<Guid> LineOfAsync(Guid orderId, Guid recordId) =>
        (await GetAsync(orderId)).ScopeLines.Single(l => l.RecordId == recordId).Id;

    private async Task<RecordReport> PrintAsync(Guid orderId, Guid recordId) =>
        await Send(new PrintSealedRecordForInspectionCommand(orderId, await LineOfAsync(orderId, recordId)));

    private static async Task<string> CodeAsync(Func<Task> act) => (await Assert.ThrowsAsync<DomainException>(act)).Code;

    [Fact]
    public async Task Only_a_custodian_of_records_is_offered_the_kind_logs_the_order_or_sees_it()
    {
        AsClerk();
        Assert.DoesNotContain(await Send(new GetCourtOrderKindsQuery()), k => k.Effect == CourtOrders.Inspect);
        Assert.Equal(CourtOrders.CustodianCode, await CodeAsync(() => LogInspectionAsync()));

        AsCustodian();
        var kinds = await Send(new GetCourtOrderKindsQuery());
        var kind = Assert.Single(kinds, k => k.Code == CourtOrderKinds.TexasJuvenileInspection);
        Assert.Equal("Family Code sec. 58.260", kind.Authority);
        Assert.Equal(
            [(CourtOrderKinds.TexasNamedPerson, false), (CourtOrderKinds.TexasProsecutor, true), (CourtOrderKinds.TexasCourtOrDepartment, true)],
            kind.Inspectors!.Select(i => (i.Code, i.IsCriminalJustice)));
        Assert.All(kinds.Where(k => k.Effect != CourtOrders.Inspect), k => Assert.Null(k.Inspectors));

        var orderId = await LogInspectionAsync();

        var order = await GetAsync(orderId);
        Assert.Equal((CourtOrders.Inspect, CourtOrders.Received), (order.Effect, order.Status));
        Assert.True(order.Inspection is
        {
            InspectorKind: CourtOrderKinds.TexasProsecutor, ForCriminalJustice: true, InspectorName: Inspector, Purpose: Purpose, HasEnded: false,
            ReleasedTo: null, Opened: null, Prints.Count: 0,
        });
        Assert.Equal(Today.AddDays(30), order.Inspection.EndsOn);
        Assert.Contains((await Send(new GetCourtOrdersQuery())).Items, i => i.Id == orderId);

        // To everybody else the order is not there, whatever they hold in the register (D21): it names a person who has sealed records.
        AsClerk();
        Assert.Null(await Send(new GetCourtOrderQuery(orderId)));
        Assert.DoesNotContain((await Send(new GetCourtOrdersQuery())).Items, i => i.Id == orderId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new SetCourtOrderInspectionCommand(orderId, null, For())));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new OpenCourtOrderInspectionCommand(orderId, Guid.NewGuid())));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new CloseCourtOrderInspectionCommand(orderId, null, "Logged in error.")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PrintSealedRecordForInspectionCommand(orderId, Guid.NewGuid())));
    }

    [Fact]
    public async Task An_order_says_whom_it_lets_see_the_records_why_and_until_when_and_no_other_order_does()
    {
        Assert.Equal(CourtOrders.InspectionCode, await CodeAsync(() => Send(new LogCourtOrderCommand(
            CourtOrderKinds.TexasJuvenileInspection, Court, "JV-2026-0091", "Example", Today.AddDays(-10), null, SubjectName, null,
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail))));
        // A kind of inspector the order's kind does not offer: the generic kind's, under the Texas statute.
        Assert.Equal(CourtOrders.InspectionCode, await CodeAsync(() => LogInspectionAsync(For(CourtOrderKinds.PrivateInspector))));
        Assert.Equal(CourtOrders.InspectionCode, await CodeAsync(() => LogInspectionAsync(kind: CourtOrderKinds.TexasJuvenileSealing)));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => LogInspectionAsync(new CourtOrderInspectionInput(CourtOrderKinds.TexasProsecutor, Inspector, Purpose, null)));

        // No number was taken by a refused entry (D25).
        Assert.EndsWith("-000001", (await GetAsync(await LogInspectionAsync())).Number, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_line_goes_only_on_a_record_that_is_sealed_and_only_to_be_inspected()
    {
        var r = await ArrestAsync();
        var citation = await CitationAsync(r.NameId, "CT-26-IN1");
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var orderId = await LogInspectionAsync();

        var candidates = (await Send(new GetCourtOrderCandidatesQuery(orderId)))!.Candidates;
        var sealedOne = Assert.Single(candidates, c => c.RecordId == r.ArrestId);
        Assert.Equal((true, CourtOrders.Inspect), (sealedOne.IsSealed, sealedOne.SuggestedDisposition));
        Assert.Equal([CourtOrders.Inspect], sealedOne.AllowedDispositions);
        var open = Assert.Single(candidates, c => c.RecordId == citation);
        Assert.Equal((false, (string?)null), (open.IsSealed, open.SuggestedDisposition));
        Assert.Empty(open.AllowedDispositions);

        Assert.Equal(CourtOrders.InspectionNotSealedCode, await CodeAsync(() => ListAsync(orderId, CourtOrders.CitationRecord, citation)));
        Assert.Equal("court-order.disposition", await CodeAsync(() =>
            Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Seal))));
        Assert.Equal("court-order.disposition", await CodeAsync(() => ListAsync(orderId, CourtOrders.NameRecord, r.NameId)));

        await ListAsync(orderId, CourtOrders.ArrestRecord, r.ArrestId);

        var line = Assert.Single((await GetAsync(orderId)).ScopeLines);
        Assert.Equal((CourtOrders.ArrestRecord, (Guid?)r.ArrestId, CourtOrders.Inspect), (line.RecordType, line.RecordId, line.Disposition));
        // An inspection order of another kind of order's records: an order to seal takes no such line.
        var sealing = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasJuvenileSealing);
        Assert.Equal("court-order.disposition", await CodeAsync(() => ListAsync(sealing, CourtOrders.ArrestRecord, r.ArrestId)));
    }

    [Fact]
    public async Task It_has_no_scope_to_confirm_and_is_opened_by_a_custodian_of_records()
    {
        var r = await ArrestAsync();
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var orderId = await LogInspectionAsync();
        Assert.Equal("court-order.scope", await CodeAsync(() => OpenAsync(orderId)));
        await ListAsync(orderId, CourtOrders.ArrestRecord, r.ArrestId);
        var journal = (await JournalAsync()).Count;

        // The steps of an order that changes records are not this order's.
        Assert.Equal(CourtOrders.InspectionCode, await CodeAsync(() => Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null))));
        Assert.Equal(CourtOrders.InspectionCode, await CodeAsync(() =>
            Send(new ProposeCourtOrderCloseCommand(orderId, null, CourtOrders.Withdrawn, "The court took it back."))));
        Assert.Equal("court-order.status", await CodeAsync(() => PrintAsync(orderId, r.ArrestId)));
        Assert.Equal("court-order.scope.stale", await CodeAsync(() => Send(new OpenCourtOrderInspectionCommand(orderId, Guid.NewGuid()))));

        await OpenAsync(orderId);

        var order = await GetAsync(orderId);
        Assert.Equal(CourtOrders.CarriedOut, order.Status);
        Assert.Equal(UserA, order.Inspection!.Opened!.ByUserId);
        // Nothing was changed: no journal entry, and the record carries its seal and nothing else.
        Assert.Equal(journal, (await JournalAsync()).Count);
        Assert.Equal(Sealed, await MarksOfAsync(r.ArrestId));
        // Opened, the list of records is as it is, and the order is not carried out or lifted as one that changes records is.
        Assert.Equal("court-order.status", await CodeAsync(() => ListAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId)));
        Assert.Equal("court-order.status", await CodeAsync(() => Send(new CarryOutCourtOrderCommand(orderId, Guid.Parse(order.ScopeVersion)))));
        await Assert.ThrowsAsync<DomainException>(() => Send(new LiftCourtOrderCommand(orderId, null, VacatedSeal)));
    }

    [Fact]
    public async Task An_opened_order_prints_a_sealed_record_for_the_person_it_names_and_logs_the_print_against_itself()
    {
        var r = await ArrestAsync();
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        DateTime before;
        await using (var db = CreateDb())
            before = await db.AuditLogReadModels.IgnoreQueryFilters().MaxAsync(a => a.OccurredOnUtc);
        var orderId = await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId));
        var number = (await GetAsync(orderId)).Number;
        var lineId = await LineOfAsync(orderId, r.ArrestId);

        var report = await PrintAsync(orderId, r.ArrestId);

        Assert.Equal("Sealed record printed under an inspection order", report.Title);
        Assert.Equal(Inspector, report.Header.Recipient);
        // Every page says that the record is sealed, the order's number and whom it was printed for (B12), in place of the internal-copy line.
        Assert.Equal($"Sealed by court order. Printed for inspection by {Inspector} under court order {number}. Not for any other use.", report.Header.Marking);
        var cover = Assert.IsType<ReportFields>(report.Sections[0].Blocks[0]);
        Assert.Contains(cover.Fields, f => f is { Label: "Agency's order number" } && f.Value == number);
        Assert.Contains(cover.Fields, f => f is { Label: "Printed for", Value: Inspector });
        Assert.Contains(cover.Fields, f => f is { Label: "Named in the order as" } && f.Value!.StartsWith("A prosecutor,", StringComparison.Ordinal));
        Assert.Contains(cover.Fields, f => f is { Label: "Purpose", Value: Purpose });
        Assert.Contains(cover.Fields, f => f is { Label: "Authority", Value: "Family Code sec. 58.260" });
        // The record itself follows, as its own report prints it.
        Assert.True(report.Sections.Count > 1);
        Assert.StartsWith("Arrest ", report.RecordLabel, StringComparison.Ordinal);

        await using var read = CreateDb();
        var output = await read.RecordOutputs.IgnoreQueryFilters().SingleAsync(o => o.OutputType == RecordOutputs.InspectionCopy);
        // The output log keeps the order and its line: no record, and not whom it was printed for (D21, D25).
        Assert.Equal((AuditSubjects.CourtOrder, (Guid?)orderId, (Guid?)lineId, (string?)null, RecordOutputs.Completed, UserA),
            (output.SubjectRecordType, output.SubjectId, output.InspectionLineId, output.Recipient, output.Outcome, output.ByUserId));
        Assert.Equal(report.Header.OutputNumber, output.DisplayNumber);
        var print = Assert.Single((await GetAsync(orderId)).Inspection!.Prints);
        Assert.Equal(((Guid?)lineId, report.Header.OutputNumber, UserA), (print.LineId, print.OutputNumber, print.PrintedByUserId));

        var rows = await read.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).Where(a => a.OccurredOnUtc > before).ToListAsync();
        Assert.Contains(rows, a => a.RequestName == nameof(PrintSealedRecordForInspectionCommand) && a.Outcome == AuditOutcomes.Succeeded);
        // The order's own rows name the order and nothing of the record; the record's own row reads as its own print (D21, D25).
        Assert.All(rows.Where(a => a.RequestName is nameof(PrintSealedRecordForInspectionCommand) or nameof(OpenCourtOrderInspectionCommand)),
            a => Assert.Equal([orderId], Named(a)));
        Assert.Contains(rows, a => Named(a).Contains(r.ArrestId) && a.RequestName is not nameof(PrintSealedRecordForInspectionCommand));
        // What was typed from the order is in no row and no event.
        string[] typed = [Inspector, "Vantongeren", Purpose, "JV-2026-0091", SubjectName];
        Assert.All(rows, a => Assert.All(typed, t => Assert.DoesNotContain(t, a.Message + a.Payload)));
        var outbox = await read.OutboxMessages.IgnoreQueryFilters().Where(o => o.OccurredOnUtc > before).Select(o => o.Content).ToListAsync();
        Assert.All(outbox, o => Assert.All(typed, t => Assert.DoesNotContain(t, o)));
    }

    [Fact]
    public async Task Every_kind_of_record_an_order_can_list_prints_whole_and_a_case_apart_from_its_report()
    {
        var r = await ArrestAsync();
        var caseId = await OpenCaseAsync(r.IncidentId);
        var citation = await CitationAsync(r.NameId, "CT-26-IN2");
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CaseRecord, caseId),
            (CourtOrders.CitationRecord, citation));
        var orderId = await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId),
            (CourtOrders.CaseRecord, caseId), (CourtOrders.CitationRecord, citation));

        var incident = await PrintAsync(orderId, r.IncidentId);
        var ofCase = await PrintAsync(orderId, caseId);
        var ofCitation = await PrintAsync(orderId, citation);
        await PrintAsync(orderId, r.ArrestId);

        // The case is a record of its own on the order, printed by its own line: the report's print does not summarise it.
        Assert.DoesNotContain(incident.Sections, s => s.Code == PrintSections.Case);
        Assert.Contains(incident.Sections, s => s.Code == PrintSections.Persons);
        Assert.StartsWith("Case", ofCase.RecordLabel, StringComparison.Ordinal);
        Assert.StartsWith("Citation ", ofCitation.RecordLabel, StringComparison.Ordinal);
        Assert.All(new[] { incident, ofCase, ofCitation }, p => Assert.StartsWith("Sealed by court order. Printed for inspection by", p.Header.Marking, StringComparison.Ordinal));
        var prints = (await GetAsync(orderId)).Inspection!.Prints;
        Assert.Equal(4, prints.Count);
        Assert.Equal(4, prints.Select(p => p.LineId).Distinct().Count());
    }

    [Fact]
    public async Task Nothing_is_printed_after_the_orders_last_day_and_a_copy_the_court_released_says_so()
    {
        var r = await ArrestAsync();
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        // An order whose last day has passed is not opened.
        var late = await LogInspectionAsync(For(endsOn: Today.AddDays(-2)));
        await ListAsync(late, CourtOrders.ArrestRecord, r.ArrestId);
        Assert.Equal(CourtOrders.InspectionEndedCode, await CodeAsync(() => OpenAsync(late)));

        var orderId = await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId));
        await Send(new SetCourtOrderInspectionCommand(orderId, null, For(endsOn: Today.AddDays(-2))));
        Assert.True((await GetAsync(orderId)).Inspection!.HasEnded);
        Assert.Equal(CourtOrders.InspectionEndedCode, await CodeAsync(() => PrintAsync(orderId, r.ArrestId)));
        await using (var db = CreateDb())
            Assert.False(await db.RecordOutputs.IgnoreQueryFilters().AnyAsync(o => o.OutputType == RecordOutputs.InspectionCopy));

        // The court allows more time, and orders the record released to the petitioner after the inspection (Texas: Family Code 58.260(b)).
        await Send(new SetCourtOrderInspectionCommand(orderId, null, For(releasedTo: Petitioner)));
        var report = await PrintAsync(orderId, r.ArrestId);

        var number = (await GetAsync(orderId)).Number;
        Assert.Equal(Petitioner, report.Header.Recipient);
        Assert.Equal($"Sealed by court order. Released to {Petitioner} under court order {number}. Not for any other use.", report.Header.Marking);
        var cover = Assert.IsType<ReportFields>(report.Sections[0].Blocks[0]);
        Assert.Contains(cover.Fields, f => f is { Label: "Released by the court to", Value: Petitioner });
        Assert.Contains(cover.Fields, f => f is { Label: "Printed for", Value: Inspector });
    }

    [Fact]
    public async Task A_copy_for_somebody_who_is_not_a_criminal_justice_agency_is_not_made_yet()
    {
        var r = await ArrestAsync();
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var orderId = await OpenedAsync(For(CourtOrderKinds.TexasNamedPerson), (CourtOrders.ArrestRecord, r.ArrestId));
        Assert.False((await GetAsync(orderId)).Inspection!.ForCriminalJustice);

        // B12: such a copy leaves out what identifies any other juvenile and what the law keeps confidential. Until the system makes it, it prints none.
        Assert.Equal(PrintSealedRecordForInspectionHandler.PrivateCopyCode, await CodeAsync(() => PrintAsync(orderId, r.ArrestId)));

        await using var db = CreateDb();
        Assert.False(await db.RecordOutputs.IgnoreQueryFilters().AnyAsync(o => o.OutputType == RecordOutputs.InspectionCopy));
        Assert.Empty((await GetAsync(orderId)).Inspection!.Prints);
    }

    [Fact]
    public async Task One_custodian_closes_it_and_a_closed_order_prints_nothing()
    {
        var r = await ArrestAsync();
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var orderId = await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId));
        await PrintAsync(orderId, r.ArrestId);

        await Send(new CloseCourtOrderInspectionCommand(orderId, Guid.Parse((await GetAsync(orderId)).Version)));

        var closed = await GetAsync(orderId);
        Assert.Equal((CourtOrders.Verified, UserA), (closed.Status, closed.Closed!.ByUserId));
        Assert.Single(closed.Inspection!.Prints);
        Assert.Equal("court-order.status", await CodeAsync(() => PrintAsync(orderId, r.ArrestId)));
        Assert.Equal("court-order.status", await CodeAsync(() => Send(new SetCourtOrderInspectionCommand(orderId, null, For()))));
        Assert.Equal("court-order.status", await CodeAsync(() => Send(new CloseCourtOrderInspectionCommand(orderId, null))));
        // The record is sealed as before.
        Assert.Equal(Sealed, await MarksOfAsync(r.ArrestId));

        // One that was never opened is closed as withdrawn, which takes saying why.
        var never = await LogInspectionAsync();
        Assert.Equal("court-order.note", await CodeAsync(() => Send(new CloseCourtOrderInspectionCommand(never, null))));
        await Send(new CloseCourtOrderInspectionCommand(never, null, "Logged twice."));
        Assert.Equal(CourtOrders.Withdrawn, (await GetAsync(never)).Status);
    }

    [Fact]
    public async Task It_closes_when_the_seal_on_everything_it_lists_is_lifted_and_stays_open_for_a_record_still_sealed()
    {
        var r = await ArrestAsync();
        var other = await ArrestAsync("AR-26-CO2", "Brack", "Ottoline");
        var seal = await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await SealedAsync((CourtOrders.ArrestRecord, other.ArrestId));
        var one = await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId));
        var both = await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.ArrestRecord, other.ArrestId));
        var waiting = await LogInspectionAsync();
        await ListAsync(waiting, CourtOrders.ArrestRecord, r.ArrestId);

        await LiftSealAsync(seal);

        Assert.Equal(None, await MarksOfAsync(r.ArrestId));
        var closed = await GetAsync(one);
        Assert.Equal((CourtOrders.Verified, CourtOrders.InspectionSealLiftedNote), (closed.Status, closed.ClosedNote));
        Assert.Equal(CourtOrders.Withdrawn, (await GetAsync(waiting)).Status);
        // The order that lists a record still sealed stays open for it, and prints nothing of the one that is not.
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(both)).Status);
        Assert.Equal(CourtOrders.InspectionNotSealedCode, await CodeAsync(() => PrintAsync(both, r.ArrestId)));
        await PrintAsync(both, other.ArrestId);
        Assert.Equal("court-order.status", await CodeAsync(() => PrintAsync(one, r.ArrestId)));
    }

    [Fact]
    public async Task A_record_that_two_orders_seal_stays_open_to_inspection_when_one_of_them_is_lifted()
    {
        var r = await ArrestAsync();
        var first = await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var orderId = await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId));

        await LiftSealAsync(first);

        Assert.Equal(Sealed, await MarksOfAsync(r.ArrestId));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        await PrintAsync(orderId, r.ArrestId);
    }

    [Fact]
    public async Task A_case_closes_with_its_report_when_the_reports_seal_is_lifted()
    {
        var r = await ArrestAsync();
        var caseId = await OpenCaseAsync(r.IncidentId);
        var seal = await SealedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CaseRecord, caseId));
        var orderId = await OpenedAsync(null, (CourtOrders.CaseRecord, caseId));

        await LiftSealAsync(seal);

        Assert.Equal(CourtOrders.Verified, (await GetAsync(orderId)).Status);
    }
}
