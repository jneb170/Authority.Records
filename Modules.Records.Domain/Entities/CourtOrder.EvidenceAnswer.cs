using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// What the court's paper says of evidence, and whether that is done: to return an item, destroy it or hand it over (roadmap 1.20 PR 10e; the owner's decision of
/// 29 December 2026). Kept on the order, with who answered and when, and read when the order is carried out.
/// </summary>
/// <remarks>
/// It is also read when another order directs an item that this one covers too (1.11, D28): both hold it, and without this neither could ever be done. Somebody has to have read this
/// order's paper first, and have said that it leaves the item (<see cref="LeavesEvidence(Guid)"/>).
/// </remarks>
public sealed partial class CourtOrder
{
    /// <summary>One of <see cref="CourtOrders.EvidenceAnswers"/>; null while nobody has answered. It names nobody, so it stays when the register forgets the person (D28).</summary>
    public string? EvidenceAnswer { get; private set; }

    /// <summary>Who gave the answer that stands: of <see cref="CourtOrders.EvidenceDone"/>, who says that it is done.</summary>
    public Guid? EvidenceAnsweredByUserId { get; private set; }
    public DateTime? EvidenceAnsweredAtUtc { get; private set; }

    /// <summary>
    /// The evidence items that whoever answered was shown and leaves to another order (<see cref="LeavesEvidence(Guid)"/>), between commas; null for none, and once the order has ended, when it
    /// holds no evidence any more.
    /// </summary>
    public string? EvidenceLeftItemIds { get; private set; }

    /// <summary>
    /// Asked of every order that takes a record away, or a person out of one, from the day it is received and whatever is in custody: that it is asked tells nobody
    /// that there is evidence.
    /// </summary>
    public bool AsksOfEvidence => CourtOrders.TakesAway(Effect) && ReceivedOn is not null;

    /// <summary>
    /// Answers it, or answers it again: until the order is carried out. The scope and its confirmation stand, since the answer is about the paper and not about the
    /// records.
    /// </summary>
    /// <param name="left">
    /// The items in custody that the order says nothing of, or of which it says the same as another order that they go under. Of an order that says nothing of evidence at all they are not
    /// named: it leaves every one.
    /// </param>
    public void AnswerEvidence(string answer, Guid byUserId, DateTime nowUtc, IReadOnlyCollection<Guid>? left = null)
    {
        if (!CourtOrders.EvidenceAnswers.Contains(answer))
            throw new DomainException(CourtOrders.EvidenceAnswerCode, $"Use one of: {string.Join(", ", CourtOrders.EvidenceAnswers)}.");
        if (!CourtOrders.TakesAway(Effect))
            throw new DomainException("court-order.kind", "This kind of order takes nothing away, so nobody is asked what it says of evidence.");
        EnsureBeforeCarryOut();
        if (!AsksOfEvidence)
            throw new DomainException("court-order.status", "No order has been received yet. Record its receipt.");
        (EvidenceAnswer, EvidenceAnsweredByUserId, EvidenceAnsweredAtUtc) = (answer, byUserId, nowUtc);
        EvidenceLeftItemIds = answer == CourtOrders.EvidenceNotDirected || left is not { Count: > 0 } ? null : string.Join(',', left.Distinct().Order());
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("what it says of evidence answered"));
    }

    /// <summary>
    /// Whether an item that this order covers may go because another order says what becomes of it (1.11, D28). Only once somebody has read this order and answered: that it says nothing of
    /// evidence, or that it leaves this very item. An item that it says to keep or to deal with in another way is never left, and neither is one that whoever answered was not shown.
    /// </summary>
    public bool LeavesEvidence(Guid itemId) => LeavesEvidence(EvidenceAnswer, EvidenceLeftItemIds, itemId);

    /// <inheritdoc cref="LeavesEvidence(Guid)"/>
    public static bool LeavesEvidence(string? answer, string? leftItemIds, Guid itemId) =>
        answer == CourtOrders.EvidenceNotDirected || (answer is not null && LeftItems(leftItemIds).Contains(itemId));

    /// <summary>Whether what was answered says that the order has nothing done with any evidence. Not so while nobody has answered.</summary>
    public static bool DirectsNoEvidence(string? answer) => answer is CourtOrders.EvidenceNotDirected or CourtOrders.EvidenceToKeep;

    /// <summary>The items of <see cref="EvidenceLeftItemIds"/>.</summary>
    public static IReadOnlyList<Guid> LeftItems(string? leftItemIds) =>
        string.IsNullOrEmpty(leftItemIds) ? [] : [.. leftItemIds.Split(',').Select(Guid.Parse)];

    /// <summary>The paper is another one, or reads otherwise than it was typed: what was answered about it is asked again.</summary>
    private void AskOfEvidenceAgain() => (EvidenceAnswer, EvidenceAnsweredByUserId, EvidenceAnsweredAtUtc, EvidenceLeftItemIds) = (null, null, null, null);
}
