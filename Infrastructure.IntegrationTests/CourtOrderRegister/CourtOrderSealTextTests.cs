using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The custodian's look at the free text beside a seal (roadmap 1.20 PR 7b-2; amendment B8 of <c>Documents/specs/3.3-sealing-and-expunction.md</c>,
/// decision D23): the texts of records that stay open and point at a record the order seals are listed for a custodian of records, each is read, left
/// as it is, or its record put on the order, nothing is taken out of any, the order waits for every one, and its page counts those that were left.
/// </summary>
public sealed class CourtOrderSealTextTests : CourtOrderSealHarness
{
    private const string Says = "Marlowe Quillfeather ran from the car.";

    public CourtOrderSealTextTests()
    {
        AsCustodian();
        AnswersTexts = false;
    }

    private async Task SayAsync(Guid incidentId, string text)
    {
        await using var db = CreateDb();
        await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).ExecuteUpdateAsync(s => s.SetProperty(i => i.Description, text));
    }

    private async Task<string?> SaidAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).Select(i => i.Description).SingleAsync();
    }

    private async Task<List<CourtOrderTextReview>> ReviewsAsync(Guid orderId)
    {
        await using var db = CreateDb();
        return await db.CourtOrderTextReviews.AsNoTracking().Where(r => r.OrderId == orderId).ToListAsync();
    }

    private async Task<string> CodeAsync(Func<Task> act) => (await Assert.ThrowsAsync<DomainException>(act)).Code;

    private Task LeaveAsync(Guid orderId, CourtOrderTextReviewDto review, CourtOrderTextDto text) =>
        Send(new LeaveCourtOrderTextCommand(orderId, review.ScopeVersion, text.ItemId, text.Digest, text.DecisionVersion));

    [Fact]
    public async Task The_order_waits_for_every_text_beside_its_records_and_only_a_custodian_reads_them()
    {
        var r = await ArrestAsync();
        await SayAsync(r.IncidentId, Says);
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));

        // The report stays open and the arrest was on it: what it says is listed, with the places that say the person's name marked, and nothing to take out.
        var review = await TextsAsync(orderId);
        var text = Assert.Single(review.Texts);
        Assert.Equal(("Incidents", nameof(Incident.Description), Says, 1, false, false),
            (text.Store, text.Field, text.Text, text.Line, text.CanRedact, text.CanDeleteRequest));
        Assert.Equal(new CourtOrderTextRecordDto("Incidents", r.IncidentId), Assert.Single(text.Records));
        Assert.NotEmpty(text.Suggested);
        Assert.Null(text.Decision);

        // To anybody but a custodian of records the texts are not listed and not answered for, whatever else they may do with the order (D18).
        AsClerk();
        Assert.Equal(CourtOrders.NoCustodianCode, await CodeAsync(() => TextsAsync(orderId))); // no account holds the role in these tests
        Assert.Equal(CourtOrders.NoCustodianCode, await CodeAsync(() => LeaveAsync(orderId, review, text)));
        AsCustodian();

        // The order waits, and nothing is sealed.
        var refused = await RefusedWithAsync(CourtOrderTexts.UnreviewedCode, orderId);
        Assert.Contains("nothing was sealed", refused.Message);
        Assert.Contains("Line 1: 1.", refused.Message);
        Assert.Equal(None, await MarksOfAsync(r.ArrestId));

        // Read, and it does not speak of the person: the order is carried out, the text is as it was, and nothing of the decision is kept.
        await Send(new ConfirmCourtOrderTextCommand(orderId, review.ScopeVersion, text.ItemId, text.Digest, text.DecisionVersion));
        Assert.Equal(CourtOrderTexts.NoReference, Assert.Single((await TextsAsync(orderId)).Texts).Decision);
        await CarryOutAsync(orderId);
        Assert.Equal(Sealed, await MarksOfAsync(r.ArrestId));
        Assert.Equal(Says, await SaidAsync(r.IncidentId));
        Assert.Empty(await ReviewsAsync(orderId));
        Assert.Equal(0, (await GetAsync(orderId)).TextsLeftAsTheyAre);
    }

    /// <summary>
    /// A past value of a shared name can come from a report of each agency. The other one's is not beside this seal: no custodian here can open it, so the order would wait
    /// for good, and its page would say that there is a text.
    /// </summary>
    [Fact]
    public async Task A_report_of_another_agency_that_gave_the_same_past_value_is_not_beside_the_seal()
    {
        var r = await ArrestAsync();
        ActAs(UserB, AgencyB);
        var theirs = await CreateIncidentAsync();
        AsCustodian();
        await PlantAsync("IndexFacts", ("SubjectId", r.NameId), ("SourceOwnerType", InvolvementOwnerTypes.Arrest), ("SourceOwnerId", r.ArrestId),
            ("AlsoSourceOwnerType", InvolvementOwnerTypes.Incident), ("AlsoSourceOwnerId", theirs));

        var texts = await TextsAsync(await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        Assert.Equal(0, texts.HiddenUnread);
        Assert.Equal(new CourtOrderTextRecordDto("Incidents", r.IncidentId), Assert.Single(Assert.Single(texts.Texts).Records));
    }

    /// <summary>What was typed on a request to dispose of the sealed record's own evidence is closed with it (1.20, before PR 7b): nobody reads it for the order.</summary>
    [Fact]
    public async Task What_was_typed_of_the_sealed_records_own_evidence_is_not_listed()
    {
        var r = await ArrestAsync();
        await SayAsync(r.IncidentId, Says);
        var item = await PlantAsync("EvidenceItems", ("OwnerType", InvolvementOwnerTypes.Arrest), ("OwnerId", r.ArrestId), ("TagNumber", "E-8201"), ("Notes", Says));
        var request = await PlantAsync("EvidenceDispositionRequests", ("RecordNumber", 8201), ("CancelReason", Says));
        await PlantAsync("EvidenceDispositionTerms", ("EvidenceDispositionRequestId", request), ("Version", 1), ("Reason", Says));
        await PlantAsync("EvidenceDispositionItems", ("EvidenceDispositionRequestId", request), ("EvidenceItemId", item));
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));

        Assert.Equal("Incidents", Assert.Single((await TextsAsync(orderId)).Texts).Store);

        await LeaveTextsAsync(orderId);
        await CarryOutAsync(orderId);
        Assert.Equal(Sealed, await MarksOfAsync(r.ArrestId));
    }

    [Fact]
    public async Task Nothing_is_taken_out_of_a_text_beside_a_seal_and_only_there_is_one_left_as_it_is()
    {
        var r = await ArrestAsync();
        await SayAsync(r.IncidentId, Says);
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var review = await TextsAsync(orderId);
        var text = Assert.Single(review.Texts);

        // A lift could not give back what a redaction took: no decision that changes or deletes anything is taken beside a seal.
        Assert.Equal(CourtOrderTexts.InvalidCode, await CodeAsync(() => Send(new RedactCourtOrderTextCommand(
            orderId, review.ScopeVersion, text.ItemId, text.Digest, text.DecisionVersion, [new CourtOrderTextSpan(0, 7)]))));
        Assert.Equal(CourtOrderTexts.InvalidCode, await CodeAsync(() => Send(new DeleteCourtOrderTextRequestCommand(
            orderId, review.ScopeVersion, text.ItemId, text.Digest, text.DecisionVersion))));
        Assert.Equal(CourtOrderTexts.InvalidCode, await CodeAsync(() => Send(new DeleteCourtOrderFileCommand(
            orderId, review.ScopeVersion, text.ItemId, text.Digest, text.DecisionVersion))));
        Assert.Equal(CourtOrderTexts.InvalidCode, await CodeAsync(() => Send(new KeepCourtOrderFileCommand(
            orderId, review.ScopeVersion, text.ItemId, text.Digest, text.DecisionVersion))));
        Assert.Empty(await ReviewsAsync(orderId));

        // An order that removes takes the person out of a text, or says the text does not speak of them: it leaves none as it is.
        var other = await ArrestAsync("AR-26-CO2", "Vantongeren", "Idris");
        var removing = await ConfirmedAsync((CourtOrders.ArrestRecord, other.ArrestId));
        var theirs = await TextsAsync(removing);
        var removed = Assert.Single(theirs.Texts);
        Assert.Equal(CourtOrderTexts.InvalidCode, await CodeAsync(() => LeaveAsync(removing, theirs, removed)));
        Assert.Equal(CourtOrderTexts.InvalidCode, await CodeAsync(() => Send(new SealCourtOrderTextRecordCommand(
            removing, theirs.ScopeVersion, removed.ItemId, removed.Digest, removed.DecisionVersion, CourtOrders.IncidentRecord, other.IncidentId))));
        Assert.Empty(await ReviewsAsync(removing));
    }

    [Fact]
    public async Task A_text_left_as_it_is_is_counted_on_the_order_until_its_lift()
    {
        var r = await ArrestAsync();
        await SayAsync(r.IncidentId, Says);
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Assert.Null((await GetAsync(orderId)).TextsLeftAsTheyAre); // nothing is counted before the seal

        Assert.Equal(1, await LeaveTextsAsync(orderId));
        Assert.Equal(CourtOrderTexts.LeftAsItIs, Assert.Single((await TextsAsync(orderId)).Texts).Decision);
        await CarryOutAsync(orderId);

        // The text still speaks of the person, on a report everybody reads: the order's page tells a custodian how many do.
        Assert.Equal(1, (await GetAsync(orderId)).TextsLeftAsTheyAre);
        var kept = Assert.Single(await ReviewsAsync(orderId));
        Assert.Equal((CourtOrderTexts.LeftAsItIs, "Incidents", r.IncidentId), (kept.Decision, kept.Store, kept.RowId));
        Assert.Equal(Says, await SaidAsync(r.IncidentId));
        AsClerk();
        Assert.NotNull(await Send(new GetIncidentByIdQuery(r.IncidentId)));
        Assert.Null(await Send(new GetCourtOrderQuery(orderId))); // and nobody else is told that there is one
        AsCustodian();

        // With the seal gone the text is beside nothing.
        await LiftSealAsync(orderId);
        Assert.Null((await GetAsync(orderId)).TextsLeftAsTheyAre);
        Assert.Empty(await ReviewsAsync(orderId));
    }

    [Fact]
    public async Task A_text_that_changed_or_a_scope_changed_by_hand_asks_for_the_answer_again()
    {
        var r = await ArrestAsync();
        await SayAsync(r.IncidentId, Says);
        var contactId = await ContactAsync(r.NameId);
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await LeaveTextsAsync(orderId);

        // Somebody writes more into the report: what was answered for is not what stands there now.
        await SayAsync(r.IncidentId, Says + " He gave his name as Marlowe.");
        var review = await TextsAsync(orderId);
        Assert.Null(Assert.Single(review.Texts).Decision);
        await RefusedWithAsync(CourtOrderTexts.UnreviewedCode, orderId);
        Assert.Equal(None, await MarksOfAsync(r.ArrestId));

        // An answer about the text as it was is refused, and one about the text as it is counts.
        var stale = Assert.Single(review.Texts) with { Digest = CourtOrderTexts.Digest(Says) };
        Assert.Equal(CourtOrderTexts.InvalidCode, await CodeAsync(() => LeaveAsync(orderId, review, stale)));
        await LeaveTextsAsync(orderId);
        Assert.NotNull(Assert.Single((await TextsAsync(orderId)).Texts).Decision);

        // A record put on the order by hand changes what the order seals: every text is answered for again (D23).
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.FieldContactRecord, contactId, CourtOrders.Seal, Instruction: "Adviser: as the order says."));
        await ConfirmAsync(orderId);
        Assert.Null(Assert.Single((await TextsAsync(orderId)).Texts).Decision);
        await RefusedWithAsync(CourtOrderTexts.UnreviewedCode, orderId);
        await LeaveTextsAsync(orderId);
        await CarryOutAsync(orderId);
        Assert.Equal((Sealed, Sealed, 1), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(contactId), (await GetAsync(orderId)).TextsLeftAsTheyAre));
    }

    /// <summary>One arrest on two reports: both stay open beside a seal of the arrest, and each says something.</summary>
    private async Task<(Guid ArrestId, Guid First, Guid Second)> ArrestOnTwoReportsAsync()
    {
        var first = await CreateIncidentAsync();
        var second = await CreateIncidentAsync();
        await SayAsync(first, Says);
        await SayAsync(second, "Quillfeather was seen again on Larkspur Lane.");
        long firstNumber, secondNumber;
        await using (var db = CreateDb())
        {
            firstNumber = await db.Incidents.Where(i => i.Id == first).Select(i => i.RecordNumber).SingleAsync();
            secondNumber = await db.Incidents.Where(i => i.Id == second).Select(i => i.RecordNumber).SingleAsync();
        }
        var nameId = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        await Send(new CreateArrestCommand(nameId, DateTime.UtcNow.Date.AddDays(-30).AddHours(10), [firstNumber, secondNumber], "AR-26-CO7"));
        await using var read = CreateDb();
        return (await read.Arrests.Where(a => a.NameId == nameId).Select(a => a.Id).SingleAsync(), first, second);
    }

    [Fact]
    public async Task After_a_backup_from_before_the_seal_the_check_keeps_the_answers_that_left_a_text_and_no_other()
    {
        var (arrestId, first, second) = await ArrestOnTwoReportsAsync();
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, arrestId));
        var review = await TextsAsync(orderId);
        var (stays, read) = (review.Texts.Single(t => t.Records[0].Id == first), review.Texts.Single(t => t.Records[0].Id == second));
        await LeaveAsync(orderId, review, stays);
        await Send(new ConfirmCourtOrderTextCommand(orderId, review.ScopeVersion, read.ItemId, read.Digest, read.DecisionVersion));
        // And one that was made against an older scope, which the order would not have been carried out on.
        await using (var db = CreateDb())
        {
            var older = new CourtOrderTextReview(orderId, (await OrderInDbAsync(orderId)).ScopeLines[0].Id, "Incidents", second, "Summary");
            older.Decide(older.LineId, CourtOrderTexts.LeftAsItIs, CourtOrderTexts.Digest(Says), [], Guid.NewGuid(), UserA, DateTime.UtcNow);
            db.CourtOrderTextReviews.Add(older);
            await db.SaveChangesAsync();
        }
        BackUp();
        await CarryOutAsync(orderId);

        // The backup has the order from before it was carried out, with both answers: the check carries it out again (B6), and nobody is asked.
        await RestoreAsync();
        Assert.Equal(3, (await ReviewsAsync(orderId)).Count);
        await CheckAsync();

        Assert.Equal((Sealed, CourtOrders.CarriedOut), (await MarksOfAsync(arrestId), (await OrderInDbAsync(orderId)).Status));
        Assert.Equal(first, Assert.Single(await ReviewsAsync(orderId)).RowId);
        Assert.Equal(1, (await GetAsync(orderId)).TextsLeftAsTheyAre);
    }

    [Fact]
    public async Task A_texts_report_is_put_on_the_order_the_scope_opens_again_and_the_other_answers_stand()
    {
        var (arrestId, first, second) = await ArrestOnTwoReportsAsync();
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, arrestId));

        var review = await TextsAsync(orderId);
        Assert.Equal(2, review.Texts.Count);
        var (stays, joins) = (review.Texts.Single(t => t.Records[0].Id == first), review.Texts.Single(t => t.Records[0].Id == second));
        await LeaveAsync(orderId, review, stays);

        SealCourtOrderTextRecordCommand Seal(string type, Guid record, string? instruction = "Adviser: the second report is the person's alone.") =>
            new(orderId, review.ScopeVersion, joins.ItemId, joins.Digest, joins.DecisionVersion, type, record, instruction);

        // Only a record the text belongs to, of a kind that can be a line beside the person's own, and by the register's own rules for a new line.
        Assert.Equal(CourtOrderTexts.InvalidCode, await CodeAsync(() => Send(Seal(CourtOrders.IncidentRecord, first))));
        Assert.Equal(CourtOrderTexts.InvalidCode, await CodeAsync(() => Send(Seal(CourtOrders.ArrestRecord, arrestId))));
        ActWith(new HashSet<string>(Clerk.Except([Permissions.CourtOrderWrite])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(Seal(CourtOrders.IncidentRecord, second)));
        AsCustodian();
        Assert.Equal(CourtOrders.Confirmed, (await GetAsync(orderId)).Status);

        await Send(Seal(CourtOrders.IncidentRecord, second));

        // The report is a line that seals, and the scope is open again for a second person to confirm (D8).
        var order = await GetAsync(orderId);
        Assert.Equal(CourtOrders.Received, order.Status);
        Assert.NotEqual(review.ScopeVersion.ToString(), order.ScopeVersion);
        var line = Assert.Single(order.ScopeLines, l => l.RecordId == second);
        Assert.Equal((CourtOrders.IncidentRecord, CourtOrders.Seal), (line.RecordType, line.Disposition));
        Assert.Equal("court-order.status", await CodeAsync(() => TextsAsync(orderId))); // the texts are read once the scope is confirmed

        // Once it is confirmed, the report that joined has no text beside the seal any more, and what was said of the other one stands.
        await ConfirmAsync(orderId);
        var after = await TextsAsync(orderId);
        var left = Assert.Single(after.Texts);
        Assert.Equal((first, CourtOrderTexts.LeftAsItIs), (left.Records[0].Id, left.Decision));
        await CarryOutAsync(orderId);
        Assert.Equal((Sealed, Sealed, None), (await MarksOfAsync(arrestId), await MarksOfAsync(second), await MarksOfAsync(first)));
        Assert.Equal(1, (await GetAsync(orderId)).TextsLeftAsTheyAre);
        Assert.Equal(first, Assert.Single(await ReviewsAsync(orderId)).RowId);
    }

    /// <summary>
    /// The usual case: the person is on the report that joins, and has a number. The custodian decides about it on the new line, which is a change of the
    /// scope of its own, and says nothing of any text.
    /// </summary>
    [Fact]
    public async Task What_is_decided_of_a_names_own_fields_leaves_the_answers_for_the_texts_as_they_are()
    {
        var (arrestId, first, second) = await ArrestOnTwoReportsAsync();
        Guid nameId;
        await using (var db = CreateDb())
            nameId = await db.Arrests.Where(a => a.Id == arrestId).Select(a => a.NameId!.Value).SingleAsync();
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, second, nameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        await SetNameFieldsAsync(nameId, "730114KB6");
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, arrestId));
        var review = await TextsAsync(orderId);
        await LeaveAsync(orderId, review, review.Texts.Single(t => t.Records[0].Id == first));
        var joins = review.Texts.First(t => t.Records[0].Id == second);
        await Send(new SealCourtOrderTextRecordCommand(orderId, review.ScopeVersion, joins.ItemId, joins.Digest, joins.DecisionVersion,
            CourtOrders.IncidentRecord, second, "Adviser: the second report is the person's alone."));
        Assert.Equal(CourtOrders.NameFieldsCode, await CodeAsync(() => ConfirmAsync(orderId)));

        await DecideEveryNameFieldAsync(orderId, clear: true);
        await ConfirmAsync(orderId);

        Assert.Equal(CourtOrderTexts.LeftAsItIs, Assert.Single((await TextsAsync(orderId)).Texts).Decision);
        await CarryOutAsync(orderId);
        Assert.Equal((Sealed, Sealed, 1), (await MarksOfAsync(arrestId), await MarksOfAsync(second), (await GetAsync(orderId)).TextsLeftAsTheyAre));
    }

    [Fact]
    public async Task A_contact_linked_to_a_sealed_report_is_listed_and_can_be_sealed_with_it()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var somebodyElse = await CreateNameAsync("Okonjo", "Teodora", new DateTime(1988, 2, 3));
        var contactId = await ContactAsync(somebodyElse);
        await Send(new AcquireFieldContactLockCommand(contactId));
        await Send(new LinkFieldContactCommand(contactId, InvolvementOwnerTypes.Incident, r.IncidentId));
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));

        // The contact stays open and points at the report: what was typed on it is listed, as a removal of the report would list it.
        var review = await TextsAsync(orderId);
        Assert.NotEmpty(review.Texts);
        Assert.All(review.Texts, t => Assert.Contains(new CourtOrderTextRecordDto("FieldContacts", contactId), t.Records));
        var text = review.Texts[0];

        await Send(new SealCourtOrderTextRecordCommand(
            orderId, review.ScopeVersion, text.ItemId, text.Digest, text.DecisionVersion, CourtOrders.FieldContactRecord, contactId, "Adviser: seal the contact too."));
        await ConfirmAsync(orderId);
        Assert.Empty((await TextsAsync(orderId)).Texts);
        await CarryOutAsync(orderId);
        Assert.Equal((Sealed, Sealed, 0), (await MarksOfAsync(r.IncidentId), await MarksOfAsync(contactId), (await GetAsync(orderId)).TextsLeftAsTheyAre));
    }

    /// <summary>A report joins from a text, and its case with it: nothing else has to be decided before the scope is confirmed again.</summary>
    [Fact]
    public async Task A_texts_report_that_has_a_case_joins_with_nothing_more_to_decide_and_is_opened_again_by_the_lift()
    {
        var r = await ArrestAsync();
        await OpenCaseAsync(r.IncidentId);
        AnswersTexts = false;
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var review = await TextsAsync(orderId);
        Assert.NotEmpty(review.Texts);
        var text = review.Texts.First(t => t.Records.Any(x => x.Table == "Incidents" && x.Id == r.IncidentId));
        await Send(new SealCourtOrderTextRecordCommand(orderId, review.ScopeVersion, text.ItemId, text.Digest, text.DecisionVersion,
            CourtOrders.IncidentRecord, r.IncidentId, "Adviser: seal the report too."));
        await Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null));
        ActAs(Supervisor, AgencyA);
        await Send(new ConfirmCourtOrderScopeCommand(orderId, Guid.Parse((await GetAsync(orderId)).ScopeVersion)));
        AsCustodian();
        Assert.Empty((await TextsAsync(orderId)).Texts);
        await CarryOutAsync(orderId);
        Assert.Equal((Sealed, Sealed), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(r.IncidentId)));
        await LiftSealAsync(orderId);
        Assert.Equal((None, None), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(r.IncidentId)));
    }
}
