using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Scopes;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Dispositions;

/// <summary>
/// Asks to dispose of evidence, or to keep it (roadmap 1.11, D14): one kind, up to 500 items named by id or tag. All or nothing: each item
/// is checked against its state, holds, retention and what the law asks, and a refusal of any records none and names each item refused
/// (<see cref="EvidenceBatchRefusedException"/>), one already on another open request included. It moves nothing: the items wait for their
/// sign-offs and an approval. A return with nobody named goes back to the one owner the items' reports record, where the caller sees them there (D17).
/// </summary>
[RequiresPermission(Permissions.EvidenceCustody)]
[Audited(AuditKind.Change)]
public sealed record RequestEvidenceDispositionCommand(
    EvidenceDispositionKind Kind,
    [property: AuditRedact(AuditMask.Omit)] EvidenceDispositionTerms Terms,
    IReadOnlyList<Guid>? ItemIds = null,
    IReadOnlyList<string>? Tags = null) : IRequest<EvidenceDispositionOpened>, IRateLimitedCommand, IAuditSubjectSource
{
    /// <summary>The items named by id (a tag is a code, not an id).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => AuditSubjects.ByIds(AuditSubjects.EvidenceItem, ItemIds);
}

/// <summary>
/// Changes what a request asks for, but not its kind, and puts more items on it (D14). A change of the terms sets every sign-off and
/// approval aside. Items are added only while nobody has signed off or decided. By someone who sees all of the request.
/// </summary>
/// <param name="TermsVersion">The version the caller read: refused when another has come since.</param>
[RequiresPermission(Permissions.EvidenceCustody)]
[Audited(AuditKind.Change)]
public sealed record ChangeDispositionRequestCommand(
    Guid RequestId,
    int TermsVersion,
    [property: AuditRedact(AuditMask.Omit)] EvidenceDispositionTerms Terms,
    IReadOnlyList<Guid>? AddItemIds = null,
    IReadOnlyList<string>? AddTags = null) : IRequest<EvidenceDispositionChanged>, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => EvidenceDispositionActed.Subjects(RequestId, AddItemIds);
}

/// <summary>
/// Takes items off a request, at any step (D14), by whoever sees them, though not all of the request. The last one is not taken off a request
/// nothing of which was carried out: it is cancelled instead.
/// </summary>
[RequiresPermission(Permissions.EvidenceCustody)]
[Audited(AuditKind.Change)]
public sealed record RemoveDispositionItemsCommand(Guid RequestId, IReadOnlyList<Guid> ItemIds) : IRequest<EvidenceDispositionActed>, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => EvidenceDispositionActed.Subjects(RequestId, ItemIds);
}

/// <summary>
/// Cancels a request, with the reason (D14): a holder of <c>evidence.custody</c> or of <c>evidence.approve-disposition</c> who may read it,
/// though not all of it, since cancelling lets nothing go. What was carried out stays so, and the request is then completed. Not while an item
/// on it is from a report sealed to them (roadmap 1.20): that waits for a custodian of records.
/// </summary>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.Change, Subject = AuditSubjects.EvidenceDisposition, SubjectKey = nameof(RequestId))]
public sealed record CancelEvidenceDispositionCommand(Guid RequestId, [property: AuditRedact(AuditMask.Omit)] string Reason)
    : IRequest<EvidenceDispositionActed>;

/// <summary>
/// The case officer signs items off, in their own session (D15): the primary investigator of the case, else the officer who answers for the
/// report (<see cref="EvidenceCaseOfficers"/>). Where they have all left the agency, a holder of <c>case.supervise</c> over the report does.
/// </summary>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.Change)]
public sealed record SignOffAsCaseOfficerCommand(Guid RequestId, int TermsVersion, IReadOnlyList<Guid> ItemIds)
    : IRequest<EvidenceDispositionActed>, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => EvidenceDispositionActed.Subjects(RequestId, ItemIds);
}

/// <summary>
/// Records that the prosecutor signed items off, by the document they sent (D15): never by someone who asked for the items' disposition or
/// approved it, nor by a document older than what set an item's sign-offs aside.
/// </summary>
[RequiresPermission(Permissions.EvidenceCustody)]
[Audited(AuditKind.Change)]
public sealed record RecordProsecutorSignOffCommand(
    Guid RequestId, int TermsVersion, IReadOnlyList<Guid> ItemIds,
    [property: AuditRedact(AuditMask.Omit)] EvidenceProsecutorSignOff Prosecutor) : IRequest<EvidenceDispositionActed>, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => EvidenceDispositionActed.Subjects(RequestId, ItemIds);
}

/// <summary>
/// Approves or denies items of a request (D14), by someone who sees all of it and had no part in the item (<see cref="EvidenceSeparation"/>).
/// An approval checks everything again and needs every sign-off; a denial needs a note, and takes the item off the request.
/// </summary>
[RequiresPermission(Permissions.EvidenceApproveDisposition)]
[Audited(AuditKind.Change)]
public sealed record DecideEvidenceDispositionCommand(
    Guid RequestId, int TermsVersion, bool Approve, IReadOnlyList<Guid> ItemIds, [property: AuditRedact(AuditMask.Omit)] string? Note = null)
    : IRequest<EvidenceDispositionActed>, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => EvidenceDispositionActed.Subjects(RequestId, ItemIds);
}

/// <summary>
/// Carries out up to 200 approved items of a request (D14 to D16): the custody of each ends in the way asked for, or it is kept until the day
/// asked for. All or nothing, and everything is checked again as it is now, so a hold or a report reopened since the approval wins. By someone
/// who sees all of the request, and neither approved the item nor recorded the prosecutor's sign-off on it. A destruction with a witness
/// takes effect when they confirm it in their own session (<see cref="ConfirmEvidenceActCommand"/>).
/// </summary>
/// <param name="WitnessUserId">For a destruction: the second person who watched it, needed unless the agency's
/// <c>EvidenceDestructionWitness</c> says otherwise.</param>
/// <param name="Receipt">For an item that goes to an outside party: who took it for them, left out for one already with the party. For a return:
/// who took it, where that is not whom it goes back to, with neither a number nor a reference; an organization always has someone take it.</param>
/// <param name="Attestations">What whoever does it says is so (<see cref="EvidenceDispositionItemDto.AttestationsNeeded"/>).</param>
/// <param name="Identification">For a return: the kind of identification whoever took it showed, never its number (D7).</param>
[RequiresPermission(Permissions.EvidenceCustody)]
[Audited(AuditKind.Change)]
public sealed record CarryOutEvidenceDispositionCommand(
    Guid RequestId, int TermsVersion, IReadOnlyList<Guid> ItemIds,
    Guid? WitnessUserId = null,
    [property: AuditRedact(AuditMask.Omit)] EvidencePartyReceipt? Receipt = null,
    DateTime? OccurredAtUtc = null,
    [property: AuditRedact(AuditMask.Omit)] string? Reason = null,
    IReadOnlyList<EvidenceAttestation>? Attestations = null,
    [property: AuditRedact(AuditMask.Omit)] EvidenceIdentification? Identification = null) : IRequest<EvidenceDispositionActed>, IAuditSubjectSource
{
    /// <summary>The most items one act carries out: each is a custody act (D9).</summary>
    public const int MaxItems = RecordCustodyEventsCommand.MaxItems;

    public IEnumerable<AuditSubject> GetAuditSubjects() => EvidenceDispositionActed.Subjects(RequestId, ItemIds);
}

/// <summary>A disposition asked for: its number, and the version of its terms the next act names.</summary>
/// <param name="ItemIds">The items on it, however they were named: the access row names them too.</param>
public sealed record EvidenceDispositionOpened(Guid Id, long RecordNumber, int TermsVersion, IReadOnlyList<Guid> ItemIds) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => EvidenceDispositionActed.Subjects(Id, ItemIds);
}

/// <summary>Where a request stands after a change of what it asks for.</summary>
/// <param name="AddedItemIds">The items the change put on it, however they were named: the access row names them too.</param>
public sealed record EvidenceDispositionChanged(Guid Id, long RecordNumber, EvidenceDispositionStatus Status, int TermsVersion, IReadOnlyList<Guid> AddedItemIds)
    : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => AuditSubjects.ByIds(AuditSubjects.EvidenceItem, AddedItemIds);
}

/// <summary>Where a request stands after an act on it.</summary>
public sealed record EvidenceDispositionActed(Guid Id, long RecordNumber, EvidenceDispositionStatus Status, int TermsVersion)
{
    internal static EvidenceDispositionActed Of(EvidenceDispositionRequest request) =>
        new(request.Id, request.RecordNumber, request.Status, request.TermsVersion);

    /// <summary>What an act on items of a request is about: the request, then the items named.</summary>
    internal static IEnumerable<AuditSubject> Subjects(Guid requestId, IReadOnlyList<Guid>? itemIds) =>
        AuditSubjects.ByIds((AuditSubjects.EvidenceDisposition, requestId)).Concat(AuditSubjects.ByIds(AuditSubjects.EvidenceItem, itemIds));
}

internal static class EvidenceDispositionValidation
{
    /// <summary>1 to 500 items, by id, by tag or both.</summary>
    public static void AddItems<T>(this AbstractValidator<T> validator, Func<T, IReadOnlyList<Guid>?> ids, Func<T, IReadOnlyList<string>?> tags,
        string field, string tagField, bool required)
    {
        validator.RuleFor(c => Count(ids(c), tags(c))).InclusiveBetween(required ? 1 : 0, EvidenceDispositionRequest.MaxItems)
            .OverridePropertyName(field)
            .WithMessage($"Name 1 to {EvidenceDispositionRequest.MaxItems} items.");
        validator.RuleFor(c => ids(c)).Must(i => i is null || !i.Contains(Guid.Empty)).OverridePropertyName(field).WithMessage("Name each item by its id.");
        validator.RuleFor(c => tags(c)).Must(t => t is null || t.All(tag => EvidenceTags.NormalizePrePrinted(tag) is not null))
            .OverridePropertyName(tagField)
            .WithMessage($"A tag is {EvidenceTags.MinLength} to {EvidenceTags.MaxLength} letters, digits and dashes.");
    }

    public static void AddItems<T>(this AbstractValidator<T> validator, Func<T, IReadOnlyList<Guid>?> ids) =>
        validator.AddItems(ids, _ => null, "ItemIds", "Tags", required: true);

    private static int Count(IReadOnlyList<Guid>? ids, IReadOnlyList<string>? tags) => (ids?.Count ?? 0) + (tags?.Count ?? 0);
}

public sealed class RequestEvidenceDispositionValidator : AbstractValidator<RequestEvidenceDispositionCommand>
{
    public RequestEvidenceDispositionValidator()
    {
        RuleFor(c => c.Kind).IsInEnum();
        RuleFor(c => c.Terms).NotNull();
        this.AddItems(c => c.ItemIds, c => c.Tags, nameof(RequestEvidenceDispositionCommand.ItemIds), nameof(RequestEvidenceDispositionCommand.Tags), required: true);
    }
}

public sealed class ChangeDispositionRequestValidator : AbstractValidator<ChangeDispositionRequestCommand>
{
    public ChangeDispositionRequestValidator()
    {
        RuleFor(c => c.RequestId).NotEmpty();
        RuleFor(c => c.TermsVersion).GreaterThan(0);
        RuleFor(c => c.Terms).NotNull();
        this.AddItems(c => c.AddItemIds, c => c.AddTags, nameof(ChangeDispositionRequestCommand.AddItemIds), nameof(ChangeDispositionRequestCommand.AddTags), required: false);
    }
}

public sealed class RemoveDispositionItemsValidator : AbstractValidator<RemoveDispositionItemsCommand>
{
    public RemoveDispositionItemsValidator()
    {
        RuleFor(c => c.RequestId).NotEmpty();
        this.AddItems(c => c.ItemIds);
    }
}

public sealed class CancelEvidenceDispositionValidator : AbstractValidator<CancelEvidenceDispositionCommand>
{
    public CancelEvidenceDispositionValidator()
    {
        RuleFor(c => c.RequestId).NotEmpty();
        RuleFor(c => c.Reason).NotEmpty().WithMessage($"Say why it is cancelled, in at least {EvidenceHold.NoteMinLength} characters.");
        RuleFor(c => c.Reason).Custom((text, context) =>
        {
            if (EvidenceHoldText.WordsProblem(text, "reason") is { } problem)
                context.AddFailure(problem);
        });
    }
}

public sealed class SignOffAsCaseOfficerValidator : AbstractValidator<SignOffAsCaseOfficerCommand>
{
    public SignOffAsCaseOfficerValidator()
    {
        RuleFor(c => c.RequestId).NotEmpty();
        RuleFor(c => c.TermsVersion).GreaterThan(0);
        this.AddItems(c => c.ItemIds);
    }
}

public sealed class RecordProsecutorSignOffValidator : AbstractValidator<RecordProsecutorSignOffCommand>
{
    public RecordProsecutorSignOffValidator()
    {
        RuleFor(c => c.RequestId).NotEmpty();
        RuleFor(c => c.TermsVersion).GreaterThan(0);
        RuleFor(c => c.Prosecutor).NotNull().WithMessage("Say who signed for the prosecutor, when and in what document.");
        this.AddItems(c => c.ItemIds);
    }
}

public sealed class DecideEvidenceDispositionValidator : AbstractValidator<DecideEvidenceDispositionCommand>
{
    public DecideEvidenceDispositionValidator()
    {
        RuleFor(c => c.RequestId).NotEmpty();
        RuleFor(c => c.TermsVersion).GreaterThan(0);
        this.AddItems(c => c.ItemIds);
        RuleFor(c => c.Note).NotEmpty().When(c => !c.Approve)
            .WithMessage($"Say why it is denied, in at least {EvidenceHold.NoteMinLength} characters.");
        RuleFor(c => c.Note).Custom((text, context) =>
        {
            if (EvidenceHoldText.WordsProblem(text, "note") is { } problem)
                context.AddFailure(problem);
        });
    }
}

public sealed class CarryOutEvidenceDispositionValidator : AbstractValidator<CarryOutEvidenceDispositionCommand>
{
    public CarryOutEvidenceDispositionValidator()
    {
        RuleFor(c => c.RequestId).NotEmpty();
        RuleFor(c => c.TermsVersion).GreaterThan(0);
        RuleFor(c => c.ItemIds).Must(ids => ids is { Count: > 0 and <= CarryOutEvidenceDispositionCommand.MaxItems })
            .WithMessage($"Name 1 to {CarryOutEvidenceDispositionCommand.MaxItems} items.");
        RuleForEach(c => c.ItemIds).NotEmpty();
        RuleForEach(c => c.Attestations).IsInEnum();
        RuleFor(c => c.Identification).IsInEnum();
        RuleFor(c => c.WitnessUserId).NotEqual(Guid.Empty).WithMessage("Name the witness.");
        RuleFor(c => c.Receipt!.PersonName).NotEmpty().When(c => c.Receipt?.PersonNumber is not null)
            .WithMessage("Name the person the number is of.");
        RuleFor(c => c.Receipt!.PersonName).MaximumLength(EvidenceCustodyEvent.NameMaxLength).When(c => c.Receipt is not null);
        RuleFor(c => c.Receipt!.PersonNumber).MaximumLength(EvidenceCustodyEvent.NumberMaxLength).When(c => c.Receipt is not null);
        RuleFor(c => c.Receipt!.Reference).MaximumLength(EvidenceCustodyEvent.ExternalReferenceMaxLength).When(c => c.Receipt is not null);
        this.AddActRules(c => c.OccurredAtUtc, c => c.Reason);
    }
}

/// <summary>What the acts on a disposition request share: a refusal for each item that something stands in the way of.</summary>
internal static class EvidenceDispositionBatch
{
    internal const string AlreadyRequestedCode = "evidence.disposition.already-requested";

    /// <summary>Records the first rule in an item's way, with what all of them say.</summary>
    public static void Refuse(this List<EvidenceBatchRefusal> refusals, EvidenceItem item, IReadOnlyList<EvidenceDispositionProblem> problems)
    {
        if (problems.Count > 0)
            refusals.Add(new EvidenceBatchRefusal(item.TagNumber, problems[0].Code, string.Join(" ", problems.Select(p => p.Message))));
    }

    /// <summary>Refuses the whole act when anything was refused: it is all or nothing.</summary>
    public static void ThrowIfRefused(this List<EvidenceBatchRefusal> refusals, IEnumerable<EvidenceItem> seen)
    {
        if (refusals.Count == 0)
            return;
        var refused = refusals.Select(r => r.Item).ToHashSet(StringComparer.Ordinal);
        throw new EvidenceBatchRefusedException(refusals, seen.Where(i => refused.Contains(i.TagNumber)).Select(i => i.Id).ToList());
    }

    /// <summary>Refuses each item that is open on another request: an item is on one at a time (D14).</summary>
    public static async Task RefuseRequestedAsync(this List<EvidenceBatchRefusal> refusals, IApplicationDbContext db, Guid agencyId,
        IReadOnlyCollection<EvidenceItem> items, CancellationToken cancellationToken)
    {
        var ids = items.Select(i => i.Id).ToList();
        var open = await db.EvidenceDispositionItems.AsNoTracking()
            .Where(i => i.AgencyId == agencyId && i.State == EvidenceDispositionItemState.Open && ids.Contains(i.EvidenceItemId))
            .Join(db.EvidenceDispositionRequests, i => i.EvidenceDispositionRequestId, r => r.Id, (i, r) => new { i.EvidenceItemId, r.RecordNumber })
            .ToDictionaryAsync(i => i.EvidenceItemId, i => i.RecordNumber, cancellationToken);
        foreach (var item in items.Where(i => open.ContainsKey(i.Id)))
            refusals.Add(new EvidenceBatchRefusal(item.TagNumber, AlreadyRequestedCode, $"The item is already on disposition request {open[item.Id]}."));
    }
}

public sealed class RequestEvidenceDispositionHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IUserLookupService userNames,
    IAgencyTimeZoneProvider timeZones) : IRequestHandler<RequestEvidenceDispositionCommand, EvidenceDispositionOpened>
{
    public async Task<EvidenceDispositionOpened> Handle(RequestEvidenceDispositionCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var now = DateTime.UtcNow;
        var today = EvidenceItemRules.AgencyDate(timeZones, agencyId, now);

        var (items, refusals, onLegalHold) = await EvidenceItemRules.NamedAsync(db, agencyId, request.ItemIds, request.Tags, takesTagOnly: false, cancellationToken);
        var asked = request.Terms;
        // A return with nobody named goes back to the owner the report records (D17).
        if (request.Kind == EvidenceDispositionKind.ReturnToOwner && asked.RecipientNameId is null)
            asked = asked with { RecipientNameId = await EvidenceRecipients.OwnerOnReportsAsync(db, currentUser, agencyId, tenant.GetJurisdictionId(), items, cancellationToken) };
        var (terms, recipientName, notSaidToCover) = await EvidenceDispositionTermsCheck.CheckedAsync(db, currentUser, settings, agencyId, tenant.GetJurisdictionId(), request.Kind, asked, null,
            items, today, cancellationToken);
        await refusals.RefuseRequestedAsync(db, agencyId, items, cancellationToken);
        var checks = await EvidenceDispositionChecks.ReadAsync(db, timeZones, settings, agencyId, items, cancellationToken);
        foreach (var item in items)
            refusals.Refuse(item, checks.Verdict(item.Id, request.Kind, terms, notSaidToCover).Problems);
        refusals.ThrowIfRefused(items.Concat(onLegalHold.Values));

        var disposition = EvidenceDispositionRequest.Open(tenant.GetJurisdictionId(), agencyId, request.Kind, items.Select(i => i.Id).ToList(),
            terms, actor, now, today, recipientName);
        db.EvidenceDispositionRequests.Add(disposition);
        await db.SaveChangesAsync(cancellationToken);
        return new EvidenceDispositionOpened(disposition.Id, disposition.RecordNumber, disposition.TermsVersion, items.Select(i => i.Id).ToList());
    }
}

public sealed class ChangeDispositionRequestHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IUserLookupService userNames,
    IAgencyTimeZoneProvider timeZones) : IRequestHandler<ChangeDispositionRequestCommand, EvidenceDispositionChanged>
{
    public async Task<EvidenceDispositionChanged> Handle(ChangeDispositionRequestCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        var access = await EvidenceDispositionAccess.FindAsync(db, currentUser, agencyId, actor.UserId, request.RequestId, cancellationToken);
        access.Request.RequireChangeable(request.TermsVersion);
        access.RequireSeesAll();
        access.RequireNoneAwaitWitness();
        var disposition = access.Request;
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var now = DateTime.UtcNow;
        var today = EvidenceItemRules.AgencyDate(timeZones, agencyId, now);

        var (added, refusals, onLegalHold) = await EvidenceItemRules.NamedAsync(db, agencyId, request.AddItemIds, request.AddTags, takesTagOnly: false, cancellationToken);
        var onIt = disposition.OpenItemIds.Select(id => access.Seen[id]).ToList();
        var items = onIt.Concat(added.Where(a => !onIt.Contains(a))).ToList();
        var (terms, recipientName, notSaidToCover) = await EvidenceDispositionTermsCheck.CheckedAsync(db, currentUser, settings, agencyId, tenant.GetJurisdictionId(), disposition.Kind, request.Terms,
            disposition.Terms, items, today, cancellationToken);
        await refusals.RefuseRequestedAsync(db, agencyId, added, cancellationToken);
        var checks = await EvidenceDispositionChecks.ReadAsync(db, timeZones, settings, agencyId, items, cancellationToken);
        foreach (var item in items)
            refusals.Refuse(item, checks.Verdict(item.Id, disposition.Kind, terms, notSaidToCover).Problems);
        refusals.ThrowIfRefused(items.Concat(onLegalHold.Values));

        // Items first: changed terms set the sign-offs aside, and items are not added once there were any.
        var addedIds = added.Select(i => i.Id).ToList();
        if (addedIds.Count > 0)
            disposition.AddItems(request.TermsVersion, addedIds, actor, now);
        if (disposition.ChangeTerms(request.TermsVersion, terms, actor, now, today, recipientName) || addedIds.Count > 0)
            await db.SaveChangesAsync(cancellationToken);
        return new EvidenceDispositionChanged(disposition.Id, disposition.RecordNumber, disposition.Status, disposition.TermsVersion, addedIds);
    }
}

public sealed class RemoveDispositionItemsHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IUserLookupService userNames)
    : IRequestHandler<RemoveDispositionItemsCommand, EvidenceDispositionActed>
{
    public async Task<EvidenceDispositionActed> Handle(RemoveDispositionItemsCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        var access = await EvidenceDispositionAccess.FindAsync(db, currentUser, agencyId, actor.UserId, request.RequestId, cancellationToken);
        access.Request.RequireOpen();
        var refusals = new List<EvidenceBatchRefusal>();
        var items = access.Named(request.ItemIds, refusals);
        refusals.ThrowIfRefused(items);
        access.RequireNoneAwaitWitness(items.Select(i => i.Id));
        access.Request.RemoveItems(items.Select(i => i.Id).ToList(), actor, DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        return EvidenceDispositionActed.Of(access.Request);
    }
}

public sealed class CancelEvidenceDispositionHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyModules modules,
    IUserLookupService userNames) : IRequestHandler<CancelEvidenceDispositionCommand, EvidenceDispositionActed>
{
    public async Task<EvidenceDispositionActed> Handle(CancelEvidenceDispositionCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        if (!currentUser.HasPermission(Permissions.EvidenceCustody) && !currentUser.HasPermission(Permissions.EvidenceApproveDisposition))
            throw PermissionRefusal.For(modules, agencyId, Permissions.EvidenceCustody);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        var access = await EvidenceDispositionAccess.FindAsync(db, currentUser, agencyId, actor.UserId, request.RequestId, cancellationToken);
        access.Request.RequireOpen();
        access.RequireNoneSealed();
        access.RequireNoneAwaitWitness();
        access.Request.Cancel(request.Reason, actor, DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        return EvidenceDispositionActed.Of(access.Request);
    }
}

public sealed class SignOffAsCaseOfficerHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IUserLookupService userNames,
    IUserDirectory directory) : IRequestHandler<SignOffAsCaseOfficerCommand, EvidenceDispositionActed>
{
    internal const string NotCaseOfficerCode = "evidence.sign-off.not-case-officer";

    public async Task<EvidenceDispositionActed> Handle(SignOffAsCaseOfficerCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        var access = await EvidenceDispositionAccess.FindAsync(db, currentUser, agencyId, actor.UserId, request.RequestId, cancellationToken);
        access.Request.RequireOpen(request.TermsVersion);
        var refusals = new List<EvidenceBatchRefusal>();
        var items = access.Named(request.ItemIds, refusals);

        var standsInFor = await new EvidenceCaseOfficerStandIn(db, currentUser, directory, agencyId)
            .ReportsAsync(items.Where(i => !access.OwnCases.ContainsKey(i.Id)).Select(i => (i.OwnerType, i.OwnerId)), cancellationToken);
        var forOfficerWhoLeft = new Dictionary<Guid, bool>();
        foreach (var item in items)
        {
            if (access.OwnCases.ContainsKey(item.Id))
                forOfficerWhoLeft[item.Id] = false;
            else if (standsInFor.Contains(item.OwnerId))
                forOfficerWhoLeft[item.Id] = true;
            else
                refusals.Add(new EvidenceBatchRefusal(item.TagNumber, NotCaseOfficerCode, "You are not this item's case officer."));
        }
        refusals.ThrowIfRefused(items);

        access.Request.SignOffAsCaseOfficer(request.TermsVersion, forOfficerWhoLeft, actor, DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        return EvidenceDispositionActed.Of(access.Request);
    }
}

/// <summary>
/// Who signs in place of a case officer who has left (roadmap 1.11, D15): a holder of <c>case.supervise</c> over the report the item was taken
/// in from, who sees that report, once every case officer of it is inactive or no longer in the agency.
/// </summary>
internal sealed class EvidenceCaseOfficerStandIn(IApplicationDbContext db, ICurrentUserContext currentUser, IUserDirectory directory, Guid agencyId)
{
    /// <summary>Those of <paramref name="reports"/> whose items the caller may sign for. Their case officers are read past the caller's sight, and only this answer is told.</summary>
    public async Task<IReadOnlySet<Guid>> ReportsAsync(IEnumerable<(string OwnerType, Guid OwnerId)> reports, CancellationToken cancellationToken)
    {
        var asked = reports.Distinct().ToList();
        var may = new HashSet<Guid>();
        if (asked.Count == 0 || !currentUser.HasPermission(Permissions.CaseSupervise))
            return may;
        var visible = await EvidenceItemViews.VisibleReportsAsync(db, asked, cancellationToken);
        var seen = asked.Where(r => visible.Contains(r.OwnerId)).ToList();
        var officers = await EvidenceCaseOfficers.ForReportsAsync(db, seen, cancellationToken);
        var left = await LeftAsync(officers.Values.SelectMany(o => o).ToHashSet(), cancellationToken);
        foreach (var (ownerType, ownerId) in seen.Where(r => officers[r.OwnerId].All(left.Contains)))
        {
            var report = ownerType switch
            {
                InvolvementOwnerTypes.Arrest => RecordTarget.Arrest(ownerId),
                InvolvementOwnerTypes.Citation => RecordTarget.Citation(ownerId),
                _ => RecordTarget.Incident(ownerId),
            };
            if (await RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.CaseSupervise, report, cancellationToken))
                may.Add(ownerId);
        }
        return may;
    }

    /// <summary>Those of <paramref name="officers"/> who are inactive or no longer in the agency.</summary>
    private async Task<IReadOnlySet<Guid>> LeftAsync(IReadOnlySet<Guid> officers, CancellationToken cancellationToken)
    {
        var users = (await directory.GetAgencyUsersAsync(agencyId, cancellationToken)).ToDictionary(u => u.UserId);
        var left = new HashSet<Guid>();
        foreach (var officer in officers)
        {
            // The directory leaves out the public demo's accounts, which are still there.
            if (users.TryGetValue(officer, out var user) ? !user.IsActive : !await directory.BelongsToAgencyAsync(officer, agencyId, cancellationToken))
                left.Add(officer);
        }
        return left;
    }
}

public sealed class RecordProsecutorSignOffHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IUserLookupService userNames,
    IAgencyTimeZoneProvider timeZones) : IRequestHandler<RecordProsecutorSignOffCommand, EvidenceDispositionActed>
{
    public async Task<EvidenceDispositionActed> Handle(RecordProsecutorSignOffCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        DateOnly DateOf(DateTime atUtc) => EvidenceItemRules.AgencyDate(timeZones, agencyId, atUtc);
        if (request.Prosecutor.Problem(DateOf(DateTime.UtcNow)) is { } problem)
            throw new ValidationException([new ValidationFailure($"{nameof(request.Prosecutor)}.{problem.Field}", problem.Message)]);
        var access = await EvidenceDispositionAccess.FindAsync(db, currentUser, agencyId, actor.UserId, request.RequestId, cancellationToken);
        access.Request.RequireOpen(request.TermsVersion);
        var refusals = new List<EvidenceBatchRefusal>();
        var items = access.Named(request.ItemIds, refusals);
        // A state's law asks more of the document than a signature; and any agency has it say that drugs may go back to whom they go.
        if (request.Prosecutor.AttestsGround && refusals.Count == 0
            && !(access.Request.Kind == EvidenceDispositionKind.ReturnToOwner && items.Any(i => i.RetentionClass == EvidenceRetentionClasses.Drugs))
            && (await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).EvidenceDispositionLaws.Count == 0)
            throw new ValidationException([new ValidationFailure($"{nameof(request.Prosecutor)}.{nameof(request.Prosecutor.AttestsGround)}",
                "The law of the agency's state asks nothing more of the prosecutor's document.")]);
        foreach (var item in items.Where(i => access.Request.IsOldDocument(i.Id, request.Prosecutor, DateOf)))
            refusals.Refuse(item, [new EvidenceDispositionProblem(EvidenceDispositionCodes.OldDocument, EvidenceDispositionRequest.OldDocumentMessage)]);
        // Whoever recorded or watched a destruction that waits for its witness: with a sign-off of theirs it could never be confirmed.
        var waiting = items.Where(i => access.AwaitingWitness.Contains(i.Id)).Select(i => i.PendingWitnessEventId!.Value).ToList();
        var theirs = waiting.Count == 0 ? [] : await db.EvidenceCustodyEvents.AsNoTracking()
            .Where(e => e.AgencyId == agencyId && waiting.Contains(e.Id) && (e.RecordedByUserId == actor.UserId || e.WitnessUserId == actor.UserId))
            .Select(e => e.EvidenceItemId).ToListAsync(cancellationToken);
        foreach (var item in items.Where(i => theirs.Contains(i.Id)))
            refusals.Refuse(item, [new EvidenceDispositionProblem(EvidenceDispositionCodes.SeparationOfDuties,
                "You recorded or watched its destruction, so someone else records the prosecutor's sign-off.")]);
        refusals.ThrowIfRefused(items);
        access.Request.RecordProsecutorSignOff(request.TermsVersion, items.Select(i => i.Id).ToList(), request.Prosecutor, actor, DateTime.UtcNow, DateOf);
        await db.SaveChangesAsync(cancellationToken);
        return EvidenceDispositionActed.Of(access.Request);
    }
}

public sealed class DecideEvidenceDispositionHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IUserLookupService userNames,
    IAgencyTimeZoneProvider timeZones) : IRequestHandler<DecideEvidenceDispositionCommand, EvidenceDispositionActed>
{
    public async Task<EvidenceDispositionActed> Handle(DecideEvidenceDispositionCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        var access = await EvidenceDispositionAccess.FindAsync(db, currentUser, agencyId, actor.UserId, request.RequestId, cancellationToken);
        access.Request.RequireOpen(request.TermsVersion);
        access.RequireSeesAll();
        var disposition = access.Request;
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);

        var refusals = new List<EvidenceBatchRefusal>();
        var items = access.Named(request.ItemIds, refusals);
        // Nobody approves a return to someone the index no longer has.
        if (request.Approve && disposition.RecipientNameId is { } nameId
            && await EvidenceRecipients.FindAsync(db, currentUser, tenant.GetJurisdictionId(), nameId, cancellationToken) is null)
            throw new DomainException(EvidenceDispositionRequest.RecipientCode, EvidenceRecipients.GoneMessage);
        // After the items, which were read tracked: a hold that starts from here on moves an item's token, and the save below fails.
        var checks = await EvidenceDispositionChecks.ReadAsync(db, timeZones, settings, agencyId, items, cancellationToken);
        var decided = new Dictionary<Guid, (EvidenceDispositionVerdict Verdict, EvidenceItemPeople People)>();
        foreach (var item in items)
        {
            var verdict = checks.Verdict(item.Id, disposition.Kind, disposition.Terms);
            refusals.Refuse(item, disposition.DecisionProblems(item.Id, request.Approve, actor, verdict, checks.People[item.Id]));
            decided[item.Id] = (verdict, checks.People[item.Id]);
        }
        refusals.ThrowIfRefused(items);
        // An approval of one is refused above, as an act that waits for a second person.
        access.RequireNoneAwaitWitness(items.Select(i => i.Id));

        disposition.Decide(request.TermsVersion, request.Approve, decided, request.Note, actor, DateTime.UtcNow);
        // An act on an item, or a hold on it, at the same moment as its approval: one of the two conflicts and is read again.
        if (request.Approve)
            foreach (var item in items)
                db.TouchConcurrencyToken(item);
        await db.SaveChangesAsync(cancellationToken);
        return EvidenceDispositionActed.Of(disposition);
    }
}

public sealed class CarryOutEvidenceDispositionHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IUserLookupService userNames,
    IUserDirectory directory,
    IAgencyRolePermissions roles,
    IUserRecordAccess userAccess,
    IAgencyTimeZoneProvider timeZones) : IRequestHandler<CarryOutEvidenceDispositionCommand, EvidenceDispositionActed>
{
    public async Task<EvidenceDispositionActed> Handle(CarryOutEvidenceDispositionCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        var access = await EvidenceDispositionAccess.FindAsync(db, currentUser, agencyId, actor.UserId, request.RequestId, cancellationToken);
        access.Request.RequireOpen(request.TermsVersion);
        access.RequireSeesAll();
        var disposition = access.Request;
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        // Who it goes back to must still be in the index, as they are named and shown now.
        var recipient = disposition.RecipientNameId is not { } nameId ? null
            : await EvidenceRecipients.FindAsync(db, currentUser, tenant.GetJurisdictionId(), nameId, cancellationToken)
              ?? throw new DomainException(EvidenceDispositionRequest.RecipientCode, EvidenceRecipients.GoneMessage);
        RequireFields(request, disposition.Kind, EvidenceDestructionWitness.IsRequired(settings.Effective(ConfigurationKeys.EvidenceDestructionWitness)),
            toAnOrganization: recipient?.IsOrganization == true);
        // By the name approved: a merge since may have changed the one on their record.
        var release = recipient is null ? null
            : new EvidenceRelease(disposition.TermsInForce.RecipientName!, request.Identification!.Value, request.Receipt?.PersonName);

        var act = new EvidenceAct(actor, DateTime.UtcNow, EvidenceItemRules.OccurredUtc(request.OccurredAtUtc), request.Reason);
        var doneAt = act.OccurredAtUtc ?? act.NowUtc;
        var doneOn = EvidenceItemRules.AgencyDate(timeZones, agencyId, doneAt);
        var people = new EvidencePeople(db, directory, roles, userAccess, agencyId);
        var witness = request.WitnessUserId is { } witnessId
            ? await people.NamedAsync(witnessId, EvidenceNamedRole.Witness, actor.UserId, cancellationToken)
            : null;

        var refusals = new List<EvidenceBatchRefusal>();
        var items = access.Named(request.ItemIds, refusals);
        // After the items, which were read tracked: a hold that starts from here on moves an item's token, and the save below fails. And before
        // the act, which puts whoever carries the item out in its chain.
        var checks = await EvidenceDispositionChecks.ReadAsync(db, timeZones, settings, agencyId, items, cancellationToken);
        var verdicts = items.ToDictionary(i => i.Id, i => checks.Verdict(i.Id, disposition.Kind, disposition.Terms));
        var attested = request.Attestations ?? [];
        // Only what is asked of an item is said of it, and nothing asked of none of them is silently dropped.
        if (refusals.Count == 0 && attested.Except(verdicts.Values.SelectMany(v => v.Attestations)).Any())
            throw new ValidationException([new ValidationFailure(nameof(request.Attestations), "No such confirmation is asked of these items.")]);
        var acts = new List<EvidenceCarriedOut>();
        foreach (var item in items)
        {
            var (verdict, handled) = (verdicts[item.Id], checks.People[item.Id]);
            var problems = disposition.CarryOutProblems(item.Id, new EvidenceCarryOutAct(actor.UserId, witness?.UserId, doneAt, doneOn, attested), verdict, handled);
            if (problems.Count > 0)
            {
                refusals.Refuse(item, problems);
                continue;
            }
            try
            {
                if (witness is not null)
                    await people.EnsureCanSeeAsync(witness, EvidenceNamedRole.Witness, item.OwnerId, cancellationToken);
                acts.Add(new EvidenceCarriedOut(
                    item.CarryOut(disposition.Id, disposition.Kind, disposition.Terms, release is null ? request.Receipt : null, witness, act, [.. verdict.Attestations], release),
                    null, verdict, handled, doneOn));
            }
            catch (DomainException refusal)
            {
                refusals.Add(new EvidenceBatchRefusal(item.TagNumber, refusal.Code, refusal.Message));
            }
        }
        refusals.ThrowIfRefused(items);

        disposition.CarryOut(request.TermsVersion, acts, act.NowUtc);
        foreach (var carriedOut in acts)
            db.EvidenceCustodyEvents.Add(carriedOut.Act);
        await db.SaveChangesAsync(cancellationToken);
        return EvidenceDispositionActed.Of(disposition);
    }

    /// <summary>What this kind of disposition takes, and nothing it does not, so a field sent with the wrong one is never silently dropped.</summary>
    private static void RequireFields(CarryOutEvidenceDispositionCommand request, EvidenceDispositionKind kind, bool witnessRequired, bool toAnOrganization)
    {
        var isReturn = kind == EvidenceDispositionKind.ReturnToOwner;
        var toAParty = EvidenceDisposals.GoesToAParty(EvidenceDisposals.KindOf(kind));
        var wrong = (Field: string.Empty, Message: string.Empty);
        if (request.WitnessUserId is not null && kind != EvidenceDispositionKind.Destroy)
            wrong = (nameof(request.WitnessUserId), "Only a destruction names a witness.");
        else if (request.WitnessUserId is null && kind == EvidenceDispositionKind.Destroy && witnessRequired)
            wrong = (nameof(request.WitnessUserId), "The agency has evidence destroyed before a witness: name the second person present.");
        else if (request.Receipt is not null && !toAParty && !isReturn)
            wrong = (nameof(request.Receipt), "Only an item that goes to an outside party or back to its owner names who took it.");
        else if (isReturn && request.Receipt is { } taken && (taken.PersonNumber is not null || taken.Reference is not null))
            wrong = (nameof(request.Receipt), "Give only the name of who took it. The number of their identification is never kept.");
        else if (toAnOrganization && string.IsNullOrWhiteSpace(request.Receipt?.PersonName))
            wrong = ($"{nameof(request.Receipt)}.{nameof(EvidencePartyReceipt.PersonName)}", "Name the person who took it for the organization.");
        else if (isReturn != request.Identification is not null)
            wrong = (nameof(request.Identification), isReturn
                ? "Say what identification whoever took it showed." : "Only a return records the identification that was shown.");
        else if (request.Receipt?.Reference is not null && kind == EvidenceDispositionKind.KeptByParty)
            wrong = ($"{nameof(request.Receipt)}.{nameof(EvidencePartyReceipt.Reference)}", "The party's reference is the one the request was approved with.");
        if (wrong.Message.Length > 0)
            throw new ValidationException([new ValidationFailure(wrong.Field, wrong.Message)]);
    }
}

/// <summary>
/// The witness's confirmation of a destruction (D15), on the request it carries out: everything is checked again as it is when they confirm, for
/// the days since it was recorded, and only then has the item been disposed of.
/// </summary>
/// <remarks>
/// The witness may see little of the request, and needs none of it: they confirm what was done, not why. So where a state's law asks for a
/// ground or a notice, what would tell them which, or its day, is not said when they are refused: the request does not show them either. What
/// was attested they read on the chain, as part of the act they confirm.
/// </remarks>
internal sealed class EvidenceDestructionConfirmation
{
    private const string SeeTheRequest = "What the request rests on does not allow it now: whoever recorded the destruction can see why.";

    private static readonly IReadOnlySet<string> _tellTheGround = new HashSet<string>(StringComparer.Ordinal)
    {
        EvidenceDispositionCodes.State, EvidenceDispositionCodes.NotEligible, EvidenceDispositionCodes.SignOffRequired, EvidenceDispositionCodes.AttestationRequired,
    };

    private readonly EvidenceDispositionRequest _request;
    private readonly EvidenceDispositionVerdict _verdict;
    private readonly EvidenceItemPeople _people;
    private readonly DateOnly _doneOn;
    private readonly bool _orderUnseen;
    private readonly bool _groundUnseen;

    private EvidenceDestructionConfirmation(EvidenceDispositionRequest request, EvidenceDispositionVerdict verdict, EvidenceItemPeople people,
        DateOnly doneOn, bool orderUnseen, bool groundUnseen)
        => (_request, _verdict, _people, _doneOn, _orderUnseen, _groundUnseen) = (request, verdict, people, doneOn, orderUnseen, groundUnseen);

    /// <summary>Reads what the confirmation is checked with. Before the confirmation is recorded: it is judged by what was so until then.</summary>
    /// <param name="item">The item, read tracked before this (<see cref="EvidenceDispositionChecks"/>).</param>
    /// <param name="destruction">The act the item waits for the witness of.</param>
    public static async Task<EvidenceDestructionConfirmation> ReadAsync(IApplicationDbContext db, ICurrentUserContext user, IAgencyTimeZoneProvider timeZones, Guid agencyId,
        EvidenceItem item, EvidenceCustodyEvent destruction, CancellationToken cancellationToken)
    {
        var request = await EvidenceDispositionAccess.LoadAsync(db, agencyId, destruction.DispositionRequestId ?? Guid.Empty, cancellationToken)
            ?? throw new InvalidOperationException(EvidenceDispositionAccess.NotFoundMessage);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var checks = await EvidenceDispositionChecks.ReadAsync(db, timeZones, settings, agencyId, [item], cancellationToken);
        return new EvidenceDestructionConfirmation(request, checks.VerdictAtConfirmation(item.Id, request.Kind, request.Terms), checks.People[item.Id],
            EvidenceItemRules.AgencyDate(timeZones, agencyId, destruction.OccurredAtUtc),
            orderUnseen: request.Terms.CourtOrderId is { } order && (await EvidenceDispositionAccess.OrdersUnseenAsync(db, user, [request], cancellationToken)).Contains(order),
            groundUnseen: settings.EvidenceDispositionLaws.Count > 0);
    }

    /// <summary>The destruction has its witness, so the request takes it, or a refusal with everything that stands in the way.</summary>
    public void CarryOut(EvidenceCustodyEvent destruction, EvidenceCustodyEvent confirmation, DateTime nowUtc)
    {
        _request.RequireOpen();
        var carriedOut = new EvidenceCarriedOut(destruction, confirmation, _verdict, _people, _doneOn);
        var problems = _request.CarryOutProblems(destruction.EvidenceItemId, carriedOut.Asked, _verdict, _people);
        // What is wrong with an order is for those who may know that there is one.
        if (_orderUnseen && problems.Any(p => p.Code == EvidenceDispositionCodes.Order))
            throw new DomainException(EvidenceDispositionAccess.UnseenCode, EvidenceDispositionAccess.UnseenMessage);
        if (problems.Count > 0)
            throw new DomainException(problems[0].Code, string.Join(" ", problems.Select(p => _groundUnseen && _tellTheGround.Contains(p.Code) ? SeeTheRequest : p.Message).Distinct()));
        _request.CarryOut(null, [carriedOut], nowUtc);
    }
}
