using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

// Holds (roadmap 1.17, D19). A hold says nothing about what the contact says, so it needs no edit lock and is not refused while
// somebody has the contact open; whoever places or releases one moves the contact's concurrency token (TouchConcurrencyToken), so it
// and a disposal of the same contact cannot both be saved.
public sealed partial class FieldContact
{
    /// <summary>The refusal of a hold that is not there to release, or whose review date is not one a hold may have.</summary>
    public const string HoldCode = "field-contact.hold";

    /// <summary>How far ahead a hold's review date may lie, in months: a hold is looked at again at least once a year.</summary>
    public const int HoldReviewMaxMonths = 12;

    /// <summary>
    /// Keeps the contact past its retention period until <paramref name="reviewOn"/>, with the reason (D19). It may have others: each
    /// stands by itself, and one that needs longer is followed by another.
    /// </summary>
    /// <param name="reviewOn">The day, on the agency's calendar, by which somebody decides again: today to twelve months ahead.</param>
    /// <param name="today">Today on the agency's calendar.</param>
    /// <returns>The hold, for the caller to store.</returns>
    public FieldContactHold PlaceHold(string reason, DateOnly reviewOn, DateOnly today, IModificationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var text = Clean(reason, ReasonMaxLength, "The reason")
            ?? throw new DomainException(ReasonRequiredCode, "Give the reason to hold this field contact.");
        if (reviewOn < today)
            throw new DomainException(HoldCode, "The hold's review date is already past.");
        if (reviewOn > today.AddMonths(HoldReviewMaxMonths))
            throw new DomainException(HoldCode, $"The hold's review date is at most {HoldReviewMaxMonths} months ahead.");

        var hold = new FieldContactHold(this, text, reviewOn, _clock.UtcNow, context.UserId);
        AddDomainEvent(new FieldContactHoldPlacedDomainEvent(Id, hold.Id, reviewOn, text, context.UserId));
        return hold;
    }

    /// <summary>
    /// Ends a hold before its review date, or closes one whose date is past, with the reason. A contact past its period that nothing else
    /// keeps expires with it.
    /// </summary>
    public void ReleaseHold(FieldContactHold hold, string reason, IModificationContext context)
    {
        ArgumentNullException.ThrowIfNull(hold);
        ArgumentNullException.ThrowIfNull(context);
        if (hold.FieldContactId != Id)
            throw new InvalidOperationException("The hold is another contact's.");
        var text = Clean(reason, ReasonMaxLength, "The reason")
            ?? throw new DomainException(ReasonRequiredCode, "Give the reason to release this hold.");
        if (hold.ReleasedAtUtc is not null)
            throw new DomainException(HoldCode, "This hold is already released.");

        hold.Release(text, _clock.UtcNow, context.UserId);
        AddDomainEvent(new FieldContactHoldReleasedDomainEvent(Id, hold.Id, text, context.UserId));
    }
}
