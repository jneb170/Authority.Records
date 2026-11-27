using Modules.Records.Domain.ProtectionOrders;

namespace Modules.Records.Domain.Entities;

// An order's history (roadmap 1.18, PR 3; Documents/specs/1.18-protection-orders.md, D6, D16 to D21). Each entry is a
// dated fact the agency recorded; an entry recorded in error is withdrawn with a reason and stays visible, never deleted.
// Notes and places here are not confidential: every reader of the order sees them (D11 keeps the protected people's
// contact details and the places' descriptions apart).

/// <summary>A service entry or attempt as entered (D16). <paramref name="ModificationId"/> null: the original order.</summary>
public sealed record ProtectionOrderServiceInput(
    Guid? ModificationId,
    ProtectionOrderServiceOutcome Outcome,
    DateOnly ServedOn,
    TimeOnly? ServedAtTime = null,
    Guid? MethodId = null,
    Guid? ServedByUserId = null,
    string? ServedByText = null,
    string? Place = null,
    string? Notes = null);

/// <summary>A court modification as received (D19, D21).</summary>
public sealed record ProtectionOrderModificationInput(
    DateOnly ModifiedOn,
    DateOnly ReceivedOn,
    ProtectionOrderSource ReceivedFrom,
    string? CourtText = null,
    string? Summary = null);

/// <summary>A new expiry, why, and when the agency learned of it (D6, D21).</summary>
public sealed record ProtectionOrderExpiryChangeInput(
    ProtectionOrderExpiry Expiry,
    ProtectionOrderExpiryChangeReason Reason,
    DateOnly ReceivedOn,
    ProtectionOrderSource ReceivedFrom,
    string? Note = null);

/// <summary>That the restrained person was confined or released on a date (D20, D21).</summary>
public sealed record ProtectionOrderCustodyNoticeInput(
    ProtectionOrderCustodyKind Kind,
    DateOnly OccurredOn,
    DateOnly ReceivedOn,
    ProtectionOrderSource ReceivedFrom,
    string? Note = null);

/// <summary>How and from when the court ended the order (D17, D21).</summary>
public sealed record ProtectionOrderTerminationInput(
    ProtectionOrderTerminationKind Kind,
    DateOnly EffectiveOn,
    DateOnly ReceivedOn,
    ProtectionOrderSource ReceivedFrom,
    string? CourtText = null,
    Guid? SupersedingOrderId = null,
    string? Note = null);

/// <summary>Another order of the agency that bears on this one (D18).</summary>
public sealed record ProtectionOrderRelatedOrderInput(Guid OtherOrderId, ProtectionOrderRelationKind Kind, string? Note = null);

/// <summary>Who recorded an entry and when, and who withdrew it, when and why.</summary>
public abstract class ProtectionOrderHistoryEntry
{
    public const int ReasonMaxLength = 500;

    public Guid Id { get; protected set; }
    public Guid ProtectionOrderId { get; protected set; }
    public Guid RecordedByUserId { get; protected set; }
    public DateTime RecordedAtUtc { get; protected set; }
    public Guid? WithdrawnByUserId { get; protected set; }
    public DateTime? WithdrawnAtUtc { get; protected set; }
    public string? WithdrawReason { get; protected set; }

    public bool IsWithdrawn => WithdrawnAtUtc is not null;

    protected void Stamp(Guid orderId, Guid userId)
    {
        Id = Guid.NewGuid();
        ProtectionOrderId = orderId;
        RecordedByUserId = userId;
        RecordedAtUtc = DateTime.UtcNow;
    }

    internal void Withdraw(Guid userId, string reason)
    {
        if (IsWithdrawn)
            throw ProtectionOrder.Invalid("That entry is already withdrawn.");
        WithdrawnByUserId = userId;
        WithdrawnAtUtc = DateTime.UtcNow;
        WithdrawReason = reason;
    }
}

public sealed class ProtectionOrderServiceEntry : ProtectionOrderHistoryEntry
{
    public const int PlaceMaxLength = 200;
    public const int NotesMaxLength = 1000;
    public const int ServedByTextMaxLength = 150;

    /// <summary>The version served: a recorded modification, or null for the original order.</summary>
    public Guid? ModificationId { get; private set; }
    public ProtectionOrderServiceOutcome Outcome { get; private set; }
    public DateOnly ServedOn { get; private set; }

    /// <summary>The agency's wall clock, as the serving officer wrote it.</summary>
    public TimeOnly? ServedAtTime { get; private set; }

    public Guid? MethodId { get; private set; }
    public Guid? ServedByUserId { get; private set; }
    public string? ServedByText { get; private set; }
    public string? Place { get; private set; }
    public string? Notes { get; private set; }

    private ProtectionOrderServiceEntry() { } // EF

    internal ProtectionOrderServiceEntry(Guid orderId, ProtectionOrderServiceInput input, string? servedByText, string? place,
        string? notes, Guid userId)
    {
        Stamp(orderId, userId);
        ModificationId = input.ModificationId;
        Outcome = input.Outcome;
        ServedOn = input.ServedOn;
        ServedAtTime = input.ServedAtTime;
        MethodId = input.MethodId;
        ServedByUserId = input.ServedByUserId;
        ServedByText = servedByText;
        Place = place;
        Notes = notes;
    }
}

public sealed class ProtectionOrderModification : ProtectionOrderHistoryEntry
{
    public const int CourtTextMaxLength = 200;
    public const int SummaryMaxLength = 1000;

    public DateOnly ModifiedOn { get; private set; }
    public DateOnly ReceivedOn { get; private set; }
    public ProtectionOrderSource ReceivedFrom { get; private set; }
    public string? CourtText { get; private set; }
    public string? Summary { get; private set; }

    private ProtectionOrderModification() { } // EF

    internal ProtectionOrderModification(Guid orderId, ProtectionOrderModificationInput input, string? courtText, string? summary, Guid userId)
    {
        Stamp(orderId, userId);
        ModifiedOn = input.ModifiedOn;
        ReceivedOn = input.ReceivedOn;
        ReceivedFrom = input.ReceivedFrom;
        CourtText = courtText;
        Summary = summary;
    }
}

public sealed class ProtectionOrderExpiryChange : ProtectionOrderHistoryEntry
{
    public const int NoteMaxLength = 1000;

    public ProtectionOrderExpiryKind PreviousKind { get; private set; }
    public DateOnly? PreviousExpiresOn { get; private set; }
    public TimeOnly? PreviousExpiresAtTime { get; private set; }
    public ProtectionOrderExpiryKind NewKind { get; private set; }
    public DateOnly? NewExpiresOn { get; private set; }
    public TimeOnly? NewExpiresAtTime { get; private set; }
    public ProtectionOrderExpiryChangeReason Reason { get; private set; }
    public DateOnly ReceivedOn { get; private set; }
    public ProtectionOrderSource ReceivedFrom { get; private set; }
    public string? Note { get; private set; }

    private ProtectionOrderExpiryChange() { } // EF

    internal ProtectionOrderExpiryChange(Guid orderId, ProtectionOrderExpiry previous, ProtectionOrderExpiryChangeInput input,
        string? note, Guid userId)
    {
        Stamp(orderId, userId);
        PreviousKind = previous.Kind;
        PreviousExpiresOn = previous.ExpiresOn;
        PreviousExpiresAtTime = previous.ExpiresAtTime;
        NewKind = input.Expiry.Kind;
        NewExpiresOn = input.Expiry.ExpiresOn;
        NewExpiresAtTime = input.Expiry.ExpiresAtTime;
        Reason = input.Reason;
        ReceivedOn = input.ReceivedOn;
        ReceivedFrom = input.ReceivedFrom;
        Note = note;
    }
}

public sealed class ProtectionOrderCustodyNotice : ProtectionOrderHistoryEntry
{
    public const int NoteMaxLength = 1000;

    public ProtectionOrderCustodyKind Kind { get; private set; }
    public DateOnly OccurredOn { get; private set; }
    public DateOnly ReceivedOn { get; private set; }
    public ProtectionOrderSource ReceivedFrom { get; private set; }
    public string? Note { get; private set; }

    private ProtectionOrderCustodyNotice() { } // EF

    internal ProtectionOrderCustodyNotice(Guid orderId, ProtectionOrderCustodyNoticeInput input, string? note, Guid userId)
    {
        Stamp(orderId, userId);
        Kind = input.Kind;
        OccurredOn = input.OccurredOn;
        ReceivedOn = input.ReceivedOn;
        ReceivedFrom = input.ReceivedFrom;
        Note = note;
    }
}

public sealed class ProtectionOrderTermination : ProtectionOrderHistoryEntry
{
    public const int CourtTextMaxLength = 200;
    public const int NoteMaxLength = 1000;

    public ProtectionOrderTerminationKind Kind { get; private set; }
    public DateOnly EffectiveOn { get; private set; }
    public DateOnly ReceivedOn { get; private set; }
    public ProtectionOrderSource ReceivedFrom { get; private set; }
    public string? CourtText { get; private set; }
    public Guid? SupersedingOrderId { get; private set; }
    public string? Note { get; private set; }

    private ProtectionOrderTermination() { } // EF

    internal ProtectionOrderTermination(Guid orderId, ProtectionOrderTerminationInput input, string? courtText, string? note, Guid userId)
    {
        Stamp(orderId, userId);
        Kind = input.Kind;
        EffectiveOn = input.EffectiveOn;
        ReceivedOn = input.ReceivedOn;
        ReceivedFrom = input.ReceivedFrom;
        CourtText = courtText;
        SupersedingOrderId = input.SupersedingOrderId;
        Note = note;
    }
}

/// <summary>A link to another order of the agency (D18). Removed, not withdrawn, when it was wrong: it records no fact.</summary>
public sealed class ProtectionOrderRelatedOrder
{
    public const int NoteMaxLength = 500;

    public Guid Id { get; private set; }
    public Guid ProtectionOrderId { get; private set; }
    public Guid OtherOrderId { get; private set; }
    public ProtectionOrderRelationKind Kind { get; private set; }
    public string? Note { get; private set; }
    public Guid RecordedByUserId { get; private set; }
    public DateTime RecordedAtUtc { get; private set; }

    private ProtectionOrderRelatedOrder() { } // EF

    internal ProtectionOrderRelatedOrder(Guid orderId, ProtectionOrderRelatedOrderInput input, string? note, Guid userId)
    {
        Id = Guid.NewGuid();
        ProtectionOrderId = orderId;
        OtherOrderId = input.OtherOrderId;
        Kind = input.Kind;
        Note = note;
        RecordedByUserId = userId;
        RecordedAtUtc = DateTime.UtcNow;
    }
}
