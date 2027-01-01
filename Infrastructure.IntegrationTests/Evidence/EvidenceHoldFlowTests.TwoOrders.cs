using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Infrastructure.IntegrationTests.Evidence;

/// <summary>
/// Two orders of the register on one report, where one says what becomes of an item (1.11, D28; roadmap 1.20 PR 10e-1). Both hold the report's evidence, so the item goes only once somebody has
/// read the other order and answered that it leaves the item; and that is asked again at each step.
/// </summary>
public sealed partial class EvidenceHoldFlowTests
{
    /// <summary>What somebody answers of evidence on an order, and whether they leave the item to another order; null answers nothing.</summary>
    private async Task AnswerAsync(Guid order, string? answer, params Guid[] left)
    {
        if (answer is null)
            return;
        await using var db = CreateDb();
        (await db.CourtOrders.SingleAsync(o => o.Id == order)).AnswerEvidence(answer, Commander, DateTime.UtcNow, left);
        await db.SaveChangesAsync();
    }

    /// <summary>The court's paper was typed wrong, which takes the answer back.</summary>
    private async Task CorrectOrderAsync(Guid order)
    {
        await using var db = CreateDb();
        (await db.CourtOrders.SingleAsync(o => o.Id == order)).Update(
            new CourtOrderDetails("District Court 147", "CR-9", "Example", null, null, "Marlowe Quill", null, null, false), null, new DateOnly(2026, 12, 12));
        await db.SaveChangesAsync();
    }

    private void AsOrderCustodian() => As(Custodian, RoleNames.EvidenceTechnician, Permissions.CourtOrderRead);

    private static EvidenceDispositionTerms DirectedBy(Guid order, bool directs = true) => Incinerate with { CourtOrderId = order, OrderDirectsDisposition = directs };

    /// <summary>A request on the order's word, signed off by both and approved.</summary>
    private async Task<Guid> ApprovedByOrderAsync(Guid order, Held held)
    {
        AsOrderCustodian();
        var asked = await Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, DirectedBy(order), [held.Item]));
        await BothSignAsync(asked.Id, held);
        As(Approver, RoleNames.Supervisor, Permissions.CourtOrderRead);
        Assert.Equal(EvidenceDispositionStatus.Approved, (await ApproveAsync(asked.Id, held)).Status);
        return asked.Id;
    }

    private Task<EvidenceDispositionActed> DestroyByOrderAsync(Guid request, Held held)
    {
        InDirectory(Reader, RoleNames.Officer);
        AsOrderCustodian();
        return Send(new CarryOutEvidenceDispositionCommand(request, 1, [held.Item], Reader));
    }

    [Theory]
    [InlineData(null, false, true, false)] // nobody has read the other order
    [InlineData(CourtOrders.EvidenceNotDirected, false, true, true)] // read, and it says nothing of evidence
    [InlineData(CourtOrders.EvidenceNotDirected, false, false, false)] // the first order covers the item and does not say what becomes of it
    [InlineData(CourtOrders.EvidenceToKeep, false, true, false)] // the other order may say to keep this very item
    [InlineData(CourtOrders.EvidenceToKeep, true, true, true)] // it says to keep another one
    [InlineData(CourtOrders.EvidenceToDo, false, true, false)] // it may say something else of this item
    [InlineData(CourtOrders.EvidenceToDo, true, true, true)]
    [InlineData(CourtOrders.EvidenceDone, false, true, false)]
    [InlineData(CourtOrders.EvidenceDone, true, true, true)]
    public async Task An_item_that_one_order_directs_goes_only_once_the_other_was_read_and_leaves_it(string? answer, bool leavesIt, bool directs, bool goes)
    {
        var drop = await RoomAsync();
        var (held, another) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        var (order, _) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Remove);
        var (other, _) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Remove);
        await AnswerAsync(other, answer, leavesIt ? [held.Item, another.Item] : [another.Item]);

        AsOrderCustodian();
        Task Ask() => Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, DirectedBy(order, directs), [held.Item]));
        if (goes)
            await Ask();
        else
            Assert.Equal(new Dictionary<string, string> { [held.Tag] = EvidenceDispositionCodes.OnHold }, await RefusedAsync(Ask));
    }

    /// <summary>The order the request names was read too: where the answer is that it directs nothing, a tick on the request takes no item from the other order (round 3 of the review of PR 1174).</summary>
    [Theory]
    [InlineData(CourtOrders.EvidenceNotDirected, false)]
    [InlineData(CourtOrders.EvidenceToKeep, false)]
    [InlineData(CourtOrders.EvidenceToDo, true)]
    [InlineData(CourtOrders.EvidenceDone, true)]
    public async Task An_order_answered_as_directing_nothing_takes_no_item_from_the_other(string basis, bool goes)
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        var (order, _) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Remove);
        var (other, _) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Remove);
        await AnswerAsync(order, basis);
        await AnswerAsync(other, CourtOrders.EvidenceNotDirected);

        AsOrderCustodian();
        Task Ask() => Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, DirectedBy(order), [held.Item]));
        if (goes)
            await Ask();
        else
            Assert.Equal(new Dictionary<string, string> { [held.Tag] = EvidenceDispositionCodes.OnHold }, await RefusedAsync(Ask));
    }

    /// <summary>Two people on one report, each with an order that directs an item of their own. Neither could be done while each waited for the other (round 2 of the review of PR 1174).</summary>
    [Fact]
    public async Task Two_orders_that_each_direct_an_item_on_one_report_are_both_done()
    {
        var drop = await RoomAsync();
        var (mine, theirs) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        AsCommander();
        await EntryAsync(InvolvementOwnerTypes.Incident, mine.Incident, theirs.Property); // both on the one report
        var (first, _) = await OrderAsync(CourtOrders.IncidentRecord, mine.Incident, CourtOrders.Remove);
        var (second, _) = await OrderAsync(CourtOrders.IncidentRecord, mine.Incident, CourtOrders.Remove);
        AsOrderCustodian();
        foreach (var (order, held) in new[] { (first, mine), (second, theirs) })
            Assert.Equal([EvidenceDispositionCodes.OnHold],
                (await RefusedAsync(() => Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, DirectedBy(order), [held.Item])))).Values);

        await AnswerAsync(first, CourtOrders.EvidenceToDo, theirs.Item);
        await AnswerAsync(second, CourtOrders.EvidenceToDo, mine.Item);

        foreach (var (order, held) in new[] { (first, mine), (second, theirs) })
        {
            // The other order's item is not this one's to let go.
            AsOrderCustodian();
            var wrong = held == mine ? theirs : mine;
            if ((await ItemAsync(wrong)).Status != EvidenceStatus.Disposed)
                Assert.Equal([EvidenceDispositionCodes.OnHold],
                    (await RefusedAsync(() => Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, DirectedBy(order), [wrong.Item])))).Values);
            await DestroyByOrderAsync(await ApprovedByOrderAsync(order, held), held);
            await ConfirmsAsync(held);
            Assert.Equal(EvidenceStatus.Disposed, (await ItemAsync(held)).Status);
        }
    }

    /// <summary>
    /// The other order leaves the item no longer, once what its paper says was typed wrong or somebody answered it otherwise: what was signed and approved on that word counts no more, and the
    /// item stays.
    /// </summary>
    [Theory]
    [InlineData(CourtOrders.EvidenceNotDirected, true, false)]
    [InlineData(CourtOrders.EvidenceNotDirected, false, false)]
    [InlineData(CourtOrders.EvidenceToDo, true, false)]
    [InlineData(CourtOrders.EvidenceToDo, false, false)]
    [InlineData(CourtOrders.EvidenceNotDirected, true, true)]
    [InlineData(CourtOrders.EvidenceToDo, false, true)]
    public async Task An_order_that_leaves_the_item_no_longer_stops_what_was_approved(string answer, bool corrected, bool recorded)
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        var (order, _) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Remove);
        var (other, _) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Remove);
        await AnswerAsync(other, answer, held.Item);
        var request = await ApprovedByOrderAsync(order, held);
        if (recorded)
            await DestroyByOrderAsync(request, held);

        if (corrected)
            await CorrectOrderAsync(other);
        else
            await AnswerAsync(other, CourtOrders.EvidenceToKeep);

        if (recorded)
            Assert.Equal(EvidenceDispositionCodes.OnHold, await CodeAsync(() => ConfirmsAsync(held)));
        else
            Assert.Equal([EvidenceDispositionCodes.OnHold], (await RefusedAsync(() => DestroyByOrderAsync(request, held))).Values);
        Assert.Equal(EvidenceStatus.InStorage, (await ItemAsync(held)).Status);

        // Left again, it has to be signed and approved again.
        await AnswerAsync(other, CourtOrders.EvidenceToDo, held.Item);
        Assert.Equal(EvidenceDispositionCodes.SignOffRequired,
            recorded ? await CodeAsync(() => ConfirmsAsync(held)) : Assert.Single((await RefusedAsync(() => DestroyByOrderAsync(request, held))).Values));
    }

    /// <summary>It is answered otherwise after the custodian's act read the answer and before it saved.</summary>
    [Theory]
    [InlineData(CourtOrders.EvidenceNotDirected, false)]
    [InlineData(CourtOrders.EvidenceToDo, false)]
    [InlineData(CourtOrders.EvidenceNotDirected, true)]
    [InlineData(CourtOrders.EvidenceToDo, true)]
    public async Task An_answer_taken_back_between_the_check_and_the_save_makes_it_fail(string answer, bool recorded)
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        var (order, _) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Remove);
        var (other, _) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Remove);
        await AnswerAsync(other, answer, held.Item);
        var request = await ApprovedByOrderAsync(order, held);
        if (recorded)
            await DestroyByOrderAsync(request, held);
        _atSave.Once(() => CorrectOrderAsync(other));

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => recorded ? ConfirmsAsync(held) : DestroyByOrderAsync(request, held));

        Assert.True(_atSave.Ran);
        Assert.Equal(EvidenceStatus.InStorage, (await ItemAsync(held)).Status);
    }

    /// <summary>A request on the order's own basis never waited for its answer, so a word corrected in it sets nothing aside there.</summary>
    [Theory]
    [InlineData(CourtOrders.EvidenceNotDirected)]
    [InlineData(CourtOrders.EvidenceToDo)]
    public async Task A_correction_of_an_order_leaves_what_was_approved_on_its_own_basis(string answer)
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        var (order, _) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Remove);
        await AnswerAsync(order, answer, held.Item);
        var request = await ApprovedByOrderAsync(order, held);

        await CorrectOrderAsync(order);

        await DestroyByOrderAsync(request, held);
        await ConfirmsAsync(held);
        Assert.Equal(EvidenceStatus.Disposed, (await ItemAsync(held)).Status);
    }
}
