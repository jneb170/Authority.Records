using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Entities.Evidence;

/// <summary>What a person says when placing a hold (roadmap 1.11, D11).</summary>
/// <param name="Court">The court that ordered it kept: required with its number for <see cref="EvidenceHoldReason.CourtOrder"/>, not taken otherwise.</param>
/// <param name="OrderNumber">The order's or cause number.</param>
/// <param name="Note">Why, in words: required for <see cref="EvidenceHoldReason.Other"/>.</param>
public sealed record EvidenceHoldTerms(EvidenceHoldReason Reason, string? Court, string? OrderNumber, string? Note);

/// <summary>
/// A hold someone placed on evidence (roadmap 1.11, D11): on one item, or on a report, when it covers every item of the agency on
/// that report in any role, now and later. While it is in force no disposition but keeping the item goes through
/// (<see cref="EvidenceHoldRules"/>). Inserted once and never changed or deleted (D6): it is lifted by an
/// <see cref="EvidenceHoldRelease"/> that names it. Placing one moves the concurrency token of every active item it covers, in the
/// same save (<c>EvidenceHoldTokens</c>), so a disposition completing at that moment fails and checks again (D9).
/// </summary>
public sealed class EvidenceHold : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int CourtMaxLength = CourtOrders.CourtMaxLength;
    public const int NumberMaxLength = CourtOrders.CauseNumberMaxLength;
    public const int NoteMinLength = 5;
    public const int NoteMaxLength = 500;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The item held; null for a hold on a report.</summary>
    public Guid? EvidenceItemId { get; private set; }

    /// <summary>The report whose evidence is held, an <see cref="InvolvementOwnerTypes"/> value; null for a hold on one item.</summary>
    public string? OwnerType { get; private set; }
    public Guid? OwnerId { get; private set; }

    /// <summary>One of <see cref="EvidenceHoldRules.Placeable"/>.</summary>
    public EvidenceHoldReason Reason { get; private set; }

    public string? Court { get; private set; }
    public string? OrderNumber { get; private set; }
    public string? Note { get; private set; }

    public DateTime PlacedAtUtc { get; private set; }
    public Guid PlacedByUserId { get; private set; }

    /// <summary>The name their account had then, as a custody event keeps it (owner, 9 December 2026).</summary>
    public string PlacedByName { get; private set; } = string.Empty;

    private EvidenceHold() { } // EF Core materialization: must not raise events.

    /// <summary>Holds one item. Refused once its custody has ended.</summary>
    public static EvidenceHold OnItem(EvidenceItem item, EvidenceHoldTerms terms, EvidencePerson by, DateTime nowUtc)
    {
        if (item.Status == EvidenceStatus.Disposed)
            throw new DomainException("evidence.hold.disposed", "This item's custody has ended, so it cannot be held.");
        var hold = Place(item.JurisdictionId, item.AgencyId, terms, by, nowUtc);
        hold.EvidenceItemId = item.Id;
        hold.Placed(item.TagNumber);
        return hold;
    }

    /// <summary>Holds every item of the agency on one of its reports, in any role, now and later.</summary>
    public static EvidenceHold OnReport(Guid jurisdictionId, Guid agencyId, string ownerType, Guid ownerId, EvidenceHoldTerms terms,
        EvidencePerson by, DateTime nowUtc)
    {
        if (!InvolvementOwnerTypes.IsSupported(ownerType) || ownerId == Guid.Empty)
            throw new ArgumentException("A hold is placed on an incident, arrest or citation.", nameof(ownerType));
        var hold = Place(jurisdictionId, agencyId, terms, by, nowUtc);
        hold.OwnerType = ownerType;
        hold.OwnerId = ownerId;
        hold.Placed(tagNumber: null);
        return hold;
    }

    private static EvidenceHold Place(Guid jurisdictionId, Guid agencyId, EvidenceHoldTerms terms, EvidencePerson by, DateTime nowUtc)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty)
            throw new ArgumentException("A hold belongs to an agency.");
        if (by.UserId == Guid.Empty)
            throw new UnauthorizedAccessException("Sign in to place a hold.");
        if (!EvidenceHoldRules.IsPlaceable(terms.Reason))
            throw new DomainException("evidence.hold.reason", "Choose a court order, a legal hold, the prosecutor or another reason.");

        var byOrder = terms.Reason == EvidenceHoldReason.CourtOrder;
        var court = EvidenceHoldText.Line(terms.Court, CourtMaxLength, "evidence.hold.court", "court's name");
        var number = EvidenceHoldText.Line(terms.OrderNumber, NumberMaxLength, "evidence.hold.order-number", "order number");
        var note = EvidenceHoldText.Words(terms.Note, "evidence.hold.note", "note");
        if (byOrder && court is null)
            throw new DomainException("evidence.hold.court", "Name the court that ordered the evidence kept.");
        if (byOrder && number is null)
            throw new DomainException("evidence.hold.order-number", "Give the order's or cause number.");
        if (!byOrder && (court is not null || number is not null))
            throw new DomainException("evidence.hold.court", "A court and an order number go with a court order.");
        if (terms.Reason == EvidenceHoldReason.Other && note is null)
            throw new DomainException("evidence.hold.note", $"Say why the evidence is held, in at least {NoteMinLength} characters.");

        return new EvidenceHold
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Reason = terms.Reason,
            Court = court,
            OrderNumber = number,
            Note = note,
            PlacedAtUtc = nowUtc,
            PlacedByUserId = by.UserId,
            PlacedByName = by.Name,
        };
    }

    private void Placed(string? tagNumber) => AddDomainEvent(new EvidenceHoldPlacedDomainEvent(
        Id, JurisdictionId, AgencyId, Reason.ToString(), EvidenceItemId, tagNumber, OwnerType, OwnerId));
}

/// <summary>What a release ends (roadmap 1.11, D11).</summary>
public enum EvidenceHoldReleaseKind
{
    /// <summary>A hold someone placed.</summary>
    Lifted = 0,

    /// <summary>The hold a voided report gives (<see cref="EvidenceHoldReason.ReportVoided"/>).</summary>
    VoidedReport = 1,

    /// <summary>
    /// The hold a prosecution gives (<see cref="EvidenceHoldReason.ProsecutionPending"/>): the arrest, the citation, or on an incident
    /// the filings of its case. A filing sent after it starts the hold again.
    /// </summary>
    ProsecutionConcluded = 2,

    /// <summary>
    /// The holds a link between an arrest or a citation and an incident gave one item, or what its days counted from there once those were
    /// over (D12), ended with the link by someone who may release a hold (D26). Written by the save that ends the link; a link made again
    /// holds, and counts, again.
    /// </summary>
    LinkEnded = 3,
}

/// <summary>
/// A hold ended by a person (roadmap 1.11, D11): one someone placed, or one the records gave that does not end by itself, a voided
/// report's, a prosecution's or a link's. Inserted once and never changed or deleted (D6). A prosecution recorded wrongly is recorded
/// again, and the row recorded last on a report stands; evidence released too soon is held again with an <see cref="EvidenceHold"/>.
/// Whoever released a hold over an item may not approve its disposition (D15, PR 5a).
/// </summary>
public sealed class EvidenceHoldRelease : AggregateRoot, IMultiTenant, IAgencyOwned
{
    /// <summary>The earliest a prosecution is taken to have concluded: before it, the year was mistyped.</summary>
    public static readonly DateOnly EarliestConclusion = new(1950, 1, 1);

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public EvidenceHoldReleaseKind Kind { get; private set; }

    /// <summary>The hold lifted; null for a derived one. A hold is lifted once.</summary>
    public Guid? EvidenceHoldId { get; private set; }

    /// <summary>The report whose derived hold ends; null for a hold lifted.</summary>
    public string? OwnerType { get; private set; }
    public Guid? OwnerId { get; private set; }

    /// <summary>The item a link held, for <see cref="EvidenceHoldReleaseKind.LinkEnded"/>; its report may be at the link's other end.</summary>
    public Guid? EvidenceItemId { get; private set; }

    /// <summary>The releasing order's court, or the court or prosecutor's office the prosecution ended in.</summary>
    public string? Court { get; private set; }

    /// <summary>The releasing order's number, or the prosecution's cause number or reference.</summary>
    public string? Reference { get; private set; }

    /// <summary>The day the prosecution concluded, on the agency's calendar.</summary>
    public DateOnly? ProsecutionConcludedOn { get; private set; }

    /// <summary>
    /// The filings a prosecution's conclusion ends the hold of: those sent by the end of the day it concluded, on the agency's calendar,
    /// and before it was recorded. One sent later is another prosecution, whenever the conclusion was written down.
    /// </summary>
    public DateTime? CoversFilingsUntilUtc { get; private set; }

    /// <summary>
    /// Why, in words: required but for a prosecution's conclusion, which its court, reference and date explain, and an ended link, which
    /// is ended on its report, where nobody is asked.
    /// </summary>
    public string? Reason { get; private set; }

    public DateTime RecordedAtUtc { get; private set; }
    public Guid RecordedByUserId { get; private set; }
    public string RecordedByName { get; private set; } = string.Empty;

    private EvidenceHoldRelease() { } // EF Core materialization: must not raise events.

    /// <summary>Lifts a hold someone placed. One placed for a court's order needs the releasing order's court and number.</summary>
    /// <param name="tagNumber">The tag of the item it is on; null for one on a report.</param>
    public static EvidenceHoldRelease Lift(EvidenceHold hold, string? tagNumber, string? reason, string? court, string? orderNumber,
        EvidencePerson by, DateTime nowUtc)
    {
        var release = New(hold.JurisdictionId, hold.AgencyId, EvidenceHoldReleaseKind.Lifted, by, nowUtc);
        release.EvidenceHoldId = hold.Id;
        release.Reason = RequiredReason(reason, "Say why the hold is lifted");
        release.Court = EvidenceHoldText.Line(court, EvidenceHold.CourtMaxLength, "evidence.hold.court", "court's name");
        release.Reference = EvidenceHoldText.Line(orderNumber, EvidenceHold.NumberMaxLength, "evidence.hold.order-number", "order number");
        if (hold.Reason == EvidenceHoldReason.CourtOrder)
        {
            if (release.Court is null)
                throw new DomainException("evidence.hold.court", "Name the court whose order releases the evidence.");
            if (release.Reference is null)
                throw new DomainException("evidence.hold.order-number", "Give the number of the order that releases the evidence.");
        }
        else if (release.Court is not null || release.Reference is not null)
        {
            throw new DomainException("evidence.hold.court", "A releasing order goes with a hold placed for a court's order.");
        }
        release.AddDomainEvent(new EvidenceHoldLiftedDomainEvent(hold.Id, hold.JurisdictionId, hold.AgencyId, release.Id,
            hold.Reason.ToString(), hold.EvidenceItemId, tagNumber, hold.OwnerType, hold.OwnerId));
        return release;
    }

    /// <summary>Releases the evidence of a report that was voided. The caller has checked that it is.</summary>
    public static EvidenceHoldRelease OfVoidedReport(Guid jurisdictionId, Guid agencyId, string ownerType, Guid ownerId, string? reason,
        EvidencePerson by, DateTime nowUtc)
    {
        var release = OnReport(jurisdictionId, agencyId, EvidenceHoldReleaseKind.VoidedReport, ownerType, ownerId, by, nowUtc);
        release.Reason = RequiredReason(reason, "Say why the voided report's evidence is released");
        release.Released();
        return release;
    }

    /// <summary>
    /// Records that the prosecution a report leads to has concluded. The caller has checked that there is one.
    /// </summary>
    /// <param name="court">The court, or the prosecutor's office that declined it.</param>
    /// <param name="today">The agency's date now: a conclusion is never in the future.</param>
    /// <param name="dayEndUtc">When the day it concluded ended, in the agency's time zone (<see cref="CoversFilingsUntilUtc"/>).</param>
    public static EvidenceHoldRelease OfProsecution(Guid jurisdictionId, Guid agencyId, string ownerType, Guid ownerId, string? court,
        string? reference, DateOnly concludedOn, string? note, EvidencePerson by, DateTime nowUtc, DateOnly today, DateTime dayEndUtc)
    {
        var release = OnReport(jurisdictionId, agencyId, EvidenceHoldReleaseKind.ProsecutionConcluded, ownerType, ownerId, by, nowUtc);
        release.Court = EvidenceHoldText.Line(court, EvidenceHold.CourtMaxLength, "evidence.hold.court", "court's name")
            ?? throw new DomainException("evidence.hold.court", "Name the court, or the prosecutor's office that declined the case.");
        release.Reference = EvidenceHoldText.Line(reference, EvidenceHold.NumberMaxLength, "evidence.hold.reference", "reference")
            ?? throw new DomainException("evidence.hold.reference", "Give the cause number, or the prosecutor's reference.");
        if (ConclusionProblem(concludedOn, today) is { } problem)
            throw new DomainException("evidence.hold.concluded-on", problem);
        release.ProsecutionConcludedOn = concludedOn;
        release.CoversFilingsUntilUtc = dayEndUtc < nowUtc ? dayEndUtc : nowUtc;
        release.Reason = EvidenceHoldText.Words(note, "evidence.hold.reason", "note");
        release.Released();
        return release;
    }

    /// <summary>Records that a report's hold on one item ended with the link that carried it.</summary>
    /// <param name="ownerType">The report whose hold it was, at the other end of the link from the one that lists the item.</param>
    public static EvidenceHoldRelease OfEndedLink(Guid jurisdictionId, Guid agencyId, Guid evidenceItemId, string ownerType, Guid ownerId,
        EvidencePerson by, DateTime nowUtc)
    {
        if (evidenceItemId == Guid.Empty)
            throw new ArgumentException("An ended link names the item it held.", nameof(evidenceItemId));
        var release = OnReport(jurisdictionId, agencyId, EvidenceHoldReleaseKind.LinkEnded, ownerType, ownerId, by, nowUtc);
        release.EvidenceItemId = evidenceItemId;
        release.Released();
        return release;
    }

    /// <summary>What is wrong with the day a prosecution concluded, or null.</summary>
    public static string? ConclusionProblem(DateOnly concludedOn, DateOnly today) =>
        concludedOn > today ? "The prosecution cannot have concluded in the future."
        : concludedOn < EarliestConclusion ? "Check the year the prosecution concluded."
        : null;

    private static EvidenceHoldRelease OnReport(Guid jurisdictionId, Guid agencyId, EvidenceHoldReleaseKind kind, string ownerType,
        Guid ownerId, EvidencePerson by, DateTime nowUtc)
    {
        if (!InvolvementOwnerTypes.IsSupported(ownerType) || ownerId == Guid.Empty)
            throw new ArgumentException("A release names an incident, arrest or citation.", nameof(ownerType));
        var release = New(jurisdictionId, agencyId, kind, by, nowUtc);
        release.OwnerType = ownerType;
        release.OwnerId = ownerId;
        return release;
    }

    private static EvidenceHoldRelease New(Guid jurisdictionId, Guid agencyId, EvidenceHoldReleaseKind kind, EvidencePerson by, DateTime nowUtc)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty)
            throw new ArgumentException("A release belongs to an agency.");
        if (by.UserId == Guid.Empty)
            throw new UnauthorizedAccessException("Sign in to release a hold.");
        return new EvidenceHoldRelease
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Kind = kind,
            RecordedAtUtc = nowUtc,
            RecordedByUserId = by.UserId,
            RecordedByName = by.Name,
        };
    }

    private void Released() => AddDomainEvent(new EvidenceDerivedHoldReleasedDomainEvent(
        Id, JurisdictionId, AgencyId, Kind.ToString(), OwnerType!, OwnerId!.Value));

    private static string RequiredReason(string? reason, string ask) =>
        EvidenceHoldText.Words(reason, "evidence.hold.reason", "reason")
        ?? throw new DomainException("evidence.hold.reason", $"{ask}, in at least {EvidenceHold.NoteMinLength} characters.");
}

/// <summary>What may be typed on a hold or its release, asked by the validators too so a refusal lands on its field.</summary>
public static class EvidenceHoldText
{
    /// <summary>What is wrong with one line of text (a court, a number), or null; nothing typed is not wrong here.</summary>
    public static string? LineProblem(string? text, int maxLength, string what) => text?.Trim() switch
    {
        null or "" => null,
        { } t when t.Length > maxLength => $"The {what} cannot be longer than {maxLength} characters.",
        { } t when Attachment.HasControlCharacter(t, multiLine: false) =>
            $"The {what} cannot hold tabs, line breaks, control characters or text-direction marks.",
        { } t when !t.Any(char.IsLetterOrDigit) => $"The {what} needs a letter or a digit.",
        _ => null,
    };

    /// <summary>What is wrong with a reason or a note, or null; nothing typed is not wrong here.</summary>
    public static string? WordsProblem(string? text, string what) => text?.Trim() switch
    {
        null or "" => null,
        { Length: < EvidenceHold.NoteMinLength } => $"The {what} needs at least {EvidenceHold.NoteMinLength} characters.",
        { Length: > EvidenceHold.NoteMaxLength } => $"The {what} cannot be longer than {EvidenceHold.NoteMaxLength} characters.",
        { } t when Attachment.HasControlCharacter(t, multiLine: true) => $"The {what} cannot hold control characters or text-direction marks.",
        _ => null,
    };

    internal static string? Line(string? text, int maxLength, string code, string what) =>
        LineProblem(text, maxLength, what) is { } problem ? throw new DomainException(code, problem) : Trimmed(text);

    internal static string? Words(string? text, string code, string what) =>
        WordsProblem(text, what) is { } problem ? throw new DomainException(code, problem) : Trimmed(text);

    private static string? Trimmed(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
