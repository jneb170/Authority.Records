using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// What an order says of evidence, and whether that is done, is asked on the order's page, kept on the order, and read when it is carried out (3.3, 1.11 and D28; roadmap 1.20 PR 10e). What
/// each answer does while evidence is in custody is in <see cref="CourtOrderEvidenceInCustodyTests"/>.
/// </summary>
public sealed class CourtOrderEvidenceAnswerTests : CourtOrderEvidenceAnswerHarness
{
    /// <summary>Asked of everybody alike, so that being asked says nothing of evidence: the same with an item in custody and with none.</summary>
    [Theory]
    [InlineData(CourtOrderKinds.TexasExpunction, false)]
    [InlineData(CourtOrderKinds.TexasExpunction, true)]
    [InlineData(CourtOrderKinds.TexasExpunctionIdentity, false)]
    public async Task An_order_that_takes_something_away_asks_it_as_soon_as_it_is_received_whether_or_not_there_is_evidence(string kind, bool hasEvidence)
    {
        if (hasEvidence)
            await ListedAsync(InvolvementOwnerTypes.Arrest, (await WithoutTextArrestAsync()).ArrestId);

        var orderId = await LogAsync(Today.AddDays(-5), kind);

        IsNotAnswered((await GetAsync(orderId)).EvidenceAnswer);
    }

    [Theory]
    [InlineData(CourtOrderKinds.TexasNondisclosure)]
    [InlineData(CourtOrderKinds.TexasJuvenileSealing)]
    public async Task An_order_that_takes_nothing_away_does_not_ask_it(string kind)
    {
        var orderId = await LogAsync(Today.AddDays(-5), kind);

        Assert.Null((await GetAsync(orderId)).EvidenceAnswer);
        var refused = await Assert.ThrowsAsync<DomainException>(() => AnswerEvidenceAsync(orderId, CourtOrders.EvidenceToDo));
        Assert.Equal("court-order.kind", refused.Code);
    }

    [Fact]
    public async Task A_notice_of_a_petition_is_not_asked_until_its_order_comes()
    {
        var orderId = (await Send(new LogCourtOrderCommand(
            CourtOrderKinds.TexasExpunction, Court, CauseNumber, "Example", null, null, SubjectName, new DateOnly(1990, 4, 12), HearingOn: Today.AddDays(40)))).Id;
        Assert.Null((await GetAsync(orderId)).EvidenceAnswer);
        Assert.Equal("court-order.status", (await Assert.ThrowsAsync<DomainException>(() => AnswerEvidenceAsync(orderId, CourtOrders.EvidenceToDo))).Code);

        await Send(new RecordCourtOrderReceiptCommand(orderId, null, Today.AddDays(-1), CourtOrders.FromCourt, CourtOrders.CertifiedMail));

        IsNotAnswered((await GetAsync(orderId)).EvidenceAnswer);
    }

    /// <summary>The page says who answered and when. Somebody else may answer it again until the order is carried out; the order then keeps what it was carried out on.</summary>
    [Fact]
    public async Task The_answer_is_kept_with_who_gave_it_and_when_until_the_order_is_carried_out_on_it()
    {
        var r = await WithoutTextArrestAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var before = await GetAsync(orderId);

        await AnswerEvidenceAsync(orderId, CourtOrders.EvidenceToDo);
        var first = await GetAsync(orderId);
        Assert.Equal((CourtOrders.EvidenceToDo, UserA, true), (first.EvidenceAnswer!.Answer, first.EvidenceAnswer.Answered!.ByUserId, first.EvidenceAnswer.CanBeAnswered));
        Assert.InRange(first.EvidenceAnswer.Answered.AtUtc, DateTime.UtcNow.AddMinutes(-10), DateTime.UtcNow);
        Assert.NotEqual(before.Version, first.Version);
        Assert.Equal((CourtOrders.Confirmed, before.ScopeVersion), (first.Status, first.ScopeVersion)); // nobody confirms the scope again for it

        ActAs(Supervisor, AgencyA);
        await AnswerEvidenceAsync(orderId, CourtOrders.EvidenceDone);
        ActAs(UserA, AgencyA);
        Assert.Equal((CourtOrders.EvidenceDone, Supervisor), ((await GetAsync(orderId)).EvidenceAnswer!.Answer, (await GetAsync(orderId)).EvidenceAnswer!.Answered!.ByUserId));

        await CarryOutAsync(orderId);
        var after = (await GetAsync(orderId)).EvidenceAnswer!;
        Assert.Equal((CourtOrders.EvidenceDone, Supervisor, false, null), (after.Answer, after.Answered!.ByUserId, after.CanBeAnswered, after.StillHeld));
        Assert.Equal("court-order.status", (await Assert.ThrowsAsync<DomainException>(() => AnswerEvidenceAsync(orderId, CourtOrders.EvidenceToDo))).Code);
    }

    /// <summary>What the paper says was read wrong: the answer may be as well. The scope, its dates and its hold say nothing of the paper.</summary>
    [Fact]
    public async Task A_correction_of_what_the_order_says_asks_again_and_a_change_to_the_scope_does_not()
    {
        var r = await WithoutTextArrestAsync();
        var orderId = await LogAsync(Today.AddDays(-5));
        await AnswerEvidenceAsync(orderId, CourtOrders.EvidenceToDo);

        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await CorrectAsync(Court, Today.AddDays(-4));
        await Send(new SetCourtOrderDueDateCommand(orderId, null, Today.AddDays(1), "Sooner."));
        await ConfirmAsync(orderId);
        await Send(new ReopenCourtOrderScopeCommand(orderId, null));
        Assert.Equal(CourtOrders.EvidenceToDo, (await GetAsync(orderId)).EvidenceAnswer!.Answer);

        await CorrectAsync("District Court 147", Today.AddDays(-4));
        IsNotAnswered((await GetAsync(orderId)).EvidenceAnswer);

        Task CorrectAsync(string court, DateOnly finalOn) => Send(new UpdateCourtOrderCommand(
            orderId, null, court, CauseNumber, "Example", Today.AddDays(-40), finalOn, SubjectName, new DateOnly(1990, 4, 12)));
    }

    /// <summary>Two people with the order open: the second is told that it changed, and reads the first one's answer before giving their own.</summary>
    [Fact]
    public async Task An_answer_to_an_order_that_changed_since_it_was_shown_is_refused()
    {
        var orderId = await LogAsync(Today.AddDays(-5));
        var shown = Guid.Parse((await GetAsync(orderId)).Version);
        await Send(new AnswerCourtOrderEvidenceCommand(orderId, shown, CourtOrders.EvidenceToDo));

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new AnswerCourtOrderEvidenceCommand(orderId, shown, CourtOrders.EvidenceNotDirected)));

        Assert.Equal(CourtOrders.EvidenceToDo, (await GetAsync(orderId)).EvidenceAnswer!.Answer);
    }

    [Fact]
    public Task An_answer_that_changes_while_the_order_is_carried_out_stops_it() => AnAnswerThatChangesWhileTheOrderIsCarriedOutStopsItAsync();

    [Fact]
    public Task After_a_restore_the_order_is_finished_without_asking_again() => AfterARestoreTheOrderIsFinishedWithoutAskingAgainAsync();

    [Fact]
    public async Task Another_agency_finds_no_such_order_to_answer()
    {
        var orderId = await LogAsync(Today.AddDays(-5));

        ActAs(UserB, AgencyB);
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => AnswerEvidenceAsync(orderId, CourtOrders.EvidenceToDo));
        ActAs(UserA, AgencyA);

        Assert.Equal(CourtOrderRules.NotFound, refused.Message);
        Assert.Null((await GetAsync(orderId)).EvidenceAnswer!.Answer);
    }

    /// <summary>Who may read the register and not carry an order out is shown the answer and is refused one of their own.</summary>
    [Fact]
    public async Task Whoever_carries_no_order_out_reads_the_answer_and_gives_none()
    {
        var orderId = await LogAsync(Today.AddDays(-5));
        await AnswerEvidenceAsync(orderId, CourtOrders.EvidenceNotDirected);

        ActWith(Clerk.Except([Permissions.CourtOrderCarryOut]).ToHashSet());
        Assert.Equal(CourtOrders.EvidenceNotDirected, (await GetAsync(orderId)).EvidenceAnswer!.Answer);
        await Assert.ThrowsAnyAsync<Exception>(() => AnswerEvidenceAsync(orderId, CourtOrders.EvidenceToDo));

        ActWith(Clerk);
        Assert.Equal(CourtOrders.EvidenceNotDirected, (await GetAsync(orderId)).EvidenceAnswer!.Answer);
    }

    /// <summary>The trail has who answered on which order, and not what, also of an answer that was refused: what a court's order says stays on the order (D25).</summary>
    [Theory]
    [InlineData(CourtOrders.EvidenceNotDirected)]
    [InlineData(CourtOrders.EvidenceToDo)]
    [InlineData(CourtOrders.EvidenceDone)]
    public async Task The_trail_says_that_it_was_answered_and_not_what(string answer)
    {
        var orderId = await LogAsync(Today.AddDays(-5));
        await AnswerEvidenceAsync(orderId, answer);
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new AnswerCourtOrderEvidenceCommand(orderId, Guid.NewGuid(), answer)));
        await DeliverOutboxAsync();

        await using var db = CreateDb();
        var refused = await db.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).SingleAsync(a => a.RequestName == nameof(AnswerCourtOrderEvidenceCommand));
        Assert.Equal([orderId], Named(refused));
        var said = await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.AggregateId == orderId).Select(a => a.Message + " " + a.Payload).ToListAsync();
        Assert.Single(said, s => s.Contains("what it says of evidence answered", StringComparison.Ordinal));
        said.AddRange(await db.OutboxMessages.IgnoreQueryFilters().Select(o => o.Content).ToListAsync());
        said.Add(refused.Message + " " + refused.Payload);
        Assert.All(said, s => Assert.DoesNotContain($"\"{answer}\"", s, StringComparison.OrdinalIgnoreCase));
        Assert.All(said, s => Assert.DoesNotContain("\"Answer\"", s, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>It is the same of who was shown what is still in custody and is refused: the row has the order, and neither an item nor that there is one (D21).</summary>
    [Fact]
    public async Task The_trail_of_a_refusal_over_evidence_still_held_names_no_item()
    {
        var r = await WithoutTextArrestAsync();
        await ConcludedAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var chain = await ListedAsync(InvolvementOwnerTypes.Incident, r.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await AnswerEvidenceAsync(orderId, CourtOrders.EvidenceDone);
        var other = Guid.NewGuid();
        var carryOut = await CarryOutCommandAsync(orderId, [other]);

        Assert.Equal(CarryOutCourtOrderHandler.EvidenceStillHeldCode, (await Assert.ThrowsAsync<DomainException>(() => Send(carryOut))).Code);

        await using var db = CreateDb();
        var row = await db.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).SingleAsync(a => a.RequestName == nameof(CarryOutCourtOrderCommand));
        Assert.Equal([orderId], Named(row));
        var said = row.Message + " " + row.Payload;
        Assert.Contains(CarryOutCourtOrderHandler.CannotFinishCode, said, StringComparison.Ordinal);
        Assert.All([chain.Item.ToString(), other.ToString(), "evidence"], s => Assert.DoesNotContain(s, said, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Carried out and ended, the order forgets the person and keeps what it was carried out on: it names nobody (D28).</summary>
    [Fact]
    public async Task An_order_that_forgot_its_person_still_says_what_was_answered()
    {
        var r = await WithoutTextArrestAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(orderId, CourtOrders.EvidenceDone);
        foreach (var kind in (await GetAsync(orderId)).LettersOwed)
            await Send(new RecordCourtOrderLetterCommand(orderId, Guid.Parse((await GetAsync(orderId)).Version), kind, Today, CourtOrders.CertifiedMail));
        await Send(new VerifyCourtOrderCommand(orderId, Guid.Parse((await GetAsync(orderId)).Version)));

        var ended = await GetAsync(orderId);
        Assert.NotEqual(SubjectName, ended.SubjectName);
        Assert.Equal((CourtOrders.Verified, CourtOrders.EvidenceDone, UserA, false),
            (ended.Status, ended.EvidenceAnswer!.Answer, ended.EvidenceAnswer.Answered!.ByUserId, ended.EvidenceAnswer.CanBeAnswered));
    }

    [Fact]
    public Task An_answer_given_since_the_order_was_shown_is_not_carried_out_unseen() => AnAnswerGivenSinceTheOrderWasShownIsNotCarriedOutUnseenAsync();

    private static void IsNotAnswered(CourtOrderEvidenceAnswerDto? answer) =>
        Assert.Equal((null, null, true), (answer!.Answer, answer.Answered, answer.CanBeAnswered));
}

/// <summary>What is also run on PostgreSQL.</summary>
public abstract class CourtOrderEvidenceAnswerHarness : CourtOrderEvidenceHarness
{
    /// <summary>
    /// Somebody reads that the order says nothing of evidence, and another who carries orders out answers that it does before they press. What they press was for what they read: they are told that the
    /// order changed, as for any other change to it, and nothing is deleted.
    /// </summary>
    protected async Task AnAnswerGivenSinceTheOrderWasShownIsNotCarriedOutUnseenAsync()
    {
        var r = await WithoutTextArrestAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await AnswerEvidenceAsync(orderId, CourtOrders.EvidenceToDo);
        var shown = await CarryOutCommandAsync(orderId);
        ActAs(Supervisor, AgencyA);
        await AnswerEvidenceAsync(orderId, CourtOrders.EvidenceNotDirected);
        ActAs(UserA, AgencyA);
        var before = await ContentAsync();

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(shown));

        Assert.Equal(before, await ContentAsync());
        await Send(await CarryOutCommandAsync(orderId)); // shown the other's answer, they can
        Assert.Null(await Send(new GetArrestByIdQuery(r.ArrestId)));
    }

    /// <summary>The answer becomes another between the two: the order is not carried out on one that nobody stands by any more, and nothing is deleted.</summary>
    protected async Task AnAnswerThatChangesWhileTheOrderIsCarriedOutStopsItAsync()
    {
        var r = await WithoutTextArrestAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await AnswerEvidenceAsync(orderId, CourtOrders.EvidenceNotDirected);
        Executor.BeforePlan = async db => await ChangedMeanwhileAsync(db, orderId);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => CarryOutAsync(orderId)); // "Changed by someone else" over HTTP
        Executor.BeforePlan = null;

        var order = await GetAsync(orderId);
        Assert.Equal((CourtOrders.Confirmed, OtherWritesStay ? CourtOrders.EvidenceToDo : CourtOrders.EvidenceNotDirected), (order.Status, order.EvidenceAnswer!.Answer));
        Assert.NotNull(await Send(new GetArrestByIdQuery(r.ArrestId)));

        await CarryOutAsync(orderId, CourtOrders.EvidenceDone);
        Assert.Null(await Send(new GetArrestByIdQuery(r.ArrestId)));
    }

    /// <summary>What another person's answer writes: on SQLite in the order's own transaction, since there is one connection.</summary>
    protected virtual async Task ChangedMeanwhileAsync(AppDbContext db, Guid orderId) =>
        await db.CourtOrders.Where(o => o.Id == orderId)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.EvidenceAnswer, CourtOrders.EvidenceToDo).SetProperty(o => o.RowVersion, Guid.NewGuid().ToByteArray()));

    /// <summary>
    /// The backup is from before anybody answered. The check after a restore carries the order out again from the journal, and it is not stopped by an answer that the backup lacks. While it
    /// waits for the system nobody answers, as nobody changes anything else on it.
    /// </summary>
    protected async Task AfterARestoreTheOrderIsFinishedWithoutAskingAgainAsync()
    {
        var (incidentId, person, _) = await SuspectedAsync();
        var chain = await ListedAsync(InvolvementOwnerTypes.Incident, incidentId);
        var orderId = await LogAsync(Today.AddDays(-5));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, incidentId, person);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");
        BackUp();
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        await RestoreAsync();
        Assert.Null((await GetAsync(orderId)).EvidenceAnswer!.Answer);
        await CheckAsync();

        var order = await GetAsync(orderId);
        Assert.Equal(CourtOrders.CarriedOut, order.Status);
        Assert.Equal(new CourtOrderEvidenceAnswerDto(null, null, CanBeAnswered: false, StillHeld: null), order.EvidenceAnswer);
        await using var db = CreateDb();
        Assert.False(await db.NameInvolvements.AnyAsync(x => x.NameId == person));
        Assert.True(await db.EvidenceItems.IgnoreQueryFilters().AnyAsync(i => i.Id == chain.Item && i.Status == EvidenceStatus.InStorage));
    }
}
