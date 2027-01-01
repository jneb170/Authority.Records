using System.Text.Json;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// An order that destroys a record which an earlier order let the agency keep closed (roadmap 1.20 PR 7b-4; <c>Documents/specs/3.3-sealing-and-expunction.md</c>, D16
/// and B3 (4)): it is logged from that order's line, is a removal like any other, and is a custodian's of records alone from its logging and for good.
/// </summary>
public sealed class CourtOrderRetainedRemovalTests : CourtOrderEndingHarness
{
    private const string LaterCause = "EX-2028-00017";

    private static LogCourtOrderCommand LogOf(Guid? lineId, string kind = CourtOrderKinds.TexasExpunction) => new(
        kind, Court, LaterCause, "Example", Today.AddDays(-40), Today.AddDays(-5), "Linus Harrowgate", new DateOnly(1988, 7, 3),
        ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromOther, ReceivedBy: CourtOrders.OtherMethod,
        Matters: [new CourtOrderMatterInput("The period to bring charges ended.", new DateOnly(2025, 3, 9), null, null, null, null)], OfRetainedLineId: lineId);

    private async Task<Guid> LogOfAsync(Guid lineId) => (await Send(LogOf(lineId))).Id;

    private Task RemoveAsync(Guid orderId, string type, Guid recordId) =>
        Send(new AddCourtOrderScopeLineCommand(orderId, null, type, recordId, CourtOrders.Remove, Instruction: "Adviser: remove it."));

    /// <summary>The order that destroys these records, logged from the line and confirmed.</summary>
    private async Task<Guid> RemovingAsync(Guid lineId, params (string Type, Guid Id)[] records)
    {
        var orderId = await LogOfAsync(lineId);
        foreach (var (type, id) in records)
            await RemoveAsync(orderId, type, id);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        return orderId;
    }

    private Task<Guid> RemovingAsync(Retaining order) => RemovingAsync(order.LineId, (CourtOrders.ArrestRecord, order.Kept.ArrestId));

    private async Task<CourtOrderScopeLineDto> LineOfAsync(Guid orderId, Guid lineId) => (await GetAsync(orderId)).ScopeLines.Single(l => l.Id == lineId);

    private async Task<string> RefusedToLogAsync(LogCourtOrderCommand log)
    {
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => Send(log));
        return refused is DomainException { Code: { } code } ? code : refused.Message;
    }

    private async Task WithdrawAsync(Guid orderId)
    {
        await Send(new ProposeCourtOrderCloseCommand(orderId, null, CourtOrders.Withdrawn, "Logged too early."));
        var asker = Acting;
        ActAs(Supervisor, AgencyA);
        await Send(new ConfirmCourtOrderCloseCommand(orderId, CourtOrders.Withdrawn, await VersionAsync(orderId)));
        ActAs(asker.UserId, asker.AgencyId);
    }

    // ---- The whole way ----

    [Fact]
    public async Task An_order_logged_from_the_line_destroys_the_record_ends_the_line_and_owes_the_court_its_letters()
    {
        var order = await RetainedAsync();
        var owed = (await GetAsync(order.OrderId)).LettersOwed;
        Assert.NotEmpty(owed);

        var later = await RemovingAsync(order);

        // Each says where the other is.
        var page = await GetAsync(later);
        var first = await GetAsync(order.OrderId);
        Assert.Equal((order.LineId, (Guid?)order.OrderId, first.Number, (int?)2),
            (page.OfRetainedLine!.LineId, page.OfRetainedLine.OrderId, page.OfRetainedLine.Number, page.OfRetainedLine.Line));
        Assert.Null(first.OfRetainedLine);
        Assert.Equal(new CourtOrderRemovalWaitingDto(later, page.Number), first.ScopeLines.Single(l => l.Id == order.LineId).Retained!.Removal);
        var waiting = Assert.Single(await Send(new GetCourtOrderRetainedLinesQuery()));
        Assert.Equal((order.LineId, new CourtOrderRemovalWaitingDto(later, page.Number), false), (waiting.LineId, waiting.Removal, waiting.PersonOut));

        await CarryOutAsync(later);

        await using (var db = CreateDb())
        {
            Assert.False(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == order.Kept.ArrestId));
            Assert.False(await db.ArrestReadModels.IgnoreQueryFilters().AnyAsync(a => a.Id == order.Kept.ArrestId));
            Assert.False(await db.Set<RestrictedRecord>().IgnoreQueryFilters().AnyAsync(r => r.RecordId == order.Kept.ArrestId));
        }
        var ended = (await OrderInDbAsync(order.OrderId)).ScopeLines.Single(l => l.Id == order.LineId);
        Assert.Equal((CourtOrders.EndedAsRemoved, false), (ended.EndedAs, ended.KeepsClosed));
        Assert.Null((await LineOfAsync(order.OrderId, order.LineId)).Retained?.Removal);
        Assert.Empty(await Send(new GetCourtOrderRetainedLinesQuery()));

        // The court is told of this record too, as of any that an order destroys, and the order ends with that.
        Assert.Equal(owed, (await GetAsync(later)).LettersOwed);
        await EndAsync(later);
        var stored = await OrderInDbAsync(later);
        Assert.Equal((CourtOrders.Verified, true, order.LineId), (stored.Status, stored.IsReduced, stored.OfRetainedLineId));
        AsClerk();
        Assert.Null(await Send(new GetCourtOrderQuery(later)));
    }

    [Fact]
    public async Task A_report_kept_closed_goes_with_its_case_and_both_lines_of_the_first_order_end()
    {
        var (removed, kept) = await TwoArrestsAsync();
        AsCustodian();
        var caseId = await OpenCaseAsync(kept.IncidentId);
        var orderId = await LogAsync(Today.AddDays(-5));
        await RemoveAsync(orderId, CourtOrders.ArrestRecord, removed.ArrestId);
        var lines = new List<Retaining>();
        foreach (var (type, id) in new[] { (CourtOrders.IncidentRecord, kept.IncidentId), (CourtOrders.CaseRecord, caseId), (CourtOrders.ArrestRecord, kept.ArrestId) })
        {
            lines.Add(new Retaining(orderId, removed, kept, await Send(new AddCourtOrderScopeLineCommand(
                orderId, null, type, id, CourtOrders.Retain, Note: Clause, RetainClosed: true, Instruction: "Adviser: as the order says."))));
            await SayTermsAsync(lines[^1]);
            await DecideKeptNameFieldsAsync(lines[^1], clear: false);
        }
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await LeaveEveryTextAsync(orderId);
        await CarryOutAsync(orderId);
        Assert.Equal((Sealed, Sealed), (await MarksOfAsync(kept.IncidentId), await MarksOfAsync(kept.ArrestId)));

        // One later order, logged from one of the lines, destroys all of it.
        var later = await RemovingAsync(lines[0].LineId, (CourtOrders.ArrestRecord, kept.ArrestId), (CourtOrders.IncidentRecord, kept.IncidentId), (CourtOrders.CaseRecord, caseId));
        await CarryOutAsync(later);

        await using var db = CreateDb();
        Assert.False(await db.Incidents.IgnoreQueryFilters().AnyAsync(i => i.Id == kept.IncidentId));
        Assert.False(await db.Cases.IgnoreQueryFilters().AnyAsync(c => c.Id == caseId));
        Assert.False(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == kept.ArrestId));
        var first = await OrderInDbAsync(orderId);
        Assert.All(lines, line => Assert.Equal(CourtOrders.EndedAsRemoved, first.ScopeLines.Single(l => l.Id == line.LineId).EndedAs));
        Assert.Empty(await Send(new GetCourtOrderRetainedLinesQuery()));
    }

    /// <summary>The report is somebody else's too: the person is taken out of it, and it stays closed until a custodian says that nothing keeps it closed any more.</summary>
    [Fact]
    public async Task A_report_that_is_somebody_elses_too_stays_and_its_line_waits_in_the_queue_to_end_as_lifted()
    {
        AsCustodian();
        var r = await SharedReportAsync();
        await WithoutTextAsync(r.IncidentId);
        var removed = await QuietArrestAsync("AR-26-RT9", "Harrowgate", "Linus");
        var orderId = await LogAsync(Today.AddDays(-5));
        await RemoveAsync(orderId, CourtOrders.ArrestRecord, removed.ArrestId);
        var line = new Retaining(orderId, removed, removed, await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Retain,
            PersonNameId: r.PersonId, Note: Clause, RetainClosed: true, Instruction: "Adviser: as the order says.")));
        await SayTermsAsync(line);
        await DecideKeptNameFieldsAsync(line, clear: false);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await LeaveEveryTextAsync(orderId);
        await CarryOutAsync(orderId);
        Assert.Equal(Sealed, await MarksOfAsync(r.IncidentId));

        var later = await LogOfAsync(line.LineId);
        await RemoveAsync(later, CourtOrders.ArrestRecord, r.ArrestId);
        await TakeOutAsync(later, CourtOrders.IncidentRecord, r.IncidentId, r.PersonId, r.Suspect, r.Witness);
        await ConfirmAsync(later);
        await ReadTextsAsync(later);
        await CarryOutAsync(later);

        Assert.Equal(Sealed, await MarksOfAsync(r.IncidentId));
        var waiting = Assert.Single(await Send(new GetCourtOrderRetainedLinesQuery()));
        Assert.Equal((line.LineId, true, (CourtOrderRemovalWaitingDto?)null), (waiting.LineId, waiting.PersonOut, waiting.Removal));
        // Nothing of the person is left in it to destroy.
        Assert.Equal(CourtOrders.RetainedLineCode, await RefusedToLogAsync(LogOf(line.LineId)));
        await AskEndAsync(line);
        await ConfirmEndAsync(line);
        Assert.Equal(None, await MarksOfAsync(r.IncidentId));
        Assert.Empty(await Send(new GetCourtOrderRetainedLinesQuery()));
    }

    [Fact]
    public async Task One_later_order_destroys_two_records_that_one_order_kept_closed()
    {
        var (removed, kept) = await TwoArrestsAsync();
        var second = await QuietArrestAsync("AR-26-RT3", "Harrowgate", "Linus");
        AsCustodian();
        var order = await RetainingAsync(removed, kept);
        var other = order with
        {
            Kept = second,
            LineId = await Send(new AddCourtOrderScopeLineCommand(order.OrderId, null, CourtOrders.ArrestRecord, second.ArrestId, CourtOrders.Retain,
                Note: Clause, RetainClosed: true, Instruction: "Adviser: as the order says.")),
        };
        foreach (var line in new[] { order, other })
        {
            await SayTermsAsync(line);
            await DecideKeptNameFieldsAsync(line, clear: false);
        }
        await ConfirmAsync(order.OrderId);
        await ReadTextsAsync(order.OrderId);
        await CarryOutAsync(order.OrderId);

        var later = await RemovingAsync(order.LineId, (CourtOrders.ArrestRecord, kept.ArrestId), (CourtOrders.ArrestRecord, second.ArrestId));
        await CarryOutAsync(later);

        var first = await OrderInDbAsync(order.OrderId);
        Assert.All(new[] { order, other }, l => Assert.Equal(CourtOrders.EndedAsRemoved, first.ScopeLines.Single(s => s.Id == l.LineId).EndedAs));
        Assert.Empty(await Send(new GetCourtOrderRetainedLinesQuery()));
    }

    // ---- When it may be logged ----

    [Fact]
    public async Task It_is_logged_only_from_a_line_that_keeps_its_record_closed_and_a_refusal_takes_no_number()
    {
        var order = await RetainedAsync();
        Custodians.Count = 1;
        var unknown = await RefusedToLogAsync(LogOf(Guid.NewGuid()));
        Assert.Equal(CourtOrderRules.NotFound, unknown);
        var ordinary = (await GetAsync(order.OrderId)).ScopeLines.Single(l => l.Id != order.LineId).Id;
        Assert.Equal(unknown, await RefusedToLogAsync(LogOf(ordinary)));
        Assert.Equal("court-order.kind", await RefusedToLogAsync(LogOf(order.LineId, CourtOrderKinds.TexasJuvenileSealing)));
        await Assert.ThrowsAnyAsync<Exception>(() => Send(LogOf(Guid.Empty)));

        // Nobody else is told whether there is such a line.
        AsClerk();
        Assert.Equal(unknown, await RefusedToLogAsync(LogOf(order.LineId)));
        Assert.Equal(unknown, await RefusedToLogAsync(LogOf(Guid.NewGuid())));
        Custodians.Count = 0;
        Assert.Equal(CourtOrders.NoCustodianCode, await RefusedToLogAsync(LogOf(order.LineId)));
        Assert.Equal(CourtOrders.NoCustodianCode, await RefusedToLogAsync(LogOf(Guid.NewGuid())));
        AsCustodian();
        ActAsDemoVisitor();
        Assert.Equal(CourtOrderRules.DemoCode, await RefusedToLogAsync(LogOf(order.LineId)));
        ActAsDemoVisitor(false);

        // The end that waits is taken back first.
        await AskEndAsync(order);
        Assert.Equal("court-order.status", await RefusedToLogAsync(LogOf(order.LineId)));
        await Send(new CancelCourtOrderRetainedLineEndCommand(order.OrderId, null, order.LineId));

        // One at a time.
        var first = await GetAsync(order.OrderId);
        var logged = await Send(LogOf(order.LineId));
        Assert.Equal("court-order.status", await RefusedToLogAsync(LogOf(order.LineId)));
        Assert.Equal(NumberOf(first.Number) + 1, NumberOf(logged.Number));
        await WithdrawAsync(logged.Id);
        var again = await Send(LogOf(order.LineId));
        Assert.Equal(NumberOf(logged.Number) + 1, NumberOf(again.Number));

        // Nor from a line that ended.
        await WithdrawAsync(again.Id);
        await AskEndAsync(order);
        await ConfirmEndAsync(order);
        Assert.Equal("court-order.status", await RefusedToLogAsync(LogOf(order.LineId)));
    }

    private static int NumberOf(string number) => int.Parse(number[(number.LastIndexOf('-') + 1)..]);

    [Fact]
    public async Task A_record_kept_in_ordinary_use_needs_no_order_from_its_line()
    {
        var (removed, kept) = await TwoArrestsAsync();
        AsCustodian();
        var orderId = await LogAsync(Today.AddDays(-5));
        await RemoveAsync(orderId, CourtOrders.ArrestRecord, removed.ArrestId);
        var lineId = await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, kept.ArrestId, CourtOrders.Retain,
            Note: Clause, RetainClosed: false, Instruction: "Adviser: as the order says."));
        await ConfirmAsync(orderId);
        await CarryOutAsync(orderId);

        Assert.Equal(CourtOrderRules.NotFound, await RefusedToLogAsync(LogOf(lineId)));
        // A clerk logs the later paper as any other.
        AsClerk();
        await DestroyedAsync(kept.ArrestId);
        Assert.Equal(CourtOrders.EndedAsRemoved, (await OrderInDbAsync(orderId)).ScopeLines.Single(l => l.Id == lineId).EndedAs);
    }

    [Fact]
    public async Task The_line_does_not_end_as_lifted_while_an_order_to_destroy_the_record_waits()
    {
        var order = await RetainedAsync();
        await AskEndAsync(order);
        await Send(new CancelCourtOrderRetainedLineEndCommand(order.OrderId, null, order.LineId));
        var later = await RemovingAsync(order);

        var refused = await Assert.ThrowsAsync<DomainException>(() => AskEndAsync(order));
        Assert.Equal("court-order.status", refused.Code);
        Assert.DoesNotContain((await GetAsync(later)).Number, refused.Message);
        // "As removed" is refused in its own words, whether or not one waits.
        Assert.Equal(CourtOrders.RetainedLineCode, (await Assert.ThrowsAsync<DomainException>(() => AskEndAsync(order, CourtOrders.EndedAsRemoved))).Code);
        // An end asked for before, as after two people worked at the same moment, is not confirmed either.
        await using (var db = CreateDb())
        {
            var stored = await db.CourtOrders.IgnoreQueryFilters().SingleAsync(o => o.Id == order.OrderId);
            stored.AskRetainedLineEnd(order.LineId, CourtOrders.EndedAsLifted, NewCharge, UserA, DateTime.UtcNow);
            await db.SaveChangesAsync();
        }
        Assert.Equal("court-order.status", (await Assert.ThrowsAsync<DomainException>(() => ConfirmEndAsync(order))).Code);
        AsCustodian();
        await Send(new CancelCourtOrderRetainedLineEndCommand(order.OrderId, null, order.LineId));

        await WithdrawAsync(later);

        Assert.Null((await LineOfAsync(order.OrderId, order.LineId)).Retained!.Removal);
        await AskEndAsync(order);
        await ConfirmEndAsync(order);
        Assert.Equal(None, await MarksOfAsync(order.Kept.ArrestId));
    }

    // ---- Who finds it ----

    /// <summary>Every request about one order, for the same order's own versions and ids, so that only the order's id decides what it answers.</summary>
    private static IReadOnlyList<Func<Guid, IBaseRequest>> EveryRequest(CourtOrderDto page, Guid record)
    {
        var (version, scope, line, item) = (Guid.Parse(page.Version), Guid.Parse(page.ScopeVersion), page.ScopeLines[0].Id, Guid.NewGuid());
        var matter = page.Matters is [var first, ..] ? first.Id : item; // an order that ended keeps none
        var digest = new string('a', CourtOrders.DigestLength);
        return
        [
            id => new GetCourtOrderQuery(id),
            id => new GetCourtOrderCandidatesQuery(id),
            id => new GetCourtOrderClosesWithQuery(id),
            id => new GetCourtOrderCopiesThatLeftQuery(id),
            id => new GetCourtOrderLineRowsQuery(id, line),
            id => new GetCourtOrderNameFieldsQuery(id, line),
            id => new GetCourtOrderTextReviewQuery(id),
            id => new UpdateCourtOrderCommand(id, null, Court, LaterCause, "Example", null, null, "Linus Harrowgate", null),
            id => new RecordCourtOrderReceiptCommand(id, null, Today, CourtOrders.FromCourt, CourtOrders.SecureEmail),
            id => new EnterCourtOrderDetailsCommand(
                id, version, Court, LaterCause, "Example", null, null, "Linus Harrowgate", null, Today, CourtOrders.FromCourt, CourtOrders.SecureEmail),
            id => new SetCourtOrderDueDateCommand(id, null, Today.AddDays(20), "The court set it."),
            id => new AddCourtOrderMatterCommand(id, null, new CourtOrderMatterInput("Theft", Today.AddDays(-400), null, null, null, null)),
            id => new RemoveCourtOrderMatterCommand(id, null, matter),
            id => new AddCourtOrderScopeLineCommand(id, null, CourtOrders.ArrestRecord, record, CourtOrders.Remove, Instruction: "Adviser: remove it."),
            id => new ChangeCourtOrderScopeLineCommand(id, null, line, CourtOrders.Remove, Instruction: "Adviser: remove it."),
            id => new RemoveCourtOrderScopeLineCommand(id, null, line),
            id => new SetAsideCourtOrderCandidatesCommand(id, null, [new CourtOrderCandidateRef(CourtOrders.ArrestRecord, record)], CourtOrders.DifferentPerson),
            id => new RemoveCourtOrderSetAsideCommand(id, null, item),
            id => new DeclareCourtOrderScopeCompleteCommand(id, null),
            id => new ReopenCourtOrderScopeCommand(id, null),
            id => new ConfirmCourtOrderScopeCommand(id, scope),
            id => new HoldCourtOrderCommand(id, null, CourtOrders.AppealPending),
            id => new ReleaseCourtOrderHoldCommand(id, null),
            id => new ProposeCourtOrderCloseCommand(id, null, CourtOrders.Withdrawn, "Logged by mistake."),
            id => new CancelCourtOrderCloseCommand(id, null),
            id => new ConfirmCourtOrderCloseCommand(id, CourtOrders.Withdrawn, version),
            id => new CarryOutCourtOrderCommand(id, scope, version),
            id => new LiftCourtOrderCommand(id, null, VacatedSeal),
            id => new CancelCourtOrderLiftCommand(id, null),
            id => new ConfirmCourtOrderLiftCommand(id, version),
            id => new DecideCourtOrderLineRowsCommand(id, version, line, [new CourtOrderLineRowInput(item, digest, CourtOrders.KeepRow)]),
            id => new DecideCourtOrderNameFieldsCommand(id, version, line, [new CourtOrderNameFieldInput(item, CourtOrders.NameFbiNumber, digest, true)]),
            id => new SetCourtOrderRetainedLineTermsCommand(id, null, line, LiftCondition, ReviewOn),
            id => new SetCourtOrderRetainedLineReviewCommand(id, null, line, ReviewOn),
            id => new EndCourtOrderRetainedLineCommand(id, null, line, CourtOrders.EndedAsLifted, NewCharge),
            id => new CancelCourtOrderRetainedLineEndCommand(id, null, line),
            id => new ConfirmCourtOrderRetainedLineEndCommand(id, version, line),
            id => new SetCourtOrderInspectionCommand(id, null, new CourtOrderInspectionInput(CourtOrderKinds.TexasProsecutor, "Idris Vantongeren", "Review", Today.AddDays(30))),
            id => new OpenCourtOrderInspectionCommand(id, scope),
            id => new CloseCourtOrderInspectionCommand(id, null),
            id => new PrintSealedRecordForInspectionCommand(id, line),
            id => new GetInspectionCopyReviewQuery(id),
            id => new DecideInspectionCopyTextCommand(id, scope, record, item, digest, null, CourtOrderTexts.PrintWhole),
            id => new NameInspectionLinePersonCommand(id, null, line, record),
            id => new PrintCourtOrderReturnPackageCommand(id),
            id => new PrintCourtOrderCertificateCommand(id),
            id => new PrintCourtOrderLetterCommand(id, CourtOrders.ReturnOfRecordsLetter),
            id => new RecordCourtOrderLetterCommand(id, version, CourtOrders.ReturnOfRecordsLetter, Today, CourtOrders.CertifiedMail),
            id => new VerifyCourtOrderCommand(id, version),
            id => new AnswerCourtOrderCheckCommand(id, version, line, true),
            id => new AnswerCourtOrderEvidenceCommand(id, null, CourtOrders.EvidenceToDo),
            id => new RedactCourtOrderTextCommand(id, scope, item, digest, null, [new CourtOrderTextSpan(0, 3)]),
            id => new ConfirmCourtOrderTextCommand(id, scope, item, digest, null),
            id => new DeleteCourtOrderTextRequestCommand(id, scope, item, digest, null),
            id => new KeepCourtOrderFileCommand(id, scope, item, digest, null),
            id => new DeleteCourtOrderFileCommand(id, scope, item, digest, null),
            id => new LeaveCourtOrderTextCommand(id, scope, item, digest, null),
            id => new SealCourtOrderTextRecordCommand(id, scope, item, digest, null, CourtOrders.ArrestRecord, record),
        ];
    }

    private async Task<string> AnswerAsync(IBaseRequest request)
    {
        using var scope = Provider.CreateScope();
        try
        {
            return JsonSerializer.Serialize(await scope.ServiceProvider.GetRequiredService<ISender>().Send((object)request));
        }
        catch (Exception exception)
        {
            // One that a validator stops says nothing of the order: the request here is wrong.
            Assert.False(exception is ValidationException, $"{request.GetType().Name}: {exception.Message}");
            return $"{exception.GetType().Name} {(exception as DomainException)?.Code} {exception.Message}";
        }
    }

    /// <summary>To the clerk, who works the register, carries orders out and is no custodian, the order answers in everything as one that never was.</summary>
    private async Task IsNotThereAsync(Guid orderId, Guid record)
    {
        AsCustodian();
        var requests = EveryRequest(await GetAsync(orderId), record);
        var known = typeof(GetCourtOrderQuery).Assembly.GetTypes().Where(t => t.Namespace == typeof(GetCourtOrderQuery).Namespace && typeof(IBaseRequest).IsAssignableFrom(t)
            && t.GetProperty("Id")?.PropertyType == typeof(Guid)).ToHashSet();
        Assert.Equal(known.Select(t => t.Name).Order(), requests.Select(r => r(orderId).GetType().Name).Order());
        AsClerk();
        var never = Guid.NewGuid();
        foreach (var request in requests)
            Assert.Equal((request(never).GetType().Name, await AnswerAsync(request(never))), (request(orderId).GetType().Name, await AnswerAsync(request(orderId))));
        foreach (var statuses in new IReadOnlyList<string>?[] { null, [CourtOrders.Received, CourtOrders.Scoped, CourtOrders.Confirmed], [CourtOrders.CarriedOut], [CourtOrders.Verified, CourtOrders.Withdrawn] })
            Assert.DoesNotContain((await Send(new GetCourtOrdersQuery(statuses))).Items, o => o.Id == orderId);
        AsCustodian();
        Assert.Contains((await Send(new GetCourtOrdersQuery([CourtOrders.Received, CourtOrders.Scoped, CourtOrders.Confirmed, CourtOrders.CarriedOut, CourtOrders.Verified, CourtOrders.Withdrawn]))).Items, o => o.Id == orderId);
    }

    [Fact]
    public async Task Nobody_but_a_custodian_finds_the_order_from_its_logging_to_its_end()
    {
        Custodians.Count = 1;
        var order = await RetainedAsync();
        var bystander = await QuietArrestAsync("AR-26-RT5", "Vexley", "Orson");
        async Task<string> SeenByTheClerkAsync()
        {
            AsClerk();
            var seen = string.Join('\n', JsonSerializer.Serialize(await GetAsync(order.OrderId)), JsonSerializer.Serialize(await Send(new GetCourtOrdersQuery())),
                await AnswerAsync(new GetCourtOrderRetainedLinesQuery()), await AnswerAsync(new EndCourtOrderRetainedLineCommand(order.OrderId, null, order.LineId, CourtOrders.EndedAsLifted, NewCharge)),
                await AnswerAsync(new AddCourtOrderScopeLineCommand(order.OrderId, null, CourtOrders.ArrestRecord, bystander.ArrestId, CourtOrders.Remove, Instruction: "Adviser: go on.")),
                await AnswerAsync(LogOf(order.LineId)));
            AsCustodian();
            return seen;
        }
        var before = await SeenByTheClerkAsync();

        var later = await LogOfAsync(order.LineId);
        await RemoveAsync(later, CourtOrders.ArrestRecord, order.Kept.ArrestId);
        Assert.Equal(before, await SeenByTheClerkAsync());
        await IsNotThereAsync(later, bystander.ArrestId);
        await ConfirmAsync(later);
        await ReadTextsAsync(later);
        Assert.Equal(before, await SeenByTheClerkAsync());
        await IsNotThereAsync(later, bystander.ArrestId);

        await CarryOutAsync(later);
        await IsNotThereAsync(later, bystander.ArrestId);
        await EndAsync(later);
        await IsNotThereAsync(later, bystander.ArrestId);
    }

    [Fact]
    public async Task A_withdrawn_one_stays_the_custodians_and_the_trail_names_no_line_and_no_first_order()
    {
        Custodians.Count = 1;
        var order = await RetainedAsync();
        var bystander = await QuietArrestAsync("AR-26-RT5", "Vexley", "Orson");
        List<Guid> earlier;
        await using (var db = CreateDb())
            earlier = await db.AuditLogReadModels.IgnoreQueryFilters().Select(a => a.Id).ToListAsync();

        var later = await LogOfAsync(order.LineId);
        await RemoveAsync(later, CourtOrders.ArrestRecord, order.Kept.ArrestId);
        await GetAsync(later);
        await RefusedToLogAsync(LogOf(order.LineId));
        await WithdrawAsync(later);

        await using (var db = CreateDb())
        {
            var rows = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => !earlier.Contains(a.Id)).ToListAsync();
            Assert.NotEmpty(rows);
            foreach (var row in rows.Select(r => JsonSerializer.Serialize(r)))
            {
                Assert.DoesNotContain(order.LineId.ToString(), row, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(order.OrderId.ToString(), row, StringComparison.OrdinalIgnoreCase);
            }
        }
        await IsNotThereAsync(later, bystander.ArrestId);
    }

    // ---- Beside other things on the record ----

    [Fact]
    public async Task A_record_that_a_second_order_sealed_and_that_somebody_is_let_see_goes_all_the_same()
    {
        var order = await RetainedAsync();
        var sealing = await SealedAsync((CourtOrders.ArrestRecord, order.Kept.ArrestId));
        var inspection = await InspectionAsync(order.Kept.ArrestId);

        await CarryOutAsync(await RemovingAsync(order));

        await using (var db = CreateDb())
            Assert.False(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == order.Kept.ArrestId));
        foreach (var id in new[] { order.OrderId, sealing, inspection })
            Assert.Contains((await OrderInDbAsync(id)).ScopeLines, l => l.RecordId == order.Kept.ArrestId && l.EndedAs == CourtOrders.EndedAsRemoved);
        Assert.Empty(await Send(new GetCourtOrderRetainedLinesQuery()));
    }

    [Fact]
    public async Task It_waits_for_evidence_in_custody_as_any_order_that_destroys_does()
    {
        var order = await RetainedAsync();
        await TakeEvidenceAsync(order.Kept.ArrestId);
        var later = await RemovingAsync(order);

        await RefusedAsync(later);

        Assert.Equal(Sealed, await MarksOfAsync(order.Kept.ArrestId));
        Assert.Equal(later, (await LineOfAsync(order.OrderId, order.LineId)).Retained!.Removal!.OrderId);
    }

    // ---- The name records it leaves ----

    /// <summary>Which name records are left on nothing is told as far as the reader sees: a name missing from the list would tell of a record they may not open.</summary>
    [Fact]
    public async Task The_page_says_which_name_records_are_left_on_no_record_that_the_reader_may_open()
    {
        var first = await QuietArrestAsync("AR-26-NL1");
        AsClerk();
        var orderId = await LogAsync(Today.AddDays(-5));
        await RemoveAsync(orderId, CourtOrders.ArrestRecord, first.ArrestId);
        async Task<List<Guid>?> LeftAsync() => (await GetAsync(orderId)).NamesLeft?.Select(n => n.NameId).ToList();
        Assert.Equal([first.NameId], await LeftAsync());

        // Another record of the person, open to everybody: nothing is left without one.
        var other = await ArrestOfAsync(first.NameId, "AR-26-NL3");
        Assert.Equal([], await LeftAsync());
        // Sealed: a custodian sees that the name is still on it, and a clerk reads what they would read without it.
        AsCustodian();
        await SealedAsync((CourtOrders.ArrestRecord, other));
        Assert.Equal([], await LeftAsync());
        AsClerk();
        Assert.Equal([first.NameId], await LeftAsync());

        // On the order itself, or for who reads no name records, there is nothing to say.
        await RemoveAsync(orderId, CourtOrders.NameRecord, first.NameId);
        Assert.Equal([], await LeftAsync());
        ActWith(NoCustodian.Except([Permissions.NameRead]).ToHashSet());
        Assert.Null(await LeftAsync());
    }

    /// <summary>A victim whose name is kept from the reader is not told by a name record's number either (1.19, D26): the page hides the line of such a report whole.</summary>
    [Fact]
    public async Task A_protected_victims_name_record_is_not_among_them_for_who_may_not_know_the_victim()
    {
        var record = await ArrestAsync("AR-26-NL5");
        var victim = await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3));
        var entry = await PutOnReportAsync(record.IncidentId, victim, "Victim");
        AsClerk();
        var orderId = await LogAsync(Today.AddDays(-5));
        await RemoveAsync(orderId, CourtOrders.IncidentRecord, record.IncidentId);
        async Task<bool> IsToldAsync() => (await GetAsync(orderId)).NamesLeft!.Any(n => n.NameId == victim);
        ActWith(NoCustodian.Except([Permissions.RecordsPseudonym]).ToHashSet());
        Assert.True(await IsToldAsync());

        AsCustodian();
        await Send(new RecordVictimPseudonymCommand(entry, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        AsClerk();
        Assert.True(await IsToldAsync());
        ActWith(NoCustodian.Except([Permissions.RecordsPseudonym]).ToHashSet());
        Assert.Equal([], (await GetAsync(orderId)).NamesLeft!);
    }

    /// <summary>Another arrest of somebody who has one, on no report.</summary>
    private async Task<Guid> ArrestOfAsync(Guid nameId, string number)
    {
        var at = DateTime.UtcNow.Date.AddDays(-3).AddHours(10);
        await Send(new CreateArrestCommand(nameId, at, [], number));
        await using var db = CreateDb();
        return await db.Arrests.Where(a => a.NameId == nameId && a.ArrestedAt == at).Select(a => a.Id).SingleAsync();
    }
}
