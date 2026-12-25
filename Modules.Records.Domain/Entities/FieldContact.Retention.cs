using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Domain.Entities;

// Holds (roadmap 1.17, D19), and what a disposal takes away (D20). A hold says nothing about what the contact says, so it needs no edit
// lock and is not refused while somebody has the contact open; whoever places or releases one moves the contact's concurrency token
// (TouchConcurrencyToken), so it and a disposal of the same contact cannot both be saved.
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

    /// <summary>
    /// When the contact was disposed of (D20): it says nothing of anybody from then on, and is shown nowhere. Only the count of what stops led
    /// to reads it (3.7, amendment A10). A state of its own, asked by name: a longer period, or a report restored later, brings nothing back.
    /// </summary>
    public DateTime? DisposedAtUtc { get; private set; }

    /// <summary>
    /// Takes away everything that says whom the contact was with, where, or at what time of day (D20), for good. What stays is its number, agency,
    /// unit, kind, reason, day and status, the codes of the actions taken, and a stop's coded answers (A10).
    /// </summary>
    /// <remarks>
    /// It raises no event: an event of the contact would name it in the audit log after its entries there were emptied, and would have its
    /// projection write a row again. <see cref="FieldContactDisposal.Confirm"/> records what was done, by the contact's number. What is kept about it
    /// in other tables is the caller's to remove (<c>IFieldContactRemoval</c>).
    /// </remarks>
    /// <param name="agencyZone">The agency's time zone, for a contact whose own is not known.</param>
    public void RemovePersonalData(DateTime nowUtc, TimeZoneInfo agencyZone)
    {
        ArgumentNullException.ThrowIfNull(agencyZone);
        if (DisposedAtUtc is not null)
            throw new DomainException(FieldContactDisposal.Code, "This field contact is already disposed of.");

        _persons.Clear();
        _vehicles.Clear();
        _links.Clear();
        foreach (var action in _actions)
            action.ForgetBasis();
        if (StopData is not null)
            StopData = StopData.WithoutText();

        LocationId = null;
        LocationDetail = null;
        LegalBasis = null;
        Narrative = null;
        ReturnReason = null;
        DeleteReason = null;

        // The day stays, by the clock it was entered with. The time does not, nor any other time that would tell it: when the contact was written,
        // submitted and reviewed.
        var zone = RecordTimeZone.Resolve(TimeZoneId, agencyZone) ?? agencyZone;
        var day = AgencyLocalTime.FromStored(ContactedAtUtc, ContactedAtOffsetMinutes, TimeZoneId) ?? AgencyLocalTime.FromUtc(ContactedAtUtc, zone);
        ContactedAtUtc = AgencyTimeZone.DayStartUtc(DateOnly.FromDateTime(day.Local), zone);
        ContactedAtOffsetMinutes = (short)zone.GetUtcOffset(ContactedAtUtc).TotalMinutes;
        EndedAtUtc = null;
        SetCreatedAudit(CreatedBy, AgencyTimeZone.DayStartUtc(DateOnly.FromDateTime(AgencyTimeZone.ToAgencyTime(CreatedAt, zone)), zone));
        SubmittedAtUtc = null;
        SubmittedByUserId = null;
        ReviewedAtUtc = null;
        ReviewedByUserId = null;
        DeletedAtUtc = null;
        DeletedBy = null;
        LockedAtUtc = null;
        LockedByUserId = null;

        DisposedAtUtc = nowUtc;
        MarkContentChanged();
    }
}
