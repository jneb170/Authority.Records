using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Items;

/// <summary>An outside party an item goes to or comes from (D7): a value of the agency's <c>EvidenceExternalParty</c> picklist, and its person as typed.</summary>
/// <param name="PersonNumber">Their organisation's staff or badge number, never a government identity document's.</param>
public sealed record EvidenceOutsidePartyInput(string PartyCode, string PersonName, string? PersonNumber = null);

/// <summary>Where a correction says an item really came from or went to: one of a storage location, an agency user or an outside party.</summary>
public sealed record EvidenceEndpointInput(Guid? LocationId = null, Guid? UserId = null, EvidenceOutsidePartyInput? Party = null);

/// <summary>
/// One custody act on up to 200 items (roadmap 1.11, D9): all or nothing, so a refusal of any item records none and names each
/// item refused with its rule's code (<see cref="EvidenceBatchRefusedException"/>). The items are named by id
/// (<paramref name="ItemIds"/>) or tag (<paramref name="Tags"/>, typed or scanned); one the caller may not see is refused as one
/// that does not exist. The events of one batch share one occurred and one recorded time.
/// </summary>
/// <remarks>
/// <para>Who may record each act (D23), checked in the handler since one request covers several:</para>
/// <list type="bullet">
/// <item><c>evidence.custody</c>: <c>Accepted</c> (into <paramref name="LocationId"/>, a storage location, with
/// <paramref name="SealIntact"/>; the values as submitted, or for one item <paramref name="Values"/> corrected), <c>Rejected</c>
/// (with the reason), <c>Moved</c>, <c>CheckedOut</c> (to an agency user, <paramref name="UserId"/>, who receives it in their own
/// session, at once when it is yourself; or to an outside party, <paramref name="Party"/>; with <paramref name="PurposeCode"/>,
/// <paramref name="DueOn"/> and for a party <paramref name="ExternalReference"/>), <c>CheckedIn</c> (with
/// <paramref name="SealIntact"/>), <c>CheckoutExtended</c> (<paramref name="DueOn"/>), <c>Recounted</c> and <c>Resealed</c> (one
/// item, <paramref name="Values"/> and a <paramref name="WitnessUserId"/> who confirms), <c>ReportedMissing</c> (with the reason)
/// and <c>Found</c>, also of an item written off.</item>
/// <item><c>evidence.intake</c>, for what the person acts on themselves holds: <c>Resubmitted</c> (a rejected item, into a drop
/// locker or to a custodian, <paramref name="UserId"/>, with its witness where the class needs one), <c>HandedOver</c> (to an
/// agency user or an outside party), <c>Withdrawn</c> (the giver of a hand-off not yet received) and <c>ReturnedFromParty</c>.</item>
/// <item><c>evidence.approve-disposition</c>: <c>MissingConfirmed</c>, by someone who did not report it (attack of 9 December 2026).</item>
/// </list>
/// <para>Receiving and witnessing are <see cref="ConfirmEvidenceActCommand"/>; a correction, a reclassification and the notes have
/// requests of their own.</para>
/// <para>An item the caller is told of by its tag alone (<see cref="EvidenceItemDto.TagOnly"/>, roadmap 1.20) is moved and checked in, as of now;
/// any other act on it, and whatever stands in the way of these two, is refused as under a legal hold, which says nothing of its state.</para>
/// </remarks>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.Change)]
public sealed record RecordCustodyEventsCommand(
    EvidenceCustodyKind Kind,
    IReadOnlyList<Guid>? ItemIds = null,
    IReadOnlyList<string>? Tags = null,
    Guid? LocationId = null,
    Guid? UserId = null,
    EvidenceOutsidePartyInput? Party = null,
    string? PurposeCode = null,
    DateOnly? DueOn = null,
    string? ExternalReference = null,
    bool? SealIntact = null,
    EvidenceValuesInput? Values = null,
    Guid? WitnessUserId = null,
    DateTime? OccurredAtUtc = null,
    string? Reason = null) : IRequest<EvidenceBatchRecorded>, IAuditSubjectSource
{
    /// <summary>The most items one batch acts on (D9).</summary>
    public const int MaxItems = 200;

    /// <summary>The items the request names by id (a tag is a code, not an id).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => AuditSubjects.ByIds(AuditSubjects.EvidenceItem, ItemIds);
}

/// <summary>
/// The person an act names confirms it, in their own session (D5, D7): the receiver of a pending checkout or hand-over records
/// receiving it, the witness of a submission, recount, reseal or destruction confirms it. <paramref name="EventId"/> is the act waiting for
/// them (the item's pending hand-off or witnessed act). A destruction is checked again as things are now, and ends the item's custody
/// (<see cref="CarryOutEvidenceDispositionCommand"/>).
/// </summary>
[RequiresPermission(Permissions.EvidenceIntake)]
[Audited(AuditKind.Change, Subject = AuditSubjects.EvidenceItem, SubjectKey = nameof(ItemId))]
public sealed record ConfirmEvidenceActCommand(Guid ItemId, Guid EventId, DateTime? OccurredAtUtc = null, string? Reason = null)
    : IRequest<EvidenceActRecorded>;

/// <summary>
/// A custodian sets an earlier event of the item aside, with the reason, and where it moved the item possibly where it really came
/// from and went to (D6). Refused for what may not be corrected (a disposal that took effect, an acceptance's values, what a second person
/// confirmed, a receipt or withdrawal, another person's hand-off) and unless the chain still replays with the correction in place;
/// when the item would be left in a location no longer in use; and when it would leave the item waiting on someone who could not
/// receive or accept it.
/// </summary>
[RequiresPermission(Permissions.EvidenceCustody)]
[Audited(AuditKind.Change, Subject = AuditSubjects.EvidenceItem, SubjectKey = nameof(ItemId))]
public sealed record CorrectCustodyEventCommand(
    Guid ItemId,
    Guid EventId,
    string Reason,
    EvidenceEndpointInput? From = null,
    EvidenceEndpointInput? To = null,
    DateTime? OccurredAtUtc = null) : IRequest<EvidenceActRecorded>;

/// <summary>
/// A custodian asks to change why the item is held, its category, class, seizure basis or pawnshop flag (D2), with the reason;
/// nothing changes until a holder of <c>evidence.approve-disposition</c> who did not ask confirms it
/// (<see cref="ConfirmReclassificationCommand"/>). The class is <paramref name="RetentionClass"/>, or without it the one the agency's
/// <c>EvidenceCategoryClasses</c> gives the new category, raised either way by the item's facts (D12: its intake copy, and the drug
/// lines its report records now), so a firearm or drugs stay at least that class. A change of class carries the item's
/// values as the new class records them (<paramref name="Values"/>: a counted amount on becoming Currency, no weight on leaving
/// Drugs; owner, 9 December 2026); without them the item's values must fit the new class.
/// </summary>
[RequiresPermission(Permissions.EvidenceCustody)]
[Audited(AuditKind.Change, Subject = AuditSubjects.EvidenceItem, SubjectKey = nameof(ItemId))]
public sealed record RequestReclassificationCommand(
    Guid ItemId,
    EvidenceCustodyReason CustodyReason,
    string CategoryCode,
    string Reason,
    string? RetentionClass = null,
    EvidenceSeizureBasis? SeizureBasis = null,
    bool? IsFromPawnshop = null,
    EvidenceValuesInput? Values = null,
    DateTime? OccurredAtUtc = null) : IRequest<EvidenceActRecorded>;

/// <summary>
/// A holder of <c>evidence.approve-disposition</c> who did not ask answers the item's pending reclassification
/// (<paramref name="RequestEventId"/>): <paramref name="Confirm"/> makes the change asked for, with the values it carries;
/// declining it needs the reason, and nothing changes (D2).
/// </summary>
[RequiresPermission(Permissions.EvidenceApproveDisposition)]
[Audited(AuditKind.Change, Subject = AuditSubjects.EvidenceItem, SubjectKey = nameof(ItemId))]
public sealed record ConfirmReclassificationCommand(Guid ItemId, Guid RequestEventId, bool Confirm, string? Reason = null,
    DateTime? OccurredAtUtc = null) : IRequest<EvidenceActRecorded>;

/// <summary>
/// Changes the item's notes (never in an event or an audit row, D4): a holder of <c>evidence.custody</c>, or its submitter, holding
/// <c>evidence.intake</c>, while it waits to be accepted (the spec's request table). Both are checked in the handler, so a role
/// given custody without intake is not stopped by the request's own permission. <paramref name="ExpectedVersion"/> is the version
/// the editor loaded; returns the new one.
/// </summary>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.Change, Subject = AuditSubjects.EvidenceItem, SubjectKey = nameof(ItemId))]
public sealed record UpdateEvidenceNotesCommand(Guid ItemId, string? Notes, long ExpectedVersion) : IRequest<long>;

/// <summary>What each act of a batch takes, and the permission it needs.</summary>
internal static class EvidenceBatchActs
{
    [Flags]
    public enum Field
    {
        None = 0,
        Location = 1,
        User = 2,
        Party = 4,
        Purpose = 8,
        Due = 16,
        Reference = 32,
        Seal = 64,
        Values = 128,
        Witness = 256,
    }

    /// <summary>The acts a batch records, with the permission each needs and the fields it takes.</summary>
    public static readonly IReadOnlyDictionary<EvidenceCustodyKind, (string Permission, Field Takes)> Acts =
        new Dictionary<EvidenceCustodyKind, (string, Field)>
        {
            [EvidenceCustodyKind.Accepted] = (Permissions.EvidenceCustody, Field.Location | Field.Seal | Field.Values),
            [EvidenceCustodyKind.Rejected] = (Permissions.EvidenceCustody, Field.None),
            [EvidenceCustodyKind.Resubmitted] = (Permissions.EvidenceIntake, Field.Location | Field.User | Field.Values | Field.Witness),
            [EvidenceCustodyKind.Moved] = (Permissions.EvidenceCustody, Field.Location),
            [EvidenceCustodyKind.CheckedOut] = (Permissions.EvidenceCustody, Field.User | Field.Party | Field.Purpose | Field.Due | Field.Reference),
            [EvidenceCustodyKind.HandedOver] = (Permissions.EvidenceIntake, Field.User | Field.Party | Field.Purpose | Field.Due | Field.Reference),
            [EvidenceCustodyKind.Withdrawn] = (Permissions.EvidenceIntake, Field.None),
            [EvidenceCustodyKind.ReturnedFromParty] = (Permissions.EvidenceIntake, Field.None),
            [EvidenceCustodyKind.CheckedIn] = (Permissions.EvidenceCustody, Field.Location | Field.Seal),
            [EvidenceCustodyKind.CheckoutExtended] = (Permissions.EvidenceCustody, Field.Due),
            [EvidenceCustodyKind.Recounted] = (Permissions.EvidenceCustody, Field.Values | Field.Witness),
            [EvidenceCustodyKind.Resealed] = (Permissions.EvidenceCustody, Field.Values | Field.Witness),
            [EvidenceCustodyKind.ReportedMissing] = (Permissions.EvidenceCustody, Field.None),
            [EvidenceCustodyKind.MissingConfirmed] = (Permissions.EvidenceApproveDisposition, Field.None),
            [EvidenceCustodyKind.Found] = (Permissions.EvidenceCustody, Field.Location),
        };

    /// <summary>
    /// The acts recorded on an item the caller is told of by its tag alone: what puts a thing that is in the room, or comes back to it, on a shelf.
    /// Neither names anybody nor takes anything out.
    /// </summary>
    public static bool TakesTagOnly(EvidenceCustodyKind kind) => kind is EvidenceCustodyKind.Moved or EvidenceCustodyKind.CheckedIn;

    /// <summary>
    /// Why such an act on such an item was refused: about the place it was to go to as it is, and anything else, which would tell what state the
    /// item is in, as the legal hold. That it is on that shelf already is what they are told of it, whatever else waits on the item.
    /// </summary>
    public static EvidenceBatchRefusal RefusedTagOnly(EvidenceItem item, EvidenceCustodyKind kind, Guid? toLocationId, DomainException refusal) =>
        kind == EvidenceCustodyKind.Moved && item.LocationId is { } shelf && shelf == toLocationId
            ? new(item.TagNumber, "evidence.move.same", "It is already in that location.")
            : refusal.Code.StartsWith("evidence.location.", StringComparison.Ordinal)
                ? new(item.TagNumber, refusal.Code, refusal.Message)
                : EvidenceItemRules.OnLegalHold(item);

    /// <summary>A time given for it is refused: whether it is before the item's last event would tell when that was.</summary>
    public const string LegalHoldTimeCode = "evidence.legal-hold.time";

    public static bool Takes(EvidenceCustodyKind kind, Field field) => Acts.TryGetValue(kind, out var act) && act.Takes.HasFlag(field);

    /// <summary>The acts recorded through a request of their own, and where.</summary>
    public static string ElsewhereMessage(EvidenceCustodyKind kind) => kind switch
    {
        EvidenceCustodyKind.Submitted => "An item is submitted by taking it into evidence.",
        EvidenceCustodyKind.WitnessConfirmed or EvidenceCustodyKind.Received => "A witness or receiver confirms through the confirmations.",
        EvidenceCustodyKind.ReclassifyRequested or EvidenceCustodyKind.ReclassifyConfirmed or EvidenceCustodyKind.ReclassifyRefused =>
            "A reclassification is asked for and answered on the item.",
        EvidenceCustodyKind.Corrected => "A correction is recorded on the item.",
        _ when EvidenceDisposals.CarriesOut(kind) => "A disposition is carried out on its request, once approved.",
        _ => "That is not a custody act a batch records.",
    };
}

public sealed class EvidenceOutsidePartyInputValidator : AbstractValidator<EvidenceOutsidePartyInput>
{
    public EvidenceOutsidePartyInputValidator()
    {
        RuleFor(p => p.PartyCode).NotEmpty().MaximumLength(EvidenceCustodyEvent.CodeMaxLength);
        RuleFor(p => p.PersonName).NotEmpty().MaximumLength(EvidenceCustodyEvent.NameMaxLength);
        RuleFor(p => p.PersonNumber).MaximumLength(EvidenceCustodyEvent.NumberMaxLength);
    }
}

public sealed class RecordCustodyEventsValidator : AbstractValidator<RecordCustodyEventsCommand>
{
    public RecordCustodyEventsValidator()
    {
        RuleFor(c => c.Kind).Must(k => EvidenceBatchActs.Acts.ContainsKey(k)).WithMessage(c => EvidenceBatchActs.ElsewhereMessage(c.Kind));
        RuleFor(c => ItemCount(c)).InclusiveBetween(1, RecordCustodyEventsCommand.MaxItems)
            .OverridePropertyName(nameof(RecordCustodyEventsCommand.ItemIds))
            .WithMessage($"Name 1 to {RecordCustodyEventsCommand.MaxItems} items, by id or tag.");
        RuleForEach(c => c.ItemIds).NotEmpty();
        RuleForEach(c => c.Tags).Must(t => EvidenceTags.NormalizePrePrinted(t) is not null)
            .WithMessage($"A tag is {EvidenceTags.MinLength} to {EvidenceTags.MaxLength} letters, digits and dashes.");

        // What each act takes, and nothing it does not, so a field sent to the wrong act is never silently dropped.
        NotTaken(c => c.LocationId is not null, EvidenceBatchActs.Field.Location, nameof(RecordCustodyEventsCommand.LocationId));
        NotTaken(c => c.UserId is not null, EvidenceBatchActs.Field.User, nameof(RecordCustodyEventsCommand.UserId));
        NotTaken(c => c.Party is not null, EvidenceBatchActs.Field.Party, nameof(RecordCustodyEventsCommand.Party));
        NotTaken(c => c.PurposeCode is not null, EvidenceBatchActs.Field.Purpose, nameof(RecordCustodyEventsCommand.PurposeCode));
        NotTaken(c => c.DueOn is not null, EvidenceBatchActs.Field.Due, nameof(RecordCustodyEventsCommand.DueOn));
        NotTaken(c => c.ExternalReference is not null, EvidenceBatchActs.Field.Reference, nameof(RecordCustodyEventsCommand.ExternalReference));
        NotTaken(c => c.SealIntact is not null, EvidenceBatchActs.Field.Seal, nameof(RecordCustodyEventsCommand.SealIntact));
        NotTaken(c => c.Values is not null, EvidenceBatchActs.Field.Values, nameof(RecordCustodyEventsCommand.Values));
        NotTaken(c => c.WitnessUserId is not null, EvidenceBatchActs.Field.Witness, nameof(RecordCustodyEventsCommand.WitnessUserId));

        RuleFor(c => c.LocationId).NotNull()
            .When(c => c.Kind is EvidenceCustodyKind.Accepted or EvidenceCustodyKind.Moved or EvidenceCustodyKind.CheckedIn or EvidenceCustodyKind.Found)
            .WithMessage("Choose the storage location.");
        RuleFor(c => c).Must(c => (c.LocationId is not null) != (c.UserId is not null))
            .When(c => c.Kind == EvidenceCustodyKind.Resubmitted)
            .OverridePropertyName(nameof(RecordCustodyEventsCommand.LocationId))
            .WithMessage("Submit it again into a temporary location or to a custodian: one of them.");
        RuleFor(c => c).Must(c => (c.UserId is not null) != (c.Party is not null))
            .When(c => c.Kind is EvidenceCustodyKind.CheckedOut or EvidenceCustodyKind.HandedOver)
            .OverridePropertyName(nameof(RecordCustodyEventsCommand.UserId))
            .WithMessage("It goes to an agency user or an outside party: one of them.");
        RuleFor(c => c.PurposeCode).NotEmpty().When(c => c.Kind == EvidenceCustodyKind.CheckedOut).WithMessage("Choose the purpose of the checkout.");
        RuleFor(c => c.PurposeCode).MaximumLength(EvidenceCustodyEvent.CodeMaxLength);
        RuleFor(c => c.DueOn).NotNull()
            .When(c => c.Kind is EvidenceCustodyKind.CheckedOut or EvidenceCustodyKind.CheckoutExtended
                       || (c.Kind == EvidenceCustodyKind.HandedOver && c.Party is not null))
            .WithMessage("Give the date it is due back.");
        RuleFor(c => c.DueOn).Null().When(c => c.Kind == EvidenceCustodyKind.HandedOver && c.UserId is not null)
            .WithMessage("A hand-over to an agency user keeps the checkout's due date.");
        RuleFor(c => c.PurposeCode).Null().When(c => c.Kind == EvidenceCustodyKind.HandedOver && c.UserId is not null)
            .WithMessage("A hand-over to an agency user keeps the checkout's purpose.");
        RuleFor(c => c.ExternalReference).Null().When(c => c.UserId is not null)
            .WithMessage("The party's reference is recorded only for an outside party.");
        RuleFor(c => c.ExternalReference).MaximumLength(EvidenceCustodyEvent.ExternalReferenceMaxLength);
        RuleFor(c => c.Party!).SetValidator(new EvidenceOutsidePartyInputValidator()).When(c => c.Party is not null);
        RuleFor(c => c.SealIntact).NotNull().When(c => c.Kind is EvidenceCustodyKind.Accepted or EvidenceCustodyKind.CheckedIn)
            .WithMessage("Say whether the seal was intact.");
        RuleFor(c => c.Values).NotNull().When(c => c.Kind is EvidenceCustodyKind.Recounted or EvidenceCustodyKind.Resealed)
            .WithMessage("Record the new values.");
        RuleFor(c => c.Values!).SetValidator(new EvidenceValuesInputValidator()).When(c => c.Values is not null);
        RuleFor(c => ItemCount(c)).Equal(1)
            .When(c => c.Values is not null || c.Kind is EvidenceCustodyKind.Recounted or EvidenceCustodyKind.Resealed)
            .OverridePropertyName(nameof(RecordCustodyEventsCommand.Values))
            .WithMessage("Values are counted for one item at a time.");
        RuleFor(c => c.WitnessUserId).NotNull().When(c => c.Kind is EvidenceCustodyKind.Recounted or EvidenceCustodyKind.Resealed)
            .WithMessage("Name the witness who confirms it.");
        RuleFor(c => c.Reason).NotEmpty()
            .When(c => c.Kind is EvidenceCustodyKind.Rejected or EvidenceCustodyKind.ReportedMissing)
            .WithMessage("Give the reason.");
        this.AddActRules(c => c.OccurredAtUtc, c => c.Reason);
    }

    private static int ItemCount(RecordCustodyEventsCommand c) => (c.ItemIds?.Count ?? 0) + (c.Tags?.Count ?? 0);

    private void NotTaken(Func<RecordCustodyEventsCommand, bool> given, EvidenceBatchActs.Field field, string name) =>
        RuleFor(c => c).Must(c => !given(c) || EvidenceBatchActs.Takes(c.Kind, field))
            .When(c => EvidenceBatchActs.Acts.ContainsKey(c.Kind))
            .OverridePropertyName(name)
            .WithMessage(c => $"{c.Kind} does not take {name}.");
}

public sealed class ConfirmEvidenceActValidator : AbstractValidator<ConfirmEvidenceActCommand>
{
    public ConfirmEvidenceActValidator()
    {
        RuleFor(c => c.ItemId).NotEmpty();
        RuleFor(c => c.EventId).NotEmpty();
        this.AddActRules(c => c.OccurredAtUtc, c => c.Reason);
    }
}

public sealed class EvidenceEndpointInputValidator : AbstractValidator<EvidenceEndpointInput>
{
    public EvidenceEndpointInputValidator()
    {
        RuleFor(e => e).Must(e => (e.LocationId is not null ? 1 : 0) + (e.UserId is not null ? 1 : 0) + (e.Party is not null ? 1 : 0) == 1)
            .WithMessage("Name a storage location, an agency user or an outside party: one of them.");
        RuleFor(e => e.Party!).SetValidator(new EvidenceOutsidePartyInputValidator()).When(e => e.Party is not null);
    }
}

public sealed class CorrectCustodyEventValidator : AbstractValidator<CorrectCustodyEventCommand>
{
    public CorrectCustodyEventValidator()
    {
        RuleFor(c => c.ItemId).NotEmpty();
        RuleFor(c => c.EventId).NotEmpty();
        RuleFor(c => c.Reason).NotEmpty().WithMessage("Say why the event is corrected.");
        RuleFor(c => c.From!).SetValidator(new EvidenceEndpointInputValidator()).When(c => c.From is not null);
        RuleFor(c => c.To!).SetValidator(new EvidenceEndpointInputValidator()).When(c => c.To is not null);
        this.AddActRules(c => c.OccurredAtUtc, c => c.Reason);
    }
}

public sealed class RequestReclassificationValidator : AbstractValidator<RequestReclassificationCommand>
{
    public RequestReclassificationValidator()
    {
        RuleFor(c => c.ItemId).NotEmpty();
        RuleFor(c => c.CustodyReason).IsInEnum();
        RuleFor(c => c.CategoryCode).NotEmpty().MaximumLength(EvidenceCustodyEvent.CodeMaxLength);
        RuleFor(c => c.RetentionClass).Must(c => EvidenceRetentionClasses.Find(c) is not null).When(c => c.RetentionClass is not null)
            .WithMessage($"The class is one of {string.Join(", ", EvidenceRetentionClasses.All)}.");
        RuleFor(c => c.SeizureBasis).IsInEnum().When(c => c.SeizureBasis is not null);
        RuleFor(c => c.Values!).SetValidator(new EvidenceValuesInputValidator()).When(c => c.Values is not null);
        RuleFor(c => c.Reason).NotEmpty().WithMessage("Say why it should be reclassified.");
        this.AddActRules(c => c.OccurredAtUtc, c => c.Reason);
    }
}

public sealed class ConfirmReclassificationValidator : AbstractValidator<ConfirmReclassificationCommand>
{
    public ConfirmReclassificationValidator()
    {
        RuleFor(c => c.ItemId).NotEmpty();
        RuleFor(c => c.RequestEventId).NotEmpty();
        RuleFor(c => c.Reason).NotEmpty().When(c => !c.Confirm).WithMessage("Say why the reclassification is declined.");
        this.AddActRules(c => c.OccurredAtUtc, c => c.Reason);
    }
}

public sealed class UpdateEvidenceNotesValidator : AbstractValidator<UpdateEvidenceNotesCommand>
{
    public UpdateEvidenceNotesValidator()
    {
        RuleFor(c => c.ItemId).NotEmpty();
        RuleFor(c => c.Notes).MaximumLength(EvidenceItem.NotesMaxLength);
        RuleFor(c => c.ExpectedVersion).GreaterThanOrEqualTo(0);
    }
}

public sealed class RecordCustodyEventsHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IUserLookupService userNames,
    IUserDirectory directory,
    IAgencyRolePermissions roles,
    IUserRecordAccess userAccess,
    IAgencyTimeZoneProvider timeZones) : IRequestHandler<RecordCustodyEventsCommand, EvidenceBatchRecorded>
{
    public async Task<EvidenceBatchRecorded> Handle(RecordCustodyEventsCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var (permission, _) = EvidenceBatchActs.Acts[request.Kind];
        if (!currentUser.HasPermission(permission))
            throw new UnauthorizedAccessException($"Recording {request.Kind} needs {permission}.");

        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        var act = new EvidenceAct(actor, DateTime.UtcNow, EvidenceItemRules.OccurredUtc(request.OccurredAtUtc), request.Reason);
        var occurred = act.OccurredAtUtc ?? act.NowUtc;
        var (named, refusals, tagOnly) = await EvidenceItemRules.NamedAsync(
            db, agencyId, request.ItemIds, request.Tags, EvidenceBatchActs.TakesTagOnly(request.Kind), cancellationToken);

        // What every item's act shares, checked once: a refusal here is the request's, not an item's.
        var people = new EvidencePeople(db, directory, roles, userAccess, agencyId);
        EvidencePlace? place = null;
        if (request.LocationId is { } locationId)
            (_, place) = await EvidenceItemRules.PlaceAsync(db, agencyId, locationId, cancellationToken);
        EvidencePerson? user = null;
        if (request.UserId is { } userId)
            user = userId == actor.UserId && request.Kind == EvidenceCustodyKind.CheckedOut
                ? actor // a custodian checking an item out to themselves has it at once (1.11 PR 3a-1)
                : await people.NamedAsync(userId,
                    request.Kind == EvidenceCustodyKind.Resubmitted ? EvidenceNamedRole.Custodian : EvidenceNamedRole.Receiver,
                    actor.UserId, cancellationToken);
        var party = request.Party is { } partyInput ? await EvidenceItemRules.PartyAsync(db, agencyId, partyInput, active: true, cancellationToken) : null;
        var purpose = request.PurposeCode is null ? null
            : await EvidenceItemRules.PicklistCodeAsync(db, agencyId, PicklistTypes.EvidenceCheckoutPurpose, request.PurposeCode,
                "evidence.checkout.purpose", "Choose the purpose from the agency's list.", cancellationToken);
        DateOnly? due = request.DueOn is null ? null : EvidenceItemRules.CheckedDue(timeZones, agencyId, request.DueOn, occurred);
        var witness = request.WitnessUserId is { } witnessId
            ? await people.NamedAsync(witnessId, EvidenceNamedRole.Witness, actor.UserId, cancellationToken)
            : null;
        var values = request.Values?.ToPackage();
        if (values?.PackagingCode is { } packaging)
            values = values with
            {
                PackagingCode = await EvidenceItemRules.PicklistCodeAsync(db, agencyId, PicklistTypes.EvidencePackaging, packaging,
                    "evidence.packaging", "Choose the packaging from the agency's list.", cancellationToken),
            };
        var witnessClasses = request.Kind == EvidenceCustodyKind.Resubmitted
            ? EvidenceIntakeWitness.FromSetting((await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).Effective(ConfigurationKeys.EvidenceIntakeWitness))
            : [];

        var recorded = new List<(EvidenceItem Item, Guid? LocationBefore, EvidenceCustodyEvent Event)>();
        var seenRefused = tagOnly.Keys.Except(named.Select(i => i.Id)).ToList();
        foreach (var item in named)
        {
            var before = item.LocationId;
            try
            {
                if (request.OccurredAtUtc is not null && tagOnly.ContainsKey(item.Id))
                {
                    refusals.Add(new EvidenceBatchRefusal(item.TagNumber, EvidenceBatchActs.LegalHoldTimeCode,
                        "The item is under a legal hold, so this is recorded as happening now. Leave the time out."));
                    seenRefused.Add(item.Id);
                    continue;
                }
                // A rejection sends the item back to its submitter, who alone can submit it again: refused when they cannot act on
                // it (inactive, without the permissions, or unable to see an item from a restricted report), rather than leaving it
                // with no one to take it on.
                if (request.Kind == EvidenceCustodyKind.Rejected && item.SubmittedByUserId != actor.UserId)
                    await people.EnsureCanSeeAsync(
                        await people.NamedAsync(item.SubmittedByUserId, EvidenceNamedRole.Submitter, actor.UserId, cancellationToken),
                        EvidenceNamedRole.Submitter, item.OwnerId, cancellationToken);
                // A person the act names (the receiver, the custodian a resubmission goes to, a witness) sees this item (D24).
                if (user is not null && user.UserId != actor.UserId)
                    await people.EnsureCanSeeAsync(user,
                        request.Kind == EvidenceCustodyKind.Resubmitted ? EvidenceNamedRole.Custodian : EvidenceNamedRole.Receiver,
                        item.OwnerId, cancellationToken);
                if (witness is not null)
                    await people.EnsureCanSeeAsync(witness, EvidenceNamedRole.Witness, item.OwnerId, cancellationToken);
                var e = request.Kind switch
                {
                    EvidenceCustodyKind.Accepted => item.Accept(place!, values ?? item.Package, request.SealIntact!.Value, act),
                    EvidenceCustodyKind.Rejected => item.Reject(act),
                    EvidenceCustodyKind.Resubmitted => item.Resubmit(
                        place is not null ? EvidenceDropOff.IntoLocation(place) : EvidenceDropOff.ToCustodian(user!),
                        values ?? item.Package,
                        witness ?? (witnessClasses.Contains(item.RetentionClass)
                            ? throw new DomainException("evidence.witness.required", "The item's class is submitted before a witness: name the second person present.")
                            : (EvidencePerson?)null),
                        act),
                    EvidenceCustodyKind.Moved => item.Move(place!, act),
                    EvidenceCustodyKind.CheckedOut => user is not null
                        ? item.CheckOut(user, purpose!, due!.Value, act)
                        : item.CheckOut(party!, purpose!, due!.Value, request.ExternalReference, act),
                    EvidenceCustodyKind.HandedOver => user is not null
                        ? item.HandOver(user, act)
                        : item.HandOver(party!, purpose, due!.Value, request.ExternalReference, act),
                    EvidenceCustodyKind.Withdrawn => item.Withdraw(await PendingAsync(item, item.PendingHandOffEventId,
                        "evidence.withdraw.status", "No hand-off is waiting to be withdrawn.", cancellationToken), act),
                    EvidenceCustodyKind.ReturnedFromParty => item.ReturnFromParty(act),
                    EvidenceCustodyKind.CheckedIn => item.CheckIn(place!, request.SealIntact!.Value, act),
                    EvidenceCustodyKind.CheckoutExtended => item.ExtendCheckout(due!.Value, act),
                    EvidenceCustodyKind.Recounted => item.Recount(values!, witness!, act),
                    EvidenceCustodyKind.Resealed => item.Reseal(values!, witness!, act),
                    EvidenceCustodyKind.ReportedMissing => item.ReportMissing(act),
                    EvidenceCustodyKind.MissingConfirmed => item.ConfirmMissing(await PendingAsync(item, item.PendingMissingEventId,
                        "evidence.missing.nothing", "No missing report of this item waits for confirmation.", cancellationToken), act),
                    EvidenceCustodyKind.Found => await FoundAsync(item, place!, act, cancellationToken),
                    _ => throw new DomainException("evidence.batch.kind", EvidenceBatchActs.ElsewhereMessage(request.Kind)),
                };
                recorded.Add((item, before, e));
            }
            catch (DomainException refusal)
            {
                refusals.Add(tagOnly.ContainsKey(item.Id)
                    ? EvidenceBatchActs.RefusedTagOnly(item, request.Kind, request.LocationId, refusal)
                    : new EvidenceBatchRefusal(item.TagNumber, refusal.Code, refusal.Message));
                seenRefused.Add(item.Id);
            }
        }

        if (refusals.Count > 0)
            throw new EvidenceBatchRefusedException(refusals, seenRefused);

        foreach (var (_, _, e) in recorded)
            db.EvidenceCustodyEvents.Add(e);
        await EvidenceItemRules.TouchLocationsAsync(db, agencyId, recorded.Select(r => (r.Item, r.LocationBefore)), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new EvidenceBatchRecorded(recorded
            .Select(r => new EvidenceActRecorded(r.Item.Id, r.Item.TagNumber, r.Event.Id, tagOnly.ContainsKey(r.Item.Id) ? null : r.Event.Sequence, r.Event.Kind,
                tagOnly.ContainsKey(r.Item.Id) ? null : r.Item.Version))
            .ToList());
    }

    private async Task<EvidenceCustodyEvent> FoundAsync(EvidenceItem item, EvidencePlace into, EvidenceAct act, CancellationToken cancellationToken)
    {
        // Any other disposal is final, which the item says itself.
        if (item.Status == EvidenceStatus.Disposed && item.DisposedKind == nameof(EvidenceCustodyKind.WrittenOff))
            await EvidenceReportGuard.EnsureMayBeHeldAgainAsync(db, item, cancellationToken);
        return item.Found(into, act);
    }

    private async Task<EvidenceCustodyEvent> PendingAsync(EvidenceItem item, Guid? pending, string code, string message,
        CancellationToken cancellationToken) =>
        pending is { } eventId
            ? await EvidenceItemRules.EventAsync(db, item, eventId, cancellationToken)
            : throw new DomainException(code, message);

}

public sealed class ConfirmEvidenceActHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IUserLookupService userNames,
    IAgencyTimeZoneProvider timeZones) : IRequestHandler<ConfirmEvidenceActCommand, EvidenceActRecorded>
{
    public async Task<EvidenceActRecorded> Handle(ConfirmEvidenceActCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var item = await EvidenceItemRules.FindAsync(db, agencyId, request.ItemId, cancellationToken);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        var act = new EvidenceAct(actor, DateTime.UtcNow, EvidenceItemRules.OccurredUtc(request.OccurredAtUtc), request.Reason);
        var before = item.LocationId;
        var waiting = await EvidenceItemRules.EventAsync(db, item, request.EventId, cancellationToken);
        var destruction = waiting.Id == item.PendingWitnessEventId && item.AwaitsDestructionWitness
            ? await EvidenceDestructionConfirmation.ReadAsync(db, currentUser, timeZones, agencyId, item, waiting, cancellationToken)
            : null;
        // A submission handed to a custodian is both the item's pending hand-off and, with a witness, its witnessed act: the
        // witness confirms it here, and the custodian answers it by accepting or rejecting it, not by receiving it.
        var e = waiting.Id == item.PendingWitnessEventId ? item.ConfirmWitness(waiting, act)
            : waiting.Id == item.PendingHandOffEventId ? item.Receive(waiting, act)
            : throw new DomainException("evidence.answer.nothing", "That is not what this item is waiting for.");
        destruction?.CarryOut(waiting, e, act.NowUtc);
        db.EvidenceCustodyEvents.Add(e);
        await EvidenceItemRules.TouchLocationsAsync(db, agencyId, [(item, before)], cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new EvidenceActRecorded(item.Id, item.TagNumber, e.Id, e.Sequence, e.Kind, item.Version);
    }
}

public sealed class CorrectCustodyEventHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IUserLookupService userNames,
    IUserDirectory directory,
    IAgencyRolePermissions roles,
    IUserRecordAccess userAccess) : IRequestHandler<CorrectCustodyEventCommand, EvidenceActRecorded>
{
    public async Task<EvidenceActRecorded> Handle(CorrectCustodyEventCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var item = await EvidenceItemRules.FindAsync(db, agencyId, request.ItemId, cancellationToken);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        var people = new EvidencePeople(db, directory, roles, userAccess, agencyId);
        var from = request.From is null ? null : await EndpointAsync(agencyId, request.From, people, actor, asDestination: false, cancellationToken);
        var to = request.To is null ? null : await EndpointAsync(agencyId, request.To, people, actor, asDestination: true, cancellationToken);
        var chain = await EvidenceItemRules.ChainAsync(db, agencyId, item.Id, cancellationToken);
        var before = item.LocationId;
        var waitingBefore = item.PendingReceiverUserId;

        var e = item.Correct(chain, request.EventId, from, to,
            new EvidenceAct(actor, DateTime.UtcNow, EvidenceItemRules.OccurredUtc(request.OccurredAtUtc), request.Reason));
        // A correction of a hand-off still waiting (a submission to a custodian, a checkout or hand-over to someone) leaves the item
        // waiting on whoever it names: they must be able to act on it, as the act itself asks (attack of 9 December 2026, D24).
        if (item.PendingReceiverUserId is { } waiting && waiting != waitingBefore && waiting != actor.UserId)
        {
            var role = item.Status == EvidenceStatus.Submitted ? EvidenceNamedRole.Custodian : EvidenceNamedRole.Receiver;
            await people.EnsureCanSeeAsync(await people.NamedAsync(waiting, role, actor.UserId, cancellationToken), role, item.OwnerId,
                cancellationToken);
        }
        db.EvidenceCustodyEvents.Add(e);
        await EvidenceItemRules.TouchLocationsAsync(db, agencyId, [(item, before)], cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new EvidenceActRecorded(item.Id, item.TagNumber, e.Id, e.Sequence, e.Kind, item.Version);
    }

    /// <summary>
    /// Where a correction says the item came from or went to. A destination location is one in use (the aggregate refuses another);
    /// where it came from is history, so any of the agency's locations, users and parties.
    /// </summary>
    private async Task<EvidenceEndpoint> EndpointAsync(Guid agencyId, EvidenceEndpointInput input, EvidencePeople people, EvidencePerson actor,
        bool asDestination, CancellationToken cancellationToken)
    {
        if (input.LocationId is { } locationId)
        {
            var (_, place) = await EvidenceItemRules.PlaceAsync(db, agencyId, locationId, cancellationToken);
            return asDestination ? EvidenceEndpoint.At(place) : EvidenceEndpoint.At(place.Ref);
        }
        if (input.UserId is { } userId)
            return EvidenceEndpoint.With(userId == actor.UserId ? actor : await people.NamedAsync(userId, EvidenceNamedRole.History, actor.UserId, cancellationToken));
        return EvidenceEndpoint.With(await EvidenceItemRules.PartyAsync(db, agencyId, input.Party!, active: false, cancellationToken));
    }
}

public sealed class RequestReclassificationHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IUserLookupService userNames) : IRequestHandler<RequestReclassificationCommand, EvidenceActRecorded>
{
    public async Task<EvidenceActRecorded> Handle(RequestReclassificationCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var item = await EvidenceItemRules.FindAsync(db, agencyId, request.ItemId, cancellationToken);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var category = await EvidenceItemRules.PicklistCodeAsync(db, agencyId, PicklistTypes.EvidenceCategory, request.CategoryCode,
            "evidence.category", "Choose the item's category from the agency's evidence categories.", cancellationToken);

        var retentionClass = await ClassOfAsync(item, settings, category, EvidenceRetentionClasses.Find(request.RetentionClass), cancellationToken);
        var recordedStolen = (await EvidenceStolenProperty.AmongAsync(db, agencyId, [item.PropertyItemId], cancellationToken)).Count > 0;

        var e = item.RequestReclassification(
            new EvidenceClassification(request.CustodyReason, category, retentionClass, request.SeizureBasis, request.IsFromPawnshop),
            EvidenceStateRules.For(settings.State, recordedStolen),
            new EvidenceAct(actor, DateTime.UtcNow, EvidenceItemRules.OccurredUtc(request.OccurredAtUtc), request.Reason),
            request.Values?.ToPackage());
        db.EvidenceCustodyEvents.Add(e);
        await db.SaveChangesAsync(cancellationToken);
        return new EvidenceActRecorded(item.Id, item.TagNumber, e.Id, e.Sequence, e.Kind, item.Version);
    }

    /// <summary>
    /// The class asked for (<paramref name="named"/>), or the one the agency's mapping gives the category, raised by the item's facts
    /// either way (D12: classes follow the item's own facts, not only a category or class someone chose): its intake copy (a
    /// firearm's code or fields, the drug code) and the drug lines the report records for it now. The approver sees the class
    /// asked for and confirms it.
    /// </summary>
    private async Task<string> ClassOfAsync(EvidenceItem item, AgencySettings settings, string category, string? named,
        CancellationToken cancellationToken)
    {
        var copy = item.IntakeCopy;
        var hasDrugLines = await db.PropertyInvolvements.AnyAsync(x => x.OwnerType == item.OwnerType && x.OwnerId == item.OwnerId
            && x.PropertyItemId == item.PropertyItemId && x.DrugLines.Any(), cancellationToken);
        return EvidenceRetentionClasses.AtIntake(named ?? EvidenceCategoryClasses.ClassOf(settings.EvidenceCategoryMapping, category), copy.PropertyDescriptionCode,
            hasFirearmFields: copy.GunTypeCode is not null || copy.GunMakeCode is not null || copy.Caliber is not null || copy.BarrelLength is not null,
            hasDrugLines);
    }
}

public sealed class ConfirmReclassificationHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IUserLookupService userNames) : IRequestHandler<ConfirmReclassificationCommand, EvidenceActRecorded>
{
    public async Task<EvidenceActRecorded> Handle(ConfirmReclassificationCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var item = await EvidenceItemRules.FindAsync(db, agencyId, request.ItemId, cancellationToken);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        var pending = await EvidenceItemRules.EventAsync(db, item, request.RequestEventId, cancellationToken);
        var act = new EvidenceAct(actor, DateTime.UtcNow, EvidenceItemRules.OccurredUtc(request.OccurredAtUtc), request.Reason);
        var e = request.Confirm ? item.ConfirmReclassification(pending, act) : item.RefuseReclassification(pending, act);
        db.EvidenceCustodyEvents.Add(e);
        await db.SaveChangesAsync(cancellationToken);
        return new EvidenceActRecorded(item.Id, item.TagNumber, e.Id, e.Sequence, e.Kind, item.Version);
    }
}

public sealed class UpdateEvidenceNotesHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser) : IRequestHandler<UpdateEvidenceNotesCommand, long>
{
    public async Task<long> Handle(UpdateEvidenceNotesCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var item = await EvidenceItemRules.FindAsync(db, agencyId, request.ItemId, cancellationToken);
        var submitterWaiting = item.SubmittedByUserId == tenant.GetUserId() && item.Status == EvidenceStatus.Submitted
                               && currentUser.HasPermission(Permissions.EvidenceIntake);
        if (!currentUser.HasPermission(Permissions.EvidenceCustody) && !submitterWaiting)
            throw new UnauthorizedAccessException("A custodian changes an item's notes; its submitter only until it is accepted.");
        EvidenceItemRules.EnsureVersion(item, request.ExpectedVersion);
        item.UpdateNotes(request.Notes);
        await db.SaveChangesAsync(cancellationToken);
        return item.Version;
    }
}
