using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.RestoreArrest;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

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

    private async Task<Guid> LogInspectionAsync(
        CourtOrderInspectionInput? inspection = null, string kind = CourtOrderKinds.TexasJuvenileInspection, string? authority = null) =>
        (await Send(new LogCourtOrderCommand(
            kind, Court, "JV-2026-0091", "Example", Today.AddDays(-10), null, SubjectName, new DateOnly(1990, 4, 12),
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail,
            Authority: authority, Inspection: inspection ?? For()))).Id;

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
        // The output log keeps the order: no record, and not whom it was printed for (D21, D25). Those are on the order.
        Assert.Equal((AuditSubjects.CourtOrder, (Guid?)orderId, (string?)null, RecordOutputs.Completed, UserA),
            (output.SubjectRecordType, output.SubjectId, output.Recipient, output.Outcome, output.ByUserId));
        Assert.Equal(report.Header.OutputNumber, output.DisplayNumber);
        var print = Assert.Single((await GetAsync(orderId)).Inspection!.Prints);
        Assert.Equal((lineId, report.Header.OutputNumber, UserA, Inspector, Purpose, Today.AddDays(30), (string?)null),
            (print.LineId, print.OutputNumber, print.PrintedByUserId, print.InspectorName, print.Purpose, print.EndsOn, print.ReleasedTo));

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
        // Its first page says what the paper leaves out; the others' leave out nothing of the kind.
        const string notPart = "The custody of evidence, and a case opened on a report, are not part of an incident's print.";
        Assert.Contains(notPart, Printed(incident), StringComparison.Ordinal);
        Assert.DoesNotContain(notPart, Printed(ofCase) + Printed(ofCitation), StringComparison.Ordinal);
        Assert.StartsWith("Case", ofCase.RecordLabel, StringComparison.Ordinal);
        Assert.StartsWith("Citation ", ofCitation.RecordLabel, StringComparison.Ordinal);
        Assert.All(new[] { incident, ofCase, ofCitation }, p => Assert.StartsWith("Sealed by court order. Printed for inspection by", p.Header.Marking, StringComparison.Ordinal));
        var prints = (await GetAsync(orderId)).Inspection!.Prints;
        Assert.Equal(4, prints.Count);
        Assert.Equal(4, prints.Select(p => p.LineId).Distinct().Count());
    }

    [Fact]
    public async Task Nothing_is_printed_after_the_orders_last_day_and_the_court_can_allow_more_time()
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

        await Send(new SetCourtOrderInspectionCommand(orderId, null, For()));
        await PrintAsync(orderId, r.ArrestId);
        // Opened, the order is worked to the last day of the inspection, not to the date it was logged with.
        Assert.Equal((Today.AddDays(30), CourtOrders.InspectionEndBasis), ((await GetAsync(orderId)).DueOn, (await GetAsync(orderId)).DueBasis));
    }

    [Fact]
    public async Task A_copy_the_court_released_goes_to_a_criminal_justice_petitioner_and_to_nobody_else_yet()
    {
        var r = await ArrestAsync();
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var orderId = await OpenedAsync(For(releasedTo: Petitioner), (CourtOrders.ArrestRecord, r.ArrestId));

        // Texas releases to the petitioner (Family Code 58.260(b)), who can be anybody: a prosecutor inspected, but the paper is not for them.
        Assert.False((await GetAsync(orderId)).Inspection!.ForCriminalJustice);
        Assert.Equal(PrintSealedRecordForInspectionHandler.PrivateCopyCode, await CodeAsync(() => PrintAsync(orderId, r.ArrestId)));
        Assert.Empty((await GetAsync(orderId)).Inspection!.Prints);

        // The prosecutor who inspected the records is the petitioner.
        await Send(new SetCourtOrderInspectionCommand(orderId, null, For(releasedTo: Inspector)));
        Assert.True((await GetAsync(orderId)).Inspection!.ForCriminalJustice);
        var report = await PrintAsync(orderId, r.ArrestId);

        var number = (await GetAsync(orderId)).Number;
        Assert.Equal(Inspector, report.Header.Recipient);
        Assert.Equal($"Sealed by court order. Released to {Inspector} under court order {number}. Not for any other use.", report.Header.Marking);
        var cover = Assert.IsType<ReportFields>(report.Sections[0].Blocks[0]);
        Assert.Contains(cover.Fields, f => f is { Label: "Released by the court to", Value: Inspector });
        Assert.Contains(cover.Fields, f => f is { Label: "Printed for", Value: Inspector });
    }

    [Fact]
    public async Task A_print_keeps_whom_it_was_made_for_when_the_order_is_corrected_and_one_never_handed_out_is_not_listed()
    {
        var r = await ArrestAsync();
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var orderId = await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId));
        await PrintAsync(orderId, r.ArrestId);

        await Send(new SetCourtOrderInspectionCommand(orderId, null,
            new(CourtOrderKinds.TexasCourtOrDepartment, "Example County Juvenile Court", "The appeal", Today.AddDays(40))));
        await PrintAsync(orderId, r.ArrestId);

        var prints = (await GetAsync(orderId)).Inspection!.Prints;
        Assert.Equal([(Inspector, Purpose, Today.AddDays(30)), ("Example County Juvenile Court", "The appeal", Today.AddDays(40))],
            prints.Select(p => (p.InspectorName, p.Purpose, p.EndsOn)));
        Assert.StartsWith("A prosecutor,", prints[0].InspectorKindLabel, StringComparison.Ordinal);
        Assert.NotEqual(prints[0].InspectorKindLabel, prints[1].InspectorKindLabel);

        // One that failed before it was handed out: its row in the output log stays as prepared, and nobody was shown it.
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlAsync(
                $"UPDATE \"RecordOutputs\" SET \"Outcome\" = {RecordOutputs.Prepared} WHERE \"OutputType\" = {RecordOutputs.InspectionCopy} AND \"Number\" = (SELECT MAX(\"Number\") FROM \"RecordOutputs\" WHERE \"OutputType\" = {RecordOutputs.InspectionCopy})");
        Assert.Equal(Inspector, Assert.Single((await GetAsync(orderId)).Inspection!.Prints).InspectorName);
    }

    [Fact]
    public async Task A_print_and_a_correction_made_at_the_same_moment_do_not_both_stand()
    {
        var r = await ArrestAsync();
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var orderId = await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId));
        var lineId = await LineOfAsync(orderId, r.ArrestId);

        await using var printing = CreateDb();
        await using var correcting = CreateDb();
        (await printing.CourtOrders.SingleAsync(o => o.Id == orderId)).AddInspectionPrint(lineId, Guid.NewGuid(), Today);
        (await correcting.CourtOrders.SingleAsync(o => o.Id == orderId)).SetInspection(For(CourtOrderKinds.TexasNamedPerson).ToDetails());
        await correcting.SaveChangesAsync();

        await Assert.ThrowsAnyAsync<Exception>(() => printing.SaveChangesAsync());
        await using var read = CreateDb();
        Assert.Empty((await read.CourtOrders.AsNoTracking().SingleAsync(o => o.Id == orderId)).InspectionPrints);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_print_and_a_lift_made_at_the_same_moment_do_not_both_stand(bool listsAnother)
    {
        var r = await ArrestAsync();
        var citation = await CitationAsync(r.NameId, "CT-26-IN3");
        var seal = await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await SealedAsync((CourtOrders.CitationRecord, citation));
        var orderId = listsAnother
            ? await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.CitationRecord, citation))
            : await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId));
        var lineId = await LineOfAsync(orderId, r.ArrestId);

        // The print found the record sealed; the seal is lifted before it saves. With another record still sealed the order stays open.
        await using var printing = CreateDb();
        (await printing.CourtOrders.SingleAsync(o => o.Id == orderId)).AddInspectionPrint(lineId, Guid.NewGuid(), Today);
        await LiftSealAsync(seal);

        await Assert.ThrowsAnyAsync<Exception>(() => printing.SaveChangesAsync());
        var order = await GetAsync(orderId);
        Assert.Equal(listsAnother ? CourtOrders.CarriedOut : CourtOrders.Verified, order.Status);
        Assert.Empty((await OrderInDbAsync(orderId)).InspectionPrints);
    }

    [Fact]
    public async Task Somebody_elses_sealed_record_is_offered_as_theirs_and_suggested_for_nothing()
    {
        var r = await ArrestAsync();
        var other = await ArrestAsync("AR-26-CO2", "Brackenridge", "Ottoline", new DateTime(1985, 1, 1));
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await SealedAsync((CourtOrders.ArrestRecord, other.ArrestId));
        var orderId = await LogInspectionAsync();
        // The day of a matter finds every arrest of that day, whoever was arrested.
        await Send(new AddCourtOrderMatterCommand(orderId, null, new CourtOrderMatterInput(
            "Theft of property", DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(-30)), null, null, null, null)));

        var candidates = (await Send(new GetCourtOrderCandidatesQuery(orderId)))!.Candidates;

        Assert.Equal((true, (string?)CourtOrders.Inspect, (bool?)false), Of(r.ArrestId));
        Assert.Equal((true, (string?)null, (bool?)true), Of(other.ArrestId));

        (bool, string?, bool?) Of(Guid recordId) =>
            Assert.Single(candidates, c => c.RecordId == recordId) is var c ? (c.IsSealed, c.SuggestedDisposition, c.ConcernsOthers) : default;
    }

    [Fact]
    public async Task A_deleted_record_is_restored_before_the_order_is_opened_or_prints_it()
    {
        var r = await ArrestAsync();
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        var opened = await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId));
        var waiting = await LogInspectionAsync();
        await ListAsync(waiting, CourtOrders.ArrestRecord, r.ArrestId);
        var ofReport = await OpenedAsync(null, (CourtOrders.IncidentRecord, r.IncidentId));
        Assert.Equal(1, Assert.Single((await GetAsync(ofReport)).Inspection!.LeftOut).Records);
        await Send(new SoftDeleteArrestCommand(r.ArrestId));

        Assert.Equal("court-order.deleted", await CodeAsync(() => PrintAsync(opened, r.ArrestId)));
        Assert.Equal("court-order.deleted", await CodeAsync(() => OpenAsync(waiting)));
        // No report lists a deleted arrest, so none is counted as left out of one.
        Assert.Empty((await GetAsync(ofReport)).Inspection!.LeftOut);
        Assert.DoesNotContain("AR-26-CO1", Printed(await PrintAsync(ofReport, r.IncidentId)), StringComparison.Ordinal);

        await Send(new RestoreArrestCommand(r.ArrestId));
        await PrintAsync(opened, r.ArrestId);
        await OpenAsync(waiting);
    }

    [Fact]
    public async Task A_print_that_would_withhold_something_from_its_reader_is_not_made()
    {
        // A protected victim is on the arrest's report, so a file of the arrest could name them (1.27).
        var r = await ArrestAsync();
        var victim = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1980, 6, 1));
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await AddFileAsync(AttachmentOwnerTypes.Arrest, r.ArrestId);
        // And another was a child's by the custody record, whose relatives are named there, though an adult by the dates on file (post-MVP item 6, D11).
        var other = await ArrestAsync("AR-26-CO2", "Brackenridge", "Ottoline");
        var held = new DateTime(2026, 1, 11, 18, 0, 0, DateTimeKind.Utc);
        var custody = new ArrestCustody(JurisdictionId, AgencyA, other.ArrestId);
        custody.Set(new ArrestCustodyEntry(ArrestCustodyAnswers.ProcessingOffice,
            Juvenile: new(ParentName: "Quillon Parentname", ParentRelation: JuvenileAdults.Parent, ParentToldAtUtc: held.AddMinutes(1))), held, held.AddDays(1), UserA, juvenile: true);
        await using (var db = CreateDb())
        {
            db.Add(custody);
            await db.SaveChangesAsync();
        }
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.ArrestRecord, other.ArrestId));
        var orderId = await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.ArrestRecord, other.ArrestId));

        ActWith(new HashSet<string>(Clerk.Except([Permissions.RecordsPseudonym])));
        Assert.Equal("court-order.scope.unreadable", await CodeAsync(() => PrintAsync(orderId, r.ArrestId)));
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedJuvenile])));
        Assert.Equal("court-order.scope.unreadable", await CodeAsync(() => PrintAsync(orderId, other.ArrestId)));

        AsCustodian();
        Assert.Empty((await GetAsync(orderId)).Inspection!.Prints);
        await using (var db = CreateDb())
            Assert.False(await db.RecordOutputs.IgnoreQueryFilters().AnyAsync(o => o.OutputType == RecordOutputs.InspectionCopy));
        await PrintAsync(orderId, r.ArrestId);
        Assert.Contains("Quillon Parentname", Printed(await PrintAsync(orderId, other.ArrestId)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_print_says_nothing_of_a_sealed_record_beside_it_that_the_order_does_not_list()
    {
        var r = await ArrestAsync();
        var otherName = await CreateNameAsync("Brackenridge", "Ottoline", new DateTime(1985, 1, 1));
        await Send(new CreateArrestCommand(otherName, DateTime.UtcNow.Date.AddDays(-30).AddHours(11), [r.IncidentNumber], "AR-26-CO9"));
        Guid other;
        await using (var db = CreateDb())
            other = await db.Arrests.Where(a => a.NameId == otherName).Select(a => a.Id).SingleAsync();
        var otherCitation = await CitationAsync(otherName, "CT-26-IN9", r.IncidentNumber);
        var caseId = await OpenCaseAsync(r.IncidentId);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "Two people were seen at the till."));
        await FileAsync(caseId, r.NameId, r.ArrestId);
        await FileAsync(caseId, otherName, other);
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CaseRecord, caseId));
        await SealedAsync((CourtOrders.ArrestRecord, other));
        await SealedAsync((CourtOrders.CitationRecord, otherCitation));

        // The court's order names the first person's records alone.
        var narrow = await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CaseRecord, caseId));

        foreach (var printed in new[] { Printed(await PrintAsync(narrow, r.IncidentId)), Printed(await PrintAsync(narrow, caseId)) })
        {
            Assert.Contains("Quillfeather", printed, StringComparison.Ordinal);
            Assert.All(new[] { "Brackenridge", "AR-26-CO9", "CT-26-IN9" }, t => Assert.DoesNotContain(t, printed, StringComparison.Ordinal));
        }
        // The custodian is told how many are left out, by the line whose record they stand beside, while the order is open.
        var order = await GetAsync(narrow);
        Assert.Equal([(r.IncidentId, 2), (caseId, 1)],
            order.Inspection!.LeftOut.Select(l => (order.ScopeLines.Single(s => s.Id == l.LineId).RecordId, l.Records)).OrderByDescending(l => l.Records));

        // An order that lists them all prints them, each beside the other.
        var whole = await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CaseRecord, caseId),
            (CourtOrders.ArrestRecord, other), (CourtOrders.CitationRecord, otherCitation));
        var incident = Printed(await PrintAsync(whole, r.IncidentId));
        Assert.All(new[] { "Brackenridge", "AR-26-CO9", "CT-26-IN9" }, t => Assert.Contains(t, incident, StringComparison.Ordinal));
        Assert.Contains("Brackenridge", Printed(await PrintAsync(whole, caseId)), StringComparison.Ordinal);
        Assert.Empty((await GetAsync(whole)).Inspection!.LeftOut);

        // And the arrest's or the citation's own print does not name a sealed report that the order does not list.
        string number;
        await using (var db = CreateDb())
            number = await db.Incidents.Where(i => i.Id == r.IncidentId).Select(i => i.IncidentNum).SingleAsync();
        var alone = await OpenedAsync(null, (CourtOrders.ArrestRecord, other), (CourtOrders.CitationRecord, otherCitation));
        Assert.DoesNotContain(number, Printed(await PrintAsync(alone, other)), StringComparison.Ordinal);
        Assert.DoesNotContain(number, Printed(await PrintAsync(alone, otherCitation)), StringComparison.Ordinal);
        Assert.Contains(number, Printed(await PrintAsync(whole, other)), StringComparison.Ordinal);
        Assert.Contains(number, Printed(await PrintAsync(whole, otherCitation)), StringComparison.Ordinal);
    }

    /// <summary>The case's own list of filings gives such a custodian no arrest, so the filing is known by the arrest it is stored with.</summary>
    [Fact]
    public async Task A_filing_for_a_sealed_arrest_the_custodian_may_not_open_is_left_off_a_cases_print_too()
    {
        var r = await ArrestAsync();
        var otherName = await CreateNameAsync("Brackenridge", "Ottoline", new DateTime(1985, 1, 1));
        await Send(new CreateArrestCommand(otherName, DateTime.UtcNow.Date.AddDays(-30).AddHours(11), [r.IncidentNumber], "AR-26-CO9"));
        Guid other;
        await using (var db = CreateDb())
            other = await db.Arrests.Where(a => a.NameId == otherName).Select(a => a.Id).SingleAsync();
        var caseId = await OpenCaseAsync(r.IncidentId);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "Two people were seen at the till."));
        await FileAsync(caseId, r.NameId, r.ArrestId);
        await FileAsync(caseId, otherName, other);
        await Send(new RestrictRecordCommand(CourtOrders.ArrestRecord, other, nameof(RecordRestrictions.Internal), "Internal inquiry."));
        await SealedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CaseRecord, caseId));
        await SealedAsync((CourtOrders.ArrestRecord, other));
        var orderId = await OpenedAsync(null, (CourtOrders.CaseRecord, caseId));

        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedInternal])));

        Assert.Equal(1, Assert.Single((await GetAsync(orderId)).Inspection!.LeftOut).Records);
        var printed = Printed(await PrintAsync(orderId, caseId));
        Assert.Contains("Quillfeather", printed, StringComparison.Ordinal);
        Assert.DoesNotContain("Brackenridge", printed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_arrests_print_says_nothing_of_a_sealed_primary_report_that_it_is_no_longer_linked_to()
    {
        var (r, number) = await UnlinkedFromPrimaryAsync();
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await SealedAsync((CourtOrders.IncidentRecord, r.IncidentId));

        var narrow = await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId));
        Assert.Equal(1, Assert.Single((await GetAsync(narrow)).Inspection!.LeftOut).Records);
        Assert.DoesNotContain(number, Printed(await PrintAsync(narrow, r.ArrestId)), StringComparison.Ordinal);

        var whole = await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        Assert.Empty((await GetAsync(whole)).Inspection!.LeftOut);
        Assert.Contains($"Primary incident: {number}", Printed(await PrintAsync(whole, r.ArrestId)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_arrest_whose_primary_report_the_custodian_may_not_open_is_not_printed_without_it()
    {
        var (r, number) = await UnlinkedFromPrimaryAsync();
        await Send(new RestrictRecordCommand(CourtOrders.IncidentRecord, r.IncidentId, nameof(RecordRestrictions.Internal), "Internal inquiry."));
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var orderId = await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId));
        var package = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedInternal])));
        Assert.Equal("court-order.scope.unreadable", await CodeAsync(() => PrintAsync(orderId, r.ArrestId)));
        // The return package goes by the same rule.
        Assert.Equal("court-order.scope.unreadable", await CodeAsync(() => Send(new PrintCourtOrderReturnPackageCommand(package))));

        AsCustodian();
        Assert.Contains($"Primary incident: {number}", Printed(await PrintAsync(orderId, r.ArrestId)), StringComparison.Ordinal);
        Assert.Contains($"Primary incident: {number}", Printed(await Send(new PrintCourtOrderReturnPackageCommand(package))), StringComparison.Ordinal);
    }

    /// <summary>An arrest made on a report, its primary incident, and then taken off it: the arrest keeps the report as its primary incident.</summary>
    private async Task<(Record Record, string IncidentNumber)> UnlinkedFromPrimaryAsync()
    {
        var r = await ArrestAsync();
        await using (var db = CreateDb())
        {
            await db.Arrests.Where(a => a.Id == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.PrimaryIncidentId, r.IncidentId));
            await db.ArrestReadModels.Where(a => a.Id == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.PrimaryIncidentId, r.IncidentId));
        }
        await Send(new UnlinkArrestFromIncidentCommand(r.ArrestId, r.IncidentId));
        await using var read = CreateDb();
        Assert.False(await read.IncidentArrestLinks.AnyAsync(l => l.ArrestId == r.ArrestId));
        Assert.Equal(r.IncidentId, await read.Arrests.Where(a => a.Id == r.ArrestId).Select(a => a.PrimaryIncidentId).SingleAsync());
        return (r, await read.Incidents.Where(i => i.Id == r.IncidentId).Select(i => i.IncidentNum).SingleAsync());
    }

    /// <summary>As the return package names it: the person the order names sees the whole record, whichever custodian makes the paper.</summary>
    [Fact]
    public async Task A_place_called_after_somebody_protected_on_another_report_is_printed_as_recorded()
    {
        var r = await ArrestAsync();
        var farm = new LocationFactory().Create(JurisdictionId, new LocationContent { Kind = LocationKinds.NamedPlace, City = "Allen", PlaceNames = ["Zephyrine farm"] });
        var victim = await CreateNameAsync("Zephyrine", "Alma", new DateTime(1985, 6, 1));
        await using (var db = CreateDb())
        {
            db.Locations.Add(farm);
            await db.SaveChangesAsync();
            await db.Names.Where(n => n.Id == victim).ExecuteUpdateAsync(s => s.SetProperty(n => n.PrimaryLocationId, farm.Id));
            await db.Arrests.Where(a => a.Id == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.LocationId, farm.Id));
            await db.ArrestReadModels.Where(a => a.Id == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.LocationId, farm.Id));
        }
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, await CreateIncidentAsync(), victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var orderId = await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId));
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RecordsPseudonym])));

        // Their own print of the arrest keeps the name back.
        Assert.DoesNotContain("Zephyrine", Printed(await Send(new PrintArrestReportCommand(Id: r.ArrestId))), StringComparison.Ordinal);
        Assert.Contains("Location: Zephyrine farm, Allen", Printed(await PrintAsync(orderId, r.ArrestId)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Whoever_reads_less_than_the_whole_record_prints_none_of_it()
    {
        var r = await ArrestAsync();
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var orderId = await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId));

        // Their print would leave the incidents or the charges out, and the paper would not say so.
        foreach (var missing in new[] { Permissions.RecordsPrint, Permissions.IncidentRead, Permissions.ChargeRead })
        {
            ActWith(new HashSet<string>(Clerk.Except([missing])));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => PrintAsync(orderId, r.ArrestId));
        }

        AsCustodian();
        Assert.Empty((await GetAsync(orderId)).Inspection!.Prints);
    }

    [Fact]
    public async Task A_print_is_a_copy_that_left_for_a_custodian_of_records_and_for_nobody_else()
    {
        var r = await ArrestAsync();
        var seal = await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var orderId = await OpenedAsync(null, (CourtOrders.ArrestRecord, r.ArrestId));
        var report = await PrintAsync(orderId, r.ArrestId);

        // While it is sealed, and once it is not: an order to remove the record owes a letter to whoever holds a copy (D30).
        var expunging = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(expunging, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        AssertListed(await CopiesAsync(expunging));
        await LiftSealAsync(seal);
        AssertListed(await CopiesAsync(expunging));

        // That the record was sealed is not a clerk's to know once the seal is off.
        AsClerk();
        var seen = await CopiesAsync(expunging);
        Assert.DoesNotContain(seen.Copies, c => c.Kind == CourtOrders.InspectionPrintCopy || c.Recipient == Inspector || c.Reference == report.Header.OutputNumber);
        Assert.Equal((0, 0), (seen.HiddenLineCount, seen.HiddenCopyCount));

        // Stored when the order is carried out, by whoever carries it out.
        AsCustodian();
        await DecideEveryNameFieldAsync(expunging, clear: false);
        await ConfirmAsync(expunging);
        await ReadTextsAsync(expunging);
        await CarryOutAsync(expunging);
        AssertListed(await CopiesAsync(expunging));
        AsClerk();
        seen = await CopiesAsync(expunging);
        Assert.DoesNotContain(seen.Copies, c => c.Kind == CourtOrders.InspectionPrintCopy);
        Assert.Equal(0, seen.HiddenCopyCount);

        void AssertListed(CourtOrderCopiesThatLeftDto copies)
        {
            var copy = Assert.Single(copies.Copies, c => c.Kind == CourtOrders.InspectionPrintCopy);
            Assert.Equal((Inspector, report.Header.OutputNumber, (Guid?)UserA), (copy.Recipient, copy.Reference, copy.ByUserId));
            Assert.Single(copy.LineIds);
        }
    }

    [Theory]
    [InlineData(CourtOrderKinds.TexasJuvenileInspection, CourtOrderKinds.TexasNamedPerson, null)]
    [InlineData(CourtOrderKinds.TexasJuvenileInspection, CourtOrderKinds.TexasNamedPerson, Inspector)]
    [InlineData(CourtOrderKinds.GenericInspect, CourtOrderKinds.PrivateInspector, null)]
    public async Task A_copy_for_somebody_who_is_not_a_criminal_justice_agency_is_not_made_yet(string kind, string inspector, string? releasedTo)
    {
        var r = await ArrestAsync();
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var orderId = await LogInspectionAsync(For(inspector, releasedTo: releasedTo), kind, kind == CourtOrderKinds.GenericInspect ? "Example Code sec. 1" : null);
        await ListAsync(orderId, CourtOrders.ArrestRecord, r.ArrestId);
        await OpenAsync(orderId);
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
        var second = await SealedAsync((CourtOrders.ArrestRecord, other.ArrestId));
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

        // The second seal's lift leaves it nothing sealed, though the first came off with another order.
        await LiftSealAsync(second);
        Assert.Equal((CourtOrders.Verified, CourtOrders.InspectionSealLiftedNote), ((await GetAsync(both)).Status, (await GetAsync(both)).ClosedNote));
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

    [Fact]
    public async Task A_case_stays_open_to_inspection_while_another_order_seals_its_report()
    {
        var r = await ArrestAsync();
        var caseId = await OpenCaseAsync(r.IncidentId);
        var ofBoth = await SealedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CaseRecord, caseId));
        var ofReport = await SealedAsync((CourtOrders.IncidentRecord, r.IncidentId));
        var orderId = await OpenedAsync(null, (CourtOrders.CaseRecord, caseId));

        // The case has no mark but its report's, and the report is sealed still.
        await LiftSealAsync(ofBoth);
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        await PrintAsync(orderId, caseId);

        await LiftSealAsync(ofReport);
        Assert.Equal(CourtOrders.Verified, (await GetAsync(orderId)).Status);
    }

    /// <summary>Everything the paper says, one line for each thing on it.</summary>
    private static string Printed(RecordReport report) => string.Join("\n", report.Sections.SelectMany(s => s.Blocks).SelectMany(b => b switch
    {
        ReportFields f => f.Fields.Select(x => $"{x.Label}: {x.Value}"),
        ReportTable t => t.Rows.Select(row => string.Join(" | ", row)),
        ReportText t => [$"{t.Heading} {t.Meta} {t.Body}"],
        ReportNote n => [n.Text],
        _ => Array.Empty<string>(),
    }));
}
