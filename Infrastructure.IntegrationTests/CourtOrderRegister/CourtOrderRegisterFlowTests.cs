using Authority.Records.Testing;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration;
using Modules.Records.Application.Configurations.Commands.ResetAgencySetting;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The court order register (roadmap 1.20 and 3.3, PR 2) through the real pipeline on SQLite: who may see and work it,
/// one agency's orders hidden from another, the records a scope may name, the two-person rules, and a trail that never
/// holds the person or the records an order reaches (decisions D21, D25, D32 of
/// <c>Documents/specs/3.3-sealing-and-expunction.md</c>). Nothing here changes a record: carrying an order out is a
/// later slice.
/// </summary>
public sealed class CourtOrderRegisterFlowTests : MasterIndexHarness
{
    private const string SubjectName = "Marlowe Quillfeather";
    private const string Court = "County Court at Law No. 9 of Example County";
    private const string CauseNumber = "CR-2025-00417-EXP";

    private static readonly IReadOnlySet<string> Clerk = new HashSet<string>(Permissions.Agency);
    private static readonly Guid Supervisor = Guid.NewGuid();

    public CourtOrderRegisterFlowTests() => ActWith(Clerk);

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));

    private Task<LoggedCourtOrder> LogAsync(
        string kind = CourtOrderKinds.TexasExpunction, DateOnly? receivedOn = null, string? authority = null, bool noticeOnly = false) =>
        Send(new LogCourtOrderCommand(
            kind, Court, CauseNumber, "Example", null, null, SubjectName, new DateOnly(1990, 4, 12), authority,
            ReceivedOn: noticeOnly ? null : receivedOn ?? Today.AddDays(-3),
            ReceivedFrom: noticeOnly ? null : CourtOrders.FromCourt,
            ReceivedBy: noticeOnly ? null : CourtOrders.SecureEmail,
            HearingOn: noticeOnly ? Today.AddDays(40) : null,
            Matters: [new CourtOrderMatterInput("Theft of property, Elm Street", new DateOnly(2025, 3, 9), null, CauseNumber, "Example Police Department", "TRN-9911223344")]));

    private async Task<(Guid ArrestId, Guid NameId)> ArrestAsync(string number = "AR-26-CO1")
    {
        var incidentId = await CreateIncidentAsync();
        long incidentNumber;
        await using (var db = CreateDb())
            incidentNumber = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        var nameId = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        await Send(new CreateArrestCommand(nameId, DateTime.UtcNow.Date.AddDays(-30).AddHours(10), [incidentNumber], number));
        await using var read = CreateDb();
        return (await read.Arrests.Where(a => a.NameId == nameId).Select(a => a.Id).SingleAsync(), nameId);
    }

    private async Task<CourtOrderDto> GetAsync(Guid id) => (await Send(new GetCourtOrderQuery(id)))!;

    /// <summary>
    /// Sets aside, as someone else's, every candidate the caller can open that is still undecided (D8, PR 3): these flows put
    /// in the scope only the records they name, and the search also proposes, for one, the incident an arrest is linked to.
    /// </summary>
    private async Task DecideTheRestAsync(Guid id)
    {
        var candidates = (await Send(new GetCourtOrderCandidatesQuery(id)))!;
        var undecided = candidates.Candidates.Where(c => c.Decision == GetCourtOrderCandidatesHandler.Undecided)
            .Select(c => new CourtOrderCandidateRef(c.RecordType, c.RecordId)).ToList();
        if (undecided.Count > 0)
            await Send(new SetAsideCourtOrderCandidatesCommand(id, null, undecided, CourtOrders.DifferentPerson));
    }

    [Fact]
    public async Task A_logged_order_is_numbered_dated_and_read_back_and_its_trail_holds_nothing_of_the_person()
    {
        // An entry the domain refuses (received on a day that has not come) takes no number: the first order is 000001.
        var refused = await Assert.ThrowsAsync<DomainException>(() => LogAsync(receivedOn: Today.AddDays(30)));
        Assert.Equal("court-order.date", refused.Code);
        var logged = await LogAsync();

        Assert.Matches(@"^CO-\d{4}-000001$", logged.Number);
        Assert.Equal(CourtOrders.Received, logged.Status);
        Assert.Equal(Today.AddDays(-3).AddDays(ConfigurationKeys.DefaultCourtOrderTargetDays), logged.DueOn);
        Assert.Equal(CourtOrders.AgencyTargetBasis, logged.DueBasis);

        var order = await GetAsync(logged.Id);
        Assert.Equal(SubjectName, order.SubjectName);
        Assert.Equal("Code of Criminal Procedure ch. 55A", order.Authority);
        Assert.Null(order.StatutoryDueOn);
        Assert.Single(order.Matters);
        Assert.NotNull(order.ReturnOnlyHelp);

        var listed = Assert.Single((await Send(new GetCourtOrdersQuery())).Items);
        Assert.Equal(logged.Id, listed.Id);
        Assert.False(listed.DueIsStatutory);
        // A list by kind names every order it showed, so its row must not keep the kind.
        Assert.Single((await Send(new GetCourtOrdersQuery())).Items, i => i.KindCode == CourtOrderKinds.TexasExpunction);

        // D25: the outbox and the audit trail outlive the order, so they never carry the subject, the court, the cause
        // number, a matter or the tracking number: only the order's number.
        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters().ToListAsync();
        var outbox = await db.OutboxMessages.IgnoreQueryFilters().Select(o => o.Content).ToListAsync();
        Assert.Contains(audit, a => a.Message.Contains(logged.Number));
        string[] typed = [SubjectName, "Quillfeather", Court, CauseNumber, "Elm Street", "TRN-9911223344", "1990-04-12"];
        IdentifierLeakAssert.NotInJson(System.Text.Json.JsonSerializer.Serialize(outbox), typed);
        IdentifierLeakAssert.NotInJson(System.Text.Json.JsonSerializer.Serialize(audit), typed);
        Assert.All(audit, a => Assert.All(typed, t => Assert.DoesNotContain(t, a.Message + a.Payload)));
        // Nor the kind: an auditor learns that an order was worked, not that it was an expunction.
        Assert.All(audit, a => Assert.DoesNotContain("TX-EXPUNCTION", a.Message + a.Payload));
        Assert.All(outbox, o => Assert.DoesNotContain("TX-EXPUNCTION", o));
    }

    [Fact]
    public async Task The_register_is_closed_to_everyone_without_its_permissions_and_to_the_administrator_by_default()
    {
        var logged = await LogAsync();

        ActWith(new HashSet<string>(Clerk.Except([Permissions.CourtOrderRead])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetCourtOrderQuery(logged.Id)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetCourtOrdersQuery()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetCourtOrderKindsQuery()));
        // Working the register needs its read permission as well as the write one.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => LogAsync());
        var hidden = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new HoldCourtOrderCommand(logged.Id, null, CourtOrders.AdviserReview)));
        Assert.Equal("Court order record not found.", hidden.Message);

        ActWith(new HashSet<string>(Clerk.Except([Permissions.CourtOrderWrite])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => LogAsync());
        ActWith(new HashSet<string>(Clerk.Except([Permissions.CourtOrderConfirm])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ConfirmCourtOrderScopeCommand(logged.Id, Guid.NewGuid())));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ConfirmCourtOrderCloseCommand(logged.Id, CourtOrders.NoRecords, Guid.NewGuid())));

        // By default only the Records role holds them: not the administrator, command staff or a patrol supervisor.
        string[] courtOrder = [Permissions.CourtOrderRead, Permissions.CourtOrderWrite, Permissions.CourtOrderConfirm, Permissions.CourtOrderCarryOut];
        Assert.All(courtOrder, p => Assert.Contains(p, RolePermissions.For(RoleNames.Records)));
        Assert.All(courtOrder, p => Assert.Contains(p, RolePermissions.RestrictedAccess));
        foreach (var role in new[] { RoleNames.Admin, RoleNames.Command, RoleNames.Supervisor, RoleNames.Officer, RoleNames.Investigator, RoleNames.Dispatcher, RoleNames.Analyst })
            Assert.All(courtOrder, p => Assert.DoesNotContain(p, RolePermissions.For(role)));
        Assert.False(ModuleCatalog.Find(ModuleCatalog.CourtOrders)!.Switchable);
    }

    [Fact]
    public async Task Another_agencys_order_is_not_found_and_not_listed()
    {
        var logged = await LogAsync();

        ActAs(UserB, AgencyB);
        Assert.Null(await Send(new GetCourtOrderQuery(logged.Id)));
        Assert.Empty((await Send(new GetCourtOrdersQuery())).Items);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new ProposeCourtOrderCloseCommand(logged.Id, null, CourtOrders.Withdrawn, "Not ours.")));
        Assert.Equal("Court order record not found.", error.Message);
        // The trail calls it what it is, as the HTTP API will (404): not found, not a refused change. And it names the
        // order the attempt was made on: a refused change keeps no criteria, so nothing else would.
        await using (var db = CreateDb())
        {
            var refusal = await db.AuditLogReadModels.IgnoreQueryFilters()
                .SingleAsync(a => a.RequestName != null && a.RequestName.Contains("ProposeCourtOrderClose"));
            Assert.Equal(Modules.Records.Application.Abstractions.Audit.AuditOutcomes.NotFound, refusal.Outcome);
            Assert.Equal(logged.Id, refusal.AggregateId);
        }

        // Each agency numbers its own orders.
        Assert.EndsWith("-000001", (await LogAsync()).Number);
        ActAs(UserA, AgencyA);
        Assert.EndsWith("-000002", (await LogAsync()).Number);
    }

    [Fact]
    public async Task A_scope_names_only_records_the_clerk_can_read_and_soft_deleted_ones_are_in_reach()
    {
        var (arrestId, nameId) = await ArrestAsync();
        var logged = await LogAsync();

        // An id that is no record, and a record of a type the clerk cannot read, answer alike.
        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, Guid.NewGuid(), CourtOrders.Remove)));
        ActWith(new HashSet<string>(Clerk.Except([Permissions.ArrestRead])));
        var unreadable = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, arrestId, CourtOrders.Remove)));
        Assert.Equal(unknown.Message, unreadable.Message);
        ActWith(Clerk);

        // Another agency's clerk cannot put this agency's arrest on an order of their own.
        ActAs(UserB, AgencyB);
        var theirs = await LogAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new AddCourtOrderScopeLineCommand(theirs.Id, null, CourtOrders.ArrestRecord, arrestId, CourtOrders.Remove)));
        ActAs(UserA, AgencyA);

        // An order reaches a soft-deleted record too (D8).
        await using (var db = CreateDb())
        {
            var arrest = await db.Arrests.SingleAsync(a => a.Id == arrestId);
            arrest.SoftDelete(UserA);
            await db.SaveChangesAsync();
        }
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, arrestId, CourtOrders.Remove));
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.NameRecord, nameId, CourtOrders.Remove));

        // Changing a line, or taking it out, needs its record readable too: the same answer as for adding it.
        var arrestLineId = (await GetAsync(logged.Id)).ScopeLines.Single(l => l.RecordType == CourtOrders.ArrestRecord).Id;
        ActWith(new HashSet<string>(Clerk.Except([Permissions.ArrestRead])));
        var changed = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new ChangeCourtOrderScopeLineCommand(logged.Id, null, arrestLineId, CourtOrders.Retain, null, "Paragraph 6.", RetainClosed: true)));
        Assert.Equal(unknown.Message, changed.Message);
        var removed = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new RemoveCourtOrderScopeLineCommand(logged.Id, null, arrestLineId)));
        Assert.Equal(unknown.Message, removed.Message);
        ActWith(Clerk);

        var order = await GetAsync(logged.Id);
        Assert.Equal(2, order.ScopeLines.Count);
        var arrestLine = order.ScopeLines.Single(l => l.RecordType == CourtOrders.ArrestRecord);
        Assert.NotNull(arrestLine.RecordNumber);
        Assert.Equal([CourtOrders.Remove, CourtOrders.Retain], arrestLine.AllowedDispositions);

        // A person named on a line must be a name record the clerk can read.
        var incidentId = await CreateIncidentAsync();
        await PutOnReportAsync(incidentId, nameId);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.IncidentRecord, incidentId, CourtOrders.Obliterate,
                Guid.NewGuid(), "It is also a victim's report.")));
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.IncidentRecord, incidentId, CourtOrders.Obliterate,
            nameId, "It is also a victim's report."));

        // A case is in reach too; it has no number of its own.
        Guid caseId;
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            var opened = Modules.Records.Domain.Factories.CaseFactory.Open(incident, UserA, DateTime.UtcNow);
            db.Cases.Add(opened);
            await db.SaveChangesAsync();
            caseId = opened.Id;
        }
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.CaseRecord, caseId, CourtOrders.Obliterate,
            nameId, "The case covers a second suspect."));
        Assert.Null((await GetAsync(logged.Id)).ScopeLines.Single(l => l.RecordType == CourtOrders.CaseRecord).RecordNumber);

        // D21: the trail shows that the order was worked, never which arrest, incident or person it reaches.
        await using var read = CreateDb();
        var rows = await read.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.RecordType == "CourtOrder" || (a.RequestName != null && a.RequestName.Contains("CourtOrder")))
            .Select(a => new { a.Message, a.Payload, a.AggregateId, a.RecordNumber }).ToListAsync();
        Assert.Contains(rows, r => r.Message.Contains("record added to scope"));
        var trail = System.Text.Json.JsonSerializer.Serialize(rows);
        Assert.DoesNotContain(arrestId.ToString(), trail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(incidentId.ToString(), trail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(nameId.ToString(), trail, StringComparison.OrdinalIgnoreCase);
        var events = System.Text.Json.JsonSerializer.Serialize(await read.OutboxMessages.IgnoreQueryFilters()
            .Where(o => o.Type.Contains("CourtOrder")).Select(o => o.Content).ToListAsync());
        Assert.DoesNotContain(arrestId.ToString(), events, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(nameId.ToString(), events, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Each_request_asks_for_its_own_permission()
    {
        // The roles baseline cannot tell the four apart (only Records holds any of them), so this pins each request's.
        var expected = new Dictionary<Type, string>
        {
            [typeof(GetCourtOrdersQuery)] = Permissions.CourtOrderRead,
            [typeof(GetCourtOrderQuery)] = Permissions.CourtOrderRead,
            [typeof(GetCourtOrderKindsQuery)] = Permissions.CourtOrderRead,
            [typeof(SearchCourtOrdersByRecordQuery)] = Permissions.CourtOrderRead,
            [typeof(LogCourtOrderCommand)] = Permissions.CourtOrderWrite,
            [typeof(UpdateCourtOrderCommand)] = Permissions.CourtOrderWrite,
            [typeof(RecordCourtOrderReceiptCommand)] = Permissions.CourtOrderWrite,
            [typeof(SetCourtOrderDueDateCommand)] = Permissions.CourtOrderWrite,
            [typeof(AddCourtOrderMatterCommand)] = Permissions.CourtOrderWrite,
            [typeof(RemoveCourtOrderMatterCommand)] = Permissions.CourtOrderWrite,
            [typeof(AddCourtOrderScopeLineCommand)] = Permissions.CourtOrderWrite,
            [typeof(ChangeCourtOrderScopeLineCommand)] = Permissions.CourtOrderWrite,
            [typeof(RemoveCourtOrderScopeLineCommand)] = Permissions.CourtOrderWrite,
            [typeof(GetCourtOrderLineRowsQuery)] = Permissions.CourtOrderRead,
            [typeof(DecideCourtOrderLineRowsCommand)] = Permissions.CourtOrderWrite,
            [typeof(GetCourtOrderNameFieldsQuery)] = Permissions.RestrictedSealed,
            [typeof(DecideCourtOrderNameFieldsCommand)] = Permissions.CourtOrderWrite,
            [typeof(SetCourtOrderRetainedLineTermsCommand)] = Permissions.CourtOrderWrite,
            [typeof(SetCourtOrderRetainedLineReviewCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(EndCourtOrderRetainedLineCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(CancelCourtOrderRetainedLineEndCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(ConfirmCourtOrderRetainedLineEndCommand)] = Permissions.CourtOrderConfirm,
            [typeof(GetCourtOrderRetainedLinesQuery)] = Permissions.RestrictedSealed,
            [typeof(GetCourtOrderCandidatesQuery)] = Permissions.CourtOrderWrite,
            [typeof(SetAsideCourtOrderCandidatesCommand)] = Permissions.CourtOrderWrite,
            [typeof(RemoveCourtOrderSetAsideCommand)] = Permissions.CourtOrderWrite,
            [typeof(DeclareCourtOrderScopeCompleteCommand)] = Permissions.CourtOrderWrite,
            [typeof(ReopenCourtOrderScopeCommand)] = Permissions.CourtOrderWrite,
            [typeof(HoldCourtOrderCommand)] = Permissions.CourtOrderWrite,
            [typeof(ReleaseCourtOrderHoldCommand)] = Permissions.CourtOrderWrite,
            [typeof(ProposeCourtOrderCloseCommand)] = Permissions.CourtOrderWrite,
            [typeof(CancelCourtOrderCloseCommand)] = Permissions.CourtOrderWrite,
            [typeof(ConfirmCourtOrderScopeCommand)] = Permissions.CourtOrderConfirm,
            [typeof(ConfirmCourtOrderCloseCommand)] = Permissions.CourtOrderConfirm,
            [typeof(GetCourtOrderClosesWithQuery)] = Permissions.RestrictedSealed,
            [typeof(GetCourtOrderCopiesThatLeftQuery)] = Permissions.CourtOrderCarryOut,
            [typeof(EnterCourtOrderDetailsCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(PrintCourtOrderReturnPackageCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(CarryOutCourtOrderCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(PrintCourtOrderCertificateCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(PrintCourtOrderLetterCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(RecordCourtOrderLetterCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(VerifyCourtOrderCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(AnswerCourtOrderCheckCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(AnswerCourtOrderEvidenceCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(LiftCourtOrderCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(CancelCourtOrderLiftCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(ConfirmCourtOrderLiftCommand)] = Permissions.CourtOrderConfirm,
            [typeof(GetCourtOrderTextReviewQuery)] = Permissions.CourtOrderCarryOut,
            [typeof(RedactCourtOrderTextCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(ConfirmCourtOrderTextCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(DeleteCourtOrderTextRequestCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(KeepCourtOrderFileCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(DeleteCourtOrderFileCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(LeaveCourtOrderTextCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(SealCourtOrderTextRecordCommand)] = Permissions.CourtOrderCarryOut, // and court-order.write, which its handler asks for
            [typeof(SetCourtOrderInspectionCommand)] = Permissions.CourtOrderWrite,
            [typeof(OpenCourtOrderInspectionCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(CloseCourtOrderInspectionCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(PrintSealedRecordForInspectionCommand)] = Permissions.RestrictedSealed, // and records.print, which its handler asks for
            [typeof(GetInspectionCopyReviewQuery)] = Permissions.RestrictedSealed,
            [typeof(DecideInspectionCopyTextCommand)] = Permissions.CourtOrderCarryOut,
            [typeof(NameInspectionLinePersonCommand)] = Permissions.CourtOrderCarryOut,
        };
        var actual = typeof(GetCourtOrderQuery).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(GetCourtOrderQuery).Namespace
                && t.GetInterfaces().Any(i => i == typeof(MediatR.IRequest) || (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(MediatR.IRequest<>))))
            .ToDictionary(t => t, t => string.Join(",", t.GetCustomAttributes(typeof(RequiresPermissionAttribute), false)
                .Cast<RequiresPermissionAttribute>().Select(a => a.Permission)));
        Assert.Equal(
            expected.OrderBy(e => e.Key.Name).Select(e => $"{e.Key.Name}: {e.Value}"),
            actual.OrderBy(e => e.Key.Name).Select(e => $"{e.Key.Name}: {e.Value}"));
    }

    [Fact]
    public async Task A_write_or_a_confirmation_alone_does_not_do_the_others_work()
    {
        var (arrestId, _) = await ArrestAsync();
        var logged = await LogAsync();
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, arrestId, CourtOrders.Remove));

        // Someone who may only confirm cannot work the order.
        ActWith(new HashSet<string>(Clerk.Except([Permissions.CourtOrderWrite])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ReopenCourtOrderScopeCommand(logged.Id, null)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new HoldCourtOrderCommand(logged.Id, null, CourtOrders.AdviserReview)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ReleaseCourtOrderHoldCommand(logged.Id, null)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ProposeCourtOrderCloseCommand(logged.Id, null, CourtOrders.Withdrawn, "Denied.")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new CancelCourtOrderCloseCommand(logged.Id, null)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetCourtOrderDueDateCommand(logged.Id, null, Today.AddDays(5), null)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new RemoveCourtOrderMatterCommand(logged.Id, null, Guid.NewGuid())));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, arrestId, CourtOrders.Remove)));

        // And someone who works the order cannot confirm it.
        ActWith(new HashSet<string>(Clerk.Except([Permissions.CourtOrderConfirm])));
        await DecideTheRestAsync(logged.Id);
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));
        var scoped = await GetAsync(logged.Id);
        ActAs(Supervisor, AgencyA);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ConfirmCourtOrderScopeCommand(logged.Id, Guid.Parse(scoped.ScopeVersion))));
        ActAs(UserA, AgencyA);
        ActWith(Clerk);
    }

    private async Task PutOnReportAsync(Guid incidentId, Guid nameId) =>
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));

    [Fact]
    public async Task A_case_a_name_and_an_incident_are_in_reach_only_with_their_own_read()
    {
        var incidentId = await CreateIncidentAsync();
        var caseId = await Send(new Modules.Records.Application.Cases.Commands.OpenCase.OpenCaseCommand(incidentId));
        var nameId = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        await PutOnReportAsync(incidentId, nameId);
        var logged = await LogAsync();

        async Task Refused(string permission, string recordType, Guid recordId, Guid? person = null)
        {
            ActWith(new HashSet<string>(Clerk.Except([permission])));
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new AddCourtOrderScopeLineCommand(
                logged.Id, null, recordType, recordId, person is null ? CourtOrders.Remove : CourtOrders.Obliterate, person, person is null ? null : "Shared report.")));
            Assert.Equal("Record not found.", refused.Message);
            ActWith(Clerk);
        }

        await Refused(Permissions.CaseRead, CourtOrders.CaseRecord, caseId);
        await Refused(Permissions.IncidentRead, CourtOrders.IncidentRecord, incidentId);
        await Refused(Permissions.NameRead, CourtOrders.NameRecord, nameId);
        // The person a line names is a name record too.
        await Refused(Permissions.NameRead, CourtOrders.IncidentRecord, incidentId, nameId);

        // Another agency's clerk reaches neither the case nor the incident.
        ActAs(UserB, AgencyB);
        var theirs = await LogAsync();
        foreach (var (type, id) in new[] { (CourtOrders.CaseRecord, caseId), (CourtOrders.IncidentRecord, incidentId) })
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Send(new AddCourtOrderScopeLineCommand(theirs.Id, null, type, id, CourtOrders.Remove)));
        ActAs(UserA, AgencyA);

        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.CaseRecord, caseId, CourtOrders.Remove));
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.IncidentRecord, incidentId, CourtOrders.Obliterate, nameId, "Shared report."));
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.NameRecord, nameId, CourtOrders.Remove));
        var all = await GetAsync(logged.Id);
        Assert.All(all.ScopeLines, l => Assert.True(l.Readable));
        var caseLine = all.ScopeLines.Single(l => l.RecordType == CourtOrders.CaseRecord).Id;
        var nameLine = all.ScopeLines.Single(l => l.RecordType == CourtOrders.NameRecord).Id;
        var incidentLine = all.ScopeLines.Single(l => l.RecordType == CourtOrders.IncidentRecord).Id;
        await DecideTheRestAsync(logged.Id);
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));

        // The order page and the confirmation hold the same line: hidden from a reader without the type's read, who
        // cannot confirm the scope either.
        ActAs(Supervisor, AgencyA);
        foreach (var (permission, hiddenLines) in new[]
        {
            (Permissions.CaseRead, new[] { caseLine }),
            (Permissions.NameRead, new[] { nameLine, incidentLine }), // the incident's line names a person
            (Permissions.IncidentRead, new[] { incidentLine, caseLine }), // a case is read through its incident
        })
        {
            ActWith(new HashSet<string>(Clerk.Except([permission])));
            var seen = await GetAsync(logged.Id);
            Assert.Equal(hiddenLines.Order(), seen.ScopeLines.Where(l => !l.Readable).Select(l => l.Id).Order());
            Assert.False(seen.CanBeConfirmedByCaller);
            var refused = await Assert.ThrowsAsync<DomainException>(() =>
                Send(new ConfirmCourtOrderScopeCommand(logged.Id, Guid.Parse(seen.ScopeVersion))));
            Assert.Equal("court-order.scope.unreadable", refused.Code);
        }
        ActWith(Clerk);
        ActAs(UserA, AgencyA);
    }

    [Fact]
    public async Task The_registers_read_does_not_open_the_records_an_order_names()
    {
        var (arrestId, nameId) = await ArrestAsync();
        var incidentId = await CreateIncidentAsync();
        await PutOnReportAsync(incidentId, nameId);
        var logged = await LogAsync();
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, arrestId, CourtOrders.Retain, null, "Paragraph 6 names the co-defendant.", false));
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.IncidentRecord, incidentId, CourtOrders.Obliterate, nameId, "Shared report."));
        await DecideTheRestAsync(logged.Id);
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));
        var asClerk = await GetAsync(logged.Id);
        var arrestLineId = asClerk.ScopeLines.Single(l => l.RecordType == CourtOrders.ArrestRecord).Id;
        var incidentLineId = asClerk.ScopeLines.Single(l => l.RecordType == CourtOrders.IncidentRecord).Id;

        // A second person who cannot read arrests sees that a line is there, and nothing of it: not even its type or
        // what is to happen to the record (D8: counted, never shown).
        ActAs(Supervisor, AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.ArrestRead])));
        var order = await GetAsync(logged.Id);
        Assert.Equal(2, order.ScopeLines.Count);
        var hidden = Assert.Single(order.ScopeLines, l => !l.Readable);
        Assert.Equal(arrestLineId, hidden.Id);
        Assert.Null(hidden.RecordType);
        Assert.Null(hidden.RecordId);
        Assert.Null(hidden.RecordNumber);
        Assert.Null(hidden.Disposition);
        Assert.Null(hidden.RetainClosed);
        Assert.Null(hidden.Note);
        Assert.Empty(hidden.AllowedDispositions);
        Assert.True(order.ScopeLines.Single(l => l.Id == incidentLineId).Readable);
        IdentifierLeakAssert.NotInJson(System.Text.Json.JsonSerializer.Serialize(hidden), [arrestId.ToString(), "Paragraph 6", CourtOrders.ArrestRecord]);
        IdentifierLeakAssert.NotInJson(System.Text.Json.JsonSerializer.Serialize(order.ScopeLines), [arrestId.ToString(), "Paragraph 6"]);

        // An approval names what it approves: they cannot confirm a scope they cannot read.
        Assert.False(order.CanBeConfirmedByCaller);
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new ConfirmCourtOrderScopeCommand(logged.Id, Guid.Parse(order.ScopeVersion))));
        Assert.Equal("court-order.scope.unreadable", refused.Code);

        // Without the name index's read, a line that names a person is hidden whole, and what the page hides the
        // caller can neither change nor take out, though they can read the incident itself.
        ActWith(new HashSet<string>(Clerk.Except([Permissions.NameRead])));
        var noNames = await GetAsync(logged.Id);
        var incidentLine = Assert.Single(noNames.ScopeLines, l => !l.Readable);
        Assert.Equal(incidentLineId, incidentLine.Id);
        Assert.Null(incidentLine.PersonNameId);
        Assert.False(noNames.CanBeConfirmedByCaller);
        var untouchable = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new ChangeCourtOrderScopeLineCommand(logged.Id, null, incidentLineId, CourtOrders.Remove, null, "Adviser's instruction.", null)));
        Assert.Equal("Record not found.", untouchable.Message);
        untouchable = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new RemoveCourtOrderScopeLineCommand(logged.Id, null, incidentLineId)));
        Assert.Equal("Record not found.", untouchable.Message);
        Assert.Equal(CourtOrders.Scoped, (await GetAsync(logged.Id)).Status);

        // Nor may someone who cannot open a record in the scope confirm the order's withdrawal, which would end it
        // with nothing done to that record.
        ActAs(UserA, AgencyA);
        ActWith(Clerk);
        await Send(new ProposeCourtOrderCloseCommand(logged.Id, null, CourtOrders.Withdrawn, "Reversed on appeal."));
        ActAs(Supervisor, AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.ArrestRead])));
        var proposed = await GetAsync(logged.Id);
        Assert.False(proposed.CloseCanBeConfirmedByCaller);
        var unreadableClose = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ConfirmCourtOrderCloseCommand(logged.Id, CourtOrders.Withdrawn, Guid.Parse(proposed.Version))));
        Assert.Equal("court-order.scope.unreadable", unreadableClose.Code);
        ActAs(UserA, AgencyA);
        ActWith(Clerk);
        await Send(new CancelCourtOrderCloseCommand(logged.Id, null));
        ActAs(Supervisor, AgencyA);

        ActWith(Clerk);
        var full = await GetAsync(logged.Id);
        Assert.All(full.ScopeLines, l => Assert.True(l.Readable));
        Assert.True(full.CanBeConfirmedByCaller);
        await Send(new ConfirmCourtOrderScopeCommand(logged.Id, Guid.Parse(full.ScopeVersion)));
        ActAs(UserA, AgencyA);
    }

    [Fact]
    public async Task A_juvenile_report_is_in_reach_only_of_a_clerk_who_may_see_juvenile_records()
    {
        // 1.3: a report with a juvenile suspect is seen by a holder of restricted.juvenile or by someone who took part.
        var incidentId = await CreateIncidentAsync();
        var nameId = await CreateNameAsync("Young", "Sam", DateTime.UtcNow.Date.AddYears(-14).AddDays(-10));
        var roleId = await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect");
        await Send(new Modules.Records.Application.Involvements.Commands.LinkNameInvolvement.LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, incidentId, nameId, roleId));
        var logged = await LogAsync(CourtOrderKinds.TexasJuvenileSealing);
        // The suspect is not matched to the order's person, so sealing the report takes the adviser's instruction.
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.IncidentRecord, incidentId, CourtOrders.Seal, Instruction: "Adviser: seal it."));
        await DecideTheRestAsync(logged.Id);
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));

        // A clerk who took no part and does not hold restricted.juvenile: the record is not found, the line is hidden.
        ActAs(Supervisor, AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedJuvenile])));
        var other = await LogAsync(CourtOrderKinds.TexasJuvenileSealing);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new AddCourtOrderScopeLineCommand(other.Id, null, CourtOrders.IncidentRecord, incidentId, CourtOrders.Seal)));
        Assert.Equal("Record not found.", refused.Message);
        var order = await GetAsync(logged.Id);
        var line = Assert.Single(order.ScopeLines);
        Assert.False(line.Readable);
        Assert.Null(line.RecordType);
        Assert.False(order.CanBeConfirmedByCaller);

        // A record they may not see is not a record that is gone: its line is not theirs to take out or change, so a
        // juvenile's report cannot drop out of a sealing order at the hands of the one clerk who cannot see it.
        foreach (var act in new Func<Task>[]
        {
            () => Send(new RemoveCourtOrderScopeLineCommand(logged.Id, null, line.Id)),
            () => Send(new ChangeCourtOrderScopeLineCommand(logged.Id, null, line.Id, CourtOrders.Exempt, null, "Not covered.", null)),
        })
        {
            var kept = await Assert.ThrowsAsync<InvalidOperationException>(act);
            Assert.Equal("Record not found.", kept.Message);
        }
        Assert.Single((await GetAsync(logged.Id)).ScopeLines);

        ActWith(Clerk);
        Assert.True(Assert.Single((await GetAsync(logged.Id)).ScopeLines).Readable);
        ActAs(UserA, AgencyA);
    }

    [Fact]
    public async Task A_line_whose_record_is_gone_can_still_be_taken_out()
    {
        var nameId = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        var logged = await LogAsync();
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.NameRecord, nameId, CourtOrders.Remove));
        var lineId = Assert.Single((await GetAsync(logged.Id)).ScopeLines).Id;

        // As another order's carry-out will leave it: no row at all.
        await using (var db = CreateDb())
            await db.Names.IgnoreQueryFilters().Where(n => n.Id == nameId).ExecuteDeleteAsync();

        var gone = Assert.Single((await GetAsync(logged.Id)).ScopeLines);
        Assert.False(gone.Readable);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new ChangeCourtOrderScopeLineCommand(logged.Id, null, lineId, CourtOrders.Remove, null, null, null)));
        // Only for someone who holds the record type's read: otherwise the answer would say whether the record exists.
        ActWith(new HashSet<string>(Clerk.Except([Permissions.NameRead])));
        var noRead = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RemoveCourtOrderScopeLineCommand(logged.Id, null, lineId)));
        Assert.Equal("Record not found.", noRead.Message);
        ActWith(Clerk);
        await Send(new RemoveCourtOrderScopeLineCommand(logged.Id, null, lineId));
        Assert.Empty((await GetAsync(logged.Id)).ScopeLines);
    }

    [Fact]
    public async Task A_hold_or_a_reopening_does_not_let_the_same_person_confirm_and_a_changed_order_is_confirmed_again()
    {
        var (arrestId, _) = await ArrestAsync();
        var logged = await LogAsync();
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, arrestId, CourtOrders.Remove));
        await DecideTheRestAsync(logged.Id);
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));

        await Send(new HoldCourtOrderCommand(logged.Id, null, CourtOrders.AdviserReview));
        await Send(new ReleaseCourtOrderHoldCommand(logged.Id, null));
        var version = Guid.Parse((await GetAsync(logged.Id)).ScopeVersion);
        var own = await Assert.ThrowsAsync<DomainException>(() => Send(new ConfirmCourtOrderScopeCommand(logged.Id, version)));
        Assert.Equal("court-order.second-person", own.Code);
        await Send(new ReopenCourtOrderScopeCommand(logged.Id, null));
        await DecideTheRestAsync(logged.Id);
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));
        version = Guid.Parse((await GetAsync(logged.Id)).ScopeVersion);
        own = await Assert.ThrowsAsync<DomainException>(() => Send(new ConfirmCourtOrderScopeCommand(logged.Id, version)));
        Assert.Equal("court-order.second-person", own.Code);

        // The supervisor declares; the clerk then makes the order another person's and tries to confirm. Nobody has
        // judged the scope against the order as it now reads, so the correction opened it again.
        ActAs(Supervisor, AgencyA);
        await Send(new ReopenCourtOrderScopeCommand(logged.Id, null));
        await DecideTheRestAsync(logged.Id);
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));
        var read = await GetAsync(logged.Id);
        ActAs(UserA, AgencyA);
        Assert.True((await GetAsync(logged.Id)).CanBeConfirmedByCaller);
        // The person written as the order writes them (a middle initial): what the order says changed, the person did not.
        await Send(new UpdateCourtOrderCommand(
            logged.Id, null, Court, CauseNumber, "Example", null, null, "Marlowe J. Quillfeather", new DateOnly(1990, 4, 12), null, false, null));
        var alone = await Assert.ThrowsAsync<DomainException>(() => Send(new ConfirmCourtOrderScopeCommand(logged.Id, Guid.Parse(read.ScopeVersion))));
        Assert.Equal("court-order.status", alone.Code);
        var opened = await GetAsync(logged.Id);
        Assert.Equal(CourtOrders.Received, opened.Status);
        Assert.Null(opened.Scoped);
        Assert.Single(opened.ScopeLines);

        // Declared against the corrected order by one person and confirmed by another.
        await DecideTheRestAsync(logged.Id);
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));
        ActAs(Supervisor, AgencyA);
        await Send(new ConfirmCourtOrderScopeCommand(logged.Id, Guid.Parse((await GetAsync(logged.Id)).ScopeVersion)));

        // After the confirmation the same kind of correction opens it again; the day it became final does not.
        ActAs(UserA, AgencyA);
        await Send(new UpdateCourtOrderCommand(
            logged.Id, null, Court, CauseNumber, "Example", null, Today, "Marlowe J. Quillfeather", new DateOnly(1990, 4, 12), null, false, null));
        Assert.Equal(CourtOrders.Confirmed, (await GetAsync(logged.Id)).Status);
        await Send(new UpdateCourtOrderCommand(
            logged.Id, null, Court, CauseNumber, "Example", null, Today, SubjectName, new DateOnly(1990, 4, 12), null, false, null));
        var back = await GetAsync(logged.Id);
        Assert.Equal(CourtOrders.Received, back.Status);
        Assert.Null(back.Confirmed);
    }

    [Fact]
    public async Task The_two_person_rule_is_switched_off_only_by_an_administrator_who_may_confirm_in_the_register()
    {
        var setting = ConfigurationKeys.CourtOrderConfirmation;
        var admin = RolePermissions.For(RoleNames.Admin);
        Assert.Contains(Permissions.AdminConfig, admin);
        Assert.DoesNotContain(Permissions.CourtOrderConfirm, admin);

        // The administrator is kept out of the register, so cannot lift its two-person rule: not by setting it, and
        // not by a reset or a delete of a stored value either.
        ActWith(admin);
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new SetAgencyConfigurationCommand(setting, CourtOrders.SameUserMayConfirm)));
        Assert.Contains(Permissions.CourtOrderConfirm, refused.Message);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ResetAgencySettingCommand(setting)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new DeleteAgencyConfigurationCommand(setting)));

        // Nor can the people the rule binds: a records clerk holds the register's permissions and not admin.config.
        var records = RolePermissions.For(RoleNames.Records);
        Assert.Contains(Permissions.CourtOrderConfirm, records);
        Assert.DoesNotContain(Permissions.AdminConfig, records);
        ActWith(records);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new SetAgencyConfigurationCommand(setting, CourtOrders.SameUserMayConfirm)));

        // The other three register permissions do not stand in for the one the rule is about.
        ActWith(new HashSet<string>([.. admin, Permissions.CourtOrderRead, Permissions.CourtOrderWrite, Permissions.CourtOrderCarryOut]));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new SetAgencyConfigurationCommand(setting, CourtOrders.SameUserMayConfirm)));

        // Nothing was stored by the refusals: the rule still holds.
        ActWith(Clerk);
        var (arrestId, _) = await ArrestAsync();
        var logged = await LogAsync();
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, arrestId, CourtOrders.Remove));
        await DecideTheRestAsync(logged.Id);
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));
        Assert.False((await GetAsync(logged.Id)).CanBeConfirmedByCaller);

        // Someone who holds both changes it, and puts the rule back by a reset or a delete.
        ActWith(new HashSet<string>([.. admin, Permissions.CourtOrderConfirm]));
        await Send(new SetAgencyConfigurationCommand(setting, CourtOrders.SameUserMayConfirm));
        ActWith(Clerk);
        Assert.True((await GetAsync(logged.Id)).CanBeConfirmedByCaller);
        ActWith(admin);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ResetAgencySettingCommand(setting)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new DeleteAgencyConfigurationCommand(setting)));
        ActWith(new HashSet<string>([.. admin, Permissions.CourtOrderConfirm]));
        await Send(new ResetAgencySettingCommand(setting));
        ActWith(Clerk);
        Assert.False((await GetAsync(logged.Id)).CanBeConfirmedByCaller);

        ActWith(new HashSet<string>([.. admin, Permissions.CourtOrderConfirm]));
        await Send(new SetAgencyConfigurationCommand(setting, CourtOrders.SameUserMayConfirm));
        ActWith(Clerk);
        Assert.True((await GetAsync(logged.Id)).CanBeConfirmedByCaller);
        ActWith(new HashSet<string>([.. admin, Permissions.CourtOrderConfirm]));
        await Send(new DeleteAgencyConfigurationCommand(setting));
        ActWith(Clerk);
        Assert.False((await GetAsync(logged.Id)).CanBeConfirmedByCaller);
    }

    [Fact]
    public async Task A_records_unit_of_one_may_confirm_its_own_close_once_the_agency_says_so()
    {
        var logged = await LogAsync();
        await Send(new ProposeCourtOrderCloseCommand(logged.Id, null, CourtOrders.NoRecords, "Searched by name and date of birth."));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CourtOrderConfirmation, CourtOrders.SameUserMayConfirm));
        var proposed = await GetAsync(logged.Id);
        Assert.True(proposed.CloseCanBeConfirmedByCaller);
        await Send(new ConfirmCourtOrderCloseCommand(logged.Id, CourtOrders.NoRecords, Guid.Parse(proposed.Version)));
        Assert.Equal(CourtOrders.NoRecords, (await GetAsync(logged.Id)).Status);
    }

    [Fact]
    public async Task A_scope_is_confirmed_by_a_second_person_at_the_version_they_read()
    {
        var (arrestId, _) = await ArrestAsync();
        var logged = await LogAsync();
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, arrestId, CourtOrders.Remove));
        await DecideTheRestAsync(logged.Id);
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));

        var scoped = await GetAsync(logged.Id);
        Assert.Equal(CourtOrders.Scoped, scoped.Status);
        Assert.False(scoped.CanBeConfirmedByCaller);
        var own = await Assert.ThrowsAsync<DomainException>(() => Send(new ConfirmCourtOrderScopeCommand(logged.Id, Guid.Parse(scoped.ScopeVersion))));
        Assert.Equal("court-order.second-person", own.Code);

        ActAs(Supervisor, AgencyA);
        Assert.True((await GetAsync(logged.Id)).CanBeConfirmedByCaller);
        var stale = await Assert.ThrowsAsync<DomainException>(() => Send(new ConfirmCourtOrderScopeCommand(logged.Id, Guid.NewGuid())));
        Assert.Equal("court-order.scope.stale", stale.Code);
        await Send(new ConfirmCourtOrderScopeCommand(logged.Id, Guid.Parse(scoped.ScopeVersion)));

        var confirmed = await GetAsync(logged.Id);
        Assert.Equal(CourtOrders.Confirmed, confirmed.Status);
        Assert.Equal(Supervisor, confirmed.Confirmed!.ByUserId);

        // A stale save is refused, and changing the scope voids the confirmation.
        await Assert.ThrowsAsync<RecordVersionConflictException>(() =>
            Send(new HoldCourtOrderCommand(logged.Id, Guid.NewGuid(), CourtOrders.AdviserReview)));
        var line = Assert.Single(confirmed.ScopeLines);
        await Send(new ChangeCourtOrderScopeLineCommand(logged.Id, Guid.Parse(confirmed.Version), line.Id, CourtOrders.Retain, null,
            "Paragraph 6: retained for the co-defendant's trial.", RetainClosed: false));
        var reopened = await GetAsync(logged.Id);
        Assert.Equal(CourtOrders.Received, reopened.Status);
        Assert.Null(reopened.Confirmed);
        Assert.NotEqual(scoped.ScopeVersion, reopened.ScopeVersion);
        ActAs(UserA, AgencyA);
    }

    [Fact]
    public async Task A_records_unit_of_one_may_confirm_its_own_scope_once_the_agency_says_so()
    {
        var (arrestId, _) = await ArrestAsync();
        var logged = await LogAsync();
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, arrestId, CourtOrders.Remove));
        await DecideTheRestAsync(logged.Id);
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CourtOrderConfirmation, CourtOrders.SameUserMayConfirm));
        var scoped = await GetAsync(logged.Id);
        Assert.True(scoped.CanBeConfirmedByCaller);
        await Send(new ConfirmCourtOrderScopeCommand(logged.Id, Guid.Parse(scoped.ScopeVersion)));
        Assert.Equal(CourtOrders.Confirmed, (await GetAsync(logged.Id)).Status);
    }

    [Fact]
    public async Task One_person_cannot_make_an_order_disappear_as_no_records()
    {
        var logged = await LogAsync();

        await Send(new ProposeCourtOrderCloseCommand(logged.Id, null, CourtOrders.NoRecords, "Searched by name, date of birth and arrest date."));
        var proposed = await GetAsync(logged.Id);
        Assert.Equal(CourtOrders.Received, proposed.Status);
        Assert.Equal(CourtOrders.NoRecords, proposed.ProposedOutcome);
        Assert.False(proposed.CloseCanBeConfirmedByCaller);
        var read = Guid.Parse(proposed.Version);
        var own = await Assert.ThrowsAsync<DomainException>(() => Send(new ConfirmCourtOrderCloseCommand(logged.Id, CourtOrders.NoRecords, read)));
        Assert.Equal("court-order.second-person", own.Code);
        Assert.Single((await Send(new GetCourtOrdersQuery())).Items); // still in the queue

        ActAs(Supervisor, AgencyA);
        // The confirmer names the outcome they were shown.
        var other = await Assert.ThrowsAsync<DomainException>(() => Send(new ConfirmCourtOrderCloseCommand(logged.Id, CourtOrders.Withdrawn, read)));
        Assert.Equal("court-order.scope.stale", other.Code);

        // And the page that showed it: a proposal taken back and made again, with another reason, is not the one they read.
        ActAs(UserA, AgencyA);
        await Send(new CancelCourtOrderCloseCommand(logged.Id, null));
        await Send(new ProposeCourtOrderCloseCommand(logged.Id, null, CourtOrders.NoRecords, "Did not look."));
        ActAs(Supervisor, AgencyA);
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new ConfirmCourtOrderCloseCommand(logged.Id, CourtOrders.NoRecords, read)));
        Assert.Equal(CourtOrders.Received, (await GetAsync(logged.Id)).Status);
        var validation = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new ConfirmCourtOrderCloseCommand(logged.Id, CourtOrders.NoRecords, Guid.Empty)));
        Assert.Contains(validation.Errors, e => e.PropertyName == nameof(ConfirmCourtOrderCloseCommand.Version));
        await Send(new ConfirmCourtOrderCloseCommand(logged.Id, CourtOrders.NoRecords, Guid.Parse((await GetAsync(logged.Id)).Version)));

        var closed = await GetAsync(logged.Id);
        Assert.Equal(CourtOrders.NoRecords, closed.Status);
        Assert.Equal(Supervisor, closed.Closed!.ByUserId);
        Assert.Null(closed.DaysLeft);
        // It waits for somebody to end it, so that the register forgets the person (D28).
        Assert.Single((await Send(new GetCourtOrdersQuery())).Items);
        await Send(new VerifyCourtOrderCommand(logged.Id, Guid.Parse(closed.Version)));
        Assert.Empty((await Send(new GetCourtOrdersQuery())).Items);
        Assert.Single((await Send(new GetCourtOrdersQuery(Statuses: [CourtOrders.NoRecords]))).Items);
        ActAs(UserA, AgencyA);
    }

    [Fact]
    public async Task A_petition_notice_waits_for_its_order_and_a_denied_one_is_withdrawn()
    {
        var notice = await LogAsync(noticeOnly: true);
        Assert.Equal(CourtOrders.Noticed, notice.Status);
        Assert.Null(notice.DueOn);

        await Send(new RecordCourtOrderReceiptCommand(notice.Id, null, Today.AddDays(-1), CourtOrders.FromCourt, CourtOrders.CertifiedMail));
        var received = await GetAsync(notice.Id);
        Assert.Equal(CourtOrders.Received, received.Status);
        Assert.Equal(Today.AddDays(-1).AddDays(ConfigurationKeys.DefaultCourtOrderTargetDays), received.DueOn);

        var denied = await LogAsync(noticeOnly: true);
        await Send(new ProposeCourtOrderCloseCommand(denied.Id, null, CourtOrders.Withdrawn, "Petition denied at the hearing."));
        Assert.Equal(CourtOrders.Withdrawn, (await GetAsync(denied.Id)).Status);
    }

    [Fact]
    public async Task A_nondisclosure_from_the_state_repository_is_due_by_law_and_only_moves_earlier()
    {
        var receivedOn = new DateOnly(2026, 11, 16);
        var logged = await Send(new LogCourtOrderCommand(
            CourtOrderKinds.TexasNondisclosure, null, null, null, null, null, SubjectName, null,
            ReceivedOn: receivedOn, ReceivedFrom: CourtOrders.FromStateRepository, ReceivedBy: CourtOrders.ElectronicTransmission));

        Assert.Equal(new DateOnly(2026, 12, 28), logged.DueOn);
        Assert.Equal("Government Code sec. 411.075(d)", logged.DueBasis);
        var listed = (await Send(new GetCourtOrdersQuery())).Items.Single(i => i.KindCode == CourtOrderKinds.TexasNondisclosure);
        Assert.True(listed.DueIsStatutory);

        // The agency's target does not move a statutory date; the clerk can only bring it forward.
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CourtOrderTargetDays, "90"));
        await Send(new RecordCourtOrderReceiptCommand(logged.Id, null, receivedOn, CourtOrders.FromStateRepository, CourtOrders.SecureEmail));
        Assert.Equal(new DateOnly(2026, 12, 28), (await GetAsync(logged.Id)).DueOn);
        var later = await Assert.ThrowsAsync<DomainException>(() => Send(new SetCourtOrderDueDateCommand(logged.Id, null, new DateOnly(2027, 1, 4), "More time.")));
        Assert.Equal("court-order.date", later.Code);
        await Send(new SetCourtOrderDueDateCommand(logged.Id, null, new DateOnly(2026, 12, 18), null));
        var order = await GetAsync(logged.Id);
        Assert.Equal(new DateOnly(2026, 12, 18), order.DueOn);
        Assert.Equal(new DateOnly(2026, 12, 28), order.StatutoryDueOn);
    }

    [Fact]
    public async Task A_juvenile_sealings_notice_date_is_shown_until_the_scope_is_declared()
    {
        var (arrestId, _) = await ArrestAsync();
        var receivedOn = Today.AddDays(-3);
        var logged = await LogAsync(CourtOrderKinds.TexasJuvenileSealing, receivedOn);

        // D9: the cannot-identify and no-records answers are due on the 30th day (Family Code 58.259(d), (e)).
        Assert.Equal(receivedOn.AddDays(CourtOrderKinds.TexasJuvenileSealingNoticeDays), (await GetAsync(logged.Id)).NoticeDueOn);
        Assert.NotNull((await Send(new GetCourtOrdersQuery())).Items.Single().NoticeDueOn);

        // Once the scope is declared neither answer is open any more, so the date is no longer shown.
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, arrestId, CourtOrders.Seal));
        await DecideTheRestAsync(logged.Id);
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));
        var scoped = await GetAsync(logged.Id);
        Assert.Equal(CourtOrders.Scoped, scoped.Status);
        Assert.Null(scoped.NoticeDueOn);
        Assert.Null((await Send(new GetCourtOrdersQuery())).Items.Single().NoticeDueOn);
    }

    [Fact]
    public async Task An_agency_outside_Texas_sees_no_Texas_kind_and_no_Texas_statute()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));

        var kinds = await Send(new GetCourtOrderKindsQuery());
        Assert.Equal(5, kinds.Count);
        // The order that lets somebody see sealed records names its inspectors by no Texas statute (1.20 PR 7c).
        var inspectors = Assert.Single(kinds, k => k.Effect == CourtOrders.Inspect).Inspectors!;
        Assert.Equal([CourtOrderKinds.PrivateInspector, CourtOrderKinds.CriminalJusticeInspector], inspectors.Select(i => i.Code));
        Assert.All(inspectors, i => Assert.DoesNotContain("sec.", i.Label));
        Assert.All(kinds, k =>
        {
            Assert.DoesNotContain("TX", k.Code);
            Assert.Null(k.Authority);
            Assert.True(k.NeedsAuthority);
            Assert.False(k.DateIsStatutory);
            Assert.DoesNotContain("Code", k.DateRule);
            Assert.Null(k.ReturnOnlyHelp);
        });

        var refused = await Assert.ThrowsAsync<DomainException>(() => LogAsync(CourtOrderKinds.TexasExpunction));
        Assert.Equal("court-order.kind", refused.Code);
        var missing = await Assert.ThrowsAsync<DomainException>(() => LogAsync(CourtOrderKinds.GenericRemove));
        Assert.Equal("court-order.authority", missing.Code);

        var logged = await LogAsync(CourtOrderKinds.GenericRemove, authority: "22 O.S. sec. 18");
        var order = await GetAsync(logged.Id);
        Assert.Equal("22 O.S. sec. 18", order.Authority);
        Assert.Equal(CourtOrders.AgencyTargetBasis, order.DueBasis);
        Assert.Null(order.ReturnOnlyHelp);
    }

    [Fact]
    public async Task Validation_refuses_what_the_form_must_not_send()
    {
        // A null matter is refused as a mistake in the form, not left to fail in the handler.
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new LogCourtOrderCommand(
            CourtOrderKinds.TexasExpunction, Court, CauseNumber, "Example", null, null, SubjectName, null, null,
            ReceivedOn: Today, ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail, HearingOn: null, Matters: [null!])));

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => LogAsync(kind: ""));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new LogCourtOrderCommand(
            CourtOrderKinds.TexasExpunction, Court, null, null, null, null, SubjectName, null,
            ReceivedOn: Today, ReceivedFrom: "A friend", ReceivedBy: CourtOrders.Fax)));
        // A petition notice carries no receipt.
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new LogCourtOrderCommand(
            CourtOrderKinds.TexasExpunction, Court, null, null, null, null, SubjectName, null, ReceivedFrom: CourtOrders.FromCourt)));
        var logged = await LogAsync();
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new AddCourtOrderScopeLineCommand(logged.Id, null, "Warrant", Guid.NewGuid(), CourtOrders.Remove)));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new ProposeCourtOrderCloseCommand(logged.Id, null, CourtOrders.Verified)));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new AddCourtOrderMatterCommand(logged.Id, null, new CourtOrderMatterInput(" ", null, null, null, null, null))));
    }
}
