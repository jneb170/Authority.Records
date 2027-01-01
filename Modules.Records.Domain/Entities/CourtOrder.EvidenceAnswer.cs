using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// What the court's paper says of evidence, and whether that is done: to return an item, destroy it or hand it over (roadmap 1.20 PR 10e; the owner's decision of
/// 29 December 2026). Kept on the order, with who answered and when, and read when the order is carried out.
/// </summary>
public sealed partial class CourtOrder
{
    /// <summary>One of <see cref="CourtOrders.EvidenceAnswers"/>; null while nobody has answered. It names nobody, so it stays when the register forgets the person (D28).</summary>
    public string? EvidenceAnswer { get; private set; }

    /// <summary>Who gave the answer that stands: of <see cref="CourtOrders.EvidenceDone"/>, who says that it is done.</summary>
    public Guid? EvidenceAnsweredByUserId { get; private set; }
    public DateTime? EvidenceAnsweredAtUtc { get; private set; }

    /// <summary>
    /// Asked of every order that takes a record away, or a person out of one, from the day it is received and whatever is in custody: that it is asked tells nobody
    /// that there is evidence.
    /// </summary>
    public bool AsksOfEvidence => CourtOrders.TakesAway(Effect) && ReceivedOn is not null;

    /// <summary>
    /// Answers it, or answers it again: until the order is carried out. The scope and its confirmation stand, since the answer is about the paper and not about the
    /// records.
    /// </summary>
    public void AnswerEvidence(string answer, Guid byUserId, DateTime nowUtc)
    {
        if (!CourtOrders.EvidenceAnswers.Contains(answer))
            throw new DomainException(CourtOrders.EvidenceAnswerCode, $"Use one of: {string.Join(", ", CourtOrders.EvidenceAnswers)}.");
        if (!CourtOrders.TakesAway(Effect))
            throw new DomainException("court-order.kind", "This kind of order takes nothing away, so nobody is asked what it says of evidence.");
        EnsureBeforeCarryOut();
        if (!AsksOfEvidence)
            throw new DomainException("court-order.status", "No order has been received yet. Record its receipt.");
        (EvidenceAnswer, EvidenceAnsweredByUserId, EvidenceAnsweredAtUtc) = (answer, byUserId, nowUtc);
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("what it says of evidence answered"));
    }

    /// <summary>The paper is another one, or reads otherwise than it was typed: what was answered about it is asked again.</summary>
    private void AskOfEvidenceAgain() => (EvidenceAnswer, EvidenceAnsweredByUserId, EvidenceAnsweredAtUtc) = (null, null, null);
}
