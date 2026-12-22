using FluentValidation;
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
/// is checked against its state, holds, retention and the law's floors, and a refusal of any records none and names each item refused
/// (<see cref="EvidenceBatchRefusedException"/>), one already on another open request included. It moves nothing: the items wait for their
/// sign-offs and an approval.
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
/// Takes items off a request, at any step (D14), by whoever sees them, though not all of the request. The last one is not taken off: the
/// request is cancelled instead.
/// </summary>
[RequiresPermission(Permissions.EvidenceCustody)]
[Audited(AuditKind.Change)]
public sealed record RemoveDispositionItemsCommand(Guid RequestId, IReadOnlyList<Guid> ItemIds) : IRequest<EvidenceDispositionActed>, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => EvidenceDispositionActed.Subjects(RequestId, ItemIds);
}

/// <summary>
/// Cancels a request, with the reason (D14): a holder of <c>evidence.custody</c> or of <c>evidence.approve-disposition</c> who may read it,
/// though not all of it, since cancelling lets nothing go.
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

    /// <summary>A kind the agency cannot use yet is refused before anything else is asked.</summary>
    public static void RequireAvailable(EvidenceDispositionKind kind, AgencySettings settings)
    {
        if (EvidenceDispositionRules.NotAvailable(kind, settings.EvidenceStates) is { } problem)
            throw new DomainException(problem.Code, problem.Message);
    }
}

public sealed class RequestEvidenceDispositionHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IUserLookupService userNames,
    IAgencyTimeZoneProvider timeZones) : IRequestHandler<RequestEvidenceDispositionCommand, EvidenceDispositionOpened>
{
    public async Task<EvidenceDispositionOpened> Handle(RequestEvidenceDispositionCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        EvidenceDispositionBatch.RequireAvailable(request.Kind, settings);
        var now = DateTime.UtcNow;
        var today = EvidenceItemRules.AgencyDate(timeZones, agencyId, now);
        var terms = await EvidenceDispositionTermsCheck.CheckedAsync(db, agencyId, request.Kind, request.Terms, null, today, cancellationToken);

        var (items, refusals) = await EvidenceItemRules.NamedAsync(db, agencyId, request.ItemIds, request.Tags, cancellationToken);
        await refusals.RefuseRequestedAsync(db, agencyId, items, cancellationToken);
        var checks = await EvidenceDispositionChecks.ReadAsync(db, timeZones, settings, agencyId, items, cancellationToken);
        foreach (var item in items)
            refusals.Refuse(item, checks.Verdict(item.Id, request.Kind, terms).Problems);
        refusals.ThrowIfRefused(items);

        var disposition = EvidenceDispositionRequest.Open(tenant.GetJurisdictionId(), agencyId, request.Kind, items.Select(i => i.Id).ToList(),
            terms, actor, now, today);
        db.EvidenceDispositionRequests.Add(disposition);
        await db.SaveChangesAsync(cancellationToken);
        return new EvidenceDispositionOpened(disposition.Id, disposition.RecordNumber, disposition.TermsVersion, items.Select(i => i.Id).ToList());
    }
}

public sealed class ChangeDispositionRequestHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IUserLookupService userNames,
    IAgencyTimeZoneProvider timeZones) : IRequestHandler<ChangeDispositionRequestCommand, EvidenceDispositionChanged>
{
    public async Task<EvidenceDispositionChanged> Handle(ChangeDispositionRequestCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        var access = await EvidenceDispositionAccess.FindAsync(db, agencyId, actor.UserId, request.RequestId, cancellationToken);
        access.Request.RequireOpen(request.TermsVersion);
        access.RequireSeesAll();
        var disposition = access.Request;
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        EvidenceDispositionBatch.RequireAvailable(disposition.Kind, settings);
        var now = DateTime.UtcNow;
        var today = EvidenceItemRules.AgencyDate(timeZones, agencyId, now);
        var terms = await EvidenceDispositionTermsCheck.CheckedAsync(db, agencyId, disposition.Kind, request.Terms, disposition.Terms, today, cancellationToken);

        var (added, refusals) = await EvidenceItemRules.NamedAsync(db, agencyId, request.AddItemIds, request.AddTags, cancellationToken);
        await refusals.RefuseRequestedAsync(db, agencyId, added, cancellationToken);
        var onIt = disposition.OpenItemIds.Select(id => access.Seen[id]).ToList();
        var items = onIt.Concat(added.Where(a => !onIt.Contains(a))).ToList();
        var checks = await EvidenceDispositionChecks.ReadAsync(db, timeZones, settings, agencyId, items, cancellationToken);
        foreach (var item in items)
            refusals.Refuse(item, checks.Verdict(item.Id, disposition.Kind, terms).Problems);
        refusals.ThrowIfRefused(items);

        // Items first: changed terms set the sign-offs aside, and items are not added once there were any.
        var addedIds = added.Select(i => i.Id).ToList();
        if (addedIds.Count > 0)
            disposition.AddItems(request.TermsVersion, addedIds, actor, now);
        if (disposition.ChangeTerms(request.TermsVersion, terms, actor, now, today) || addedIds.Count > 0)
            await db.SaveChangesAsync(cancellationToken);
        return new EvidenceDispositionChanged(disposition.Id, disposition.RecordNumber, disposition.Status, disposition.TermsVersion, addedIds);
    }
}

public sealed class RemoveDispositionItemsHandler(IApplicationDbContext db, ITenantProvider tenant, IUserLookupService userNames)
    : IRequestHandler<RemoveDispositionItemsCommand, EvidenceDispositionActed>
{
    public async Task<EvidenceDispositionActed> Handle(RemoveDispositionItemsCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        var access = await EvidenceDispositionAccess.FindAsync(db, agencyId, actor.UserId, request.RequestId, cancellationToken);
        access.Request.RequireOpen();
        var refusals = new List<EvidenceBatchRefusal>();
        var items = access.Named(request.ItemIds, refusals);
        refusals.ThrowIfRefused(items);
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
        var access = await EvidenceDispositionAccess.FindAsync(db, agencyId, actor.UserId, request.RequestId, cancellationToken);
        access.Request.RequireOpen();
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
        var access = await EvidenceDispositionAccess.FindAsync(db, agencyId, actor.UserId, request.RequestId, cancellationToken);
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
    IUserLookupService userNames,
    IAgencyTimeZoneProvider timeZones) : IRequestHandler<RecordProsecutorSignOffCommand, EvidenceDispositionActed>
{
    public async Task<EvidenceDispositionActed> Handle(RecordProsecutorSignOffCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        DateOnly DateOf(DateTime atUtc) => EvidenceItemRules.AgencyDate(timeZones, agencyId, atUtc);
        if (request.Prosecutor.Problem(DateOf(DateTime.UtcNow)) is { } problem)
            throw new ValidationException([new FluentValidation.Results.ValidationFailure($"{nameof(request.Prosecutor)}.{problem.Field}", problem.Message)]);
        var access = await EvidenceDispositionAccess.FindAsync(db, agencyId, actor.UserId, request.RequestId, cancellationToken);
        access.Request.RequireOpen(request.TermsVersion);
        var refusals = new List<EvidenceBatchRefusal>();
        var items = access.Named(request.ItemIds, refusals);
        foreach (var item in items.Where(i => access.Request.IsOldDocument(i.Id, request.Prosecutor, DateOf)))
            refusals.Refuse(item, [new EvidenceDispositionProblem(EvidenceDispositionCodes.OldDocument, EvidenceDispositionRequest.OldDocumentMessage)]);
        refusals.ThrowIfRefused(items);
        access.Request.RecordProsecutorSignOff(request.TermsVersion, items.Select(i => i.Id).ToList(), request.Prosecutor, actor, DateTime.UtcNow, DateOf);
        await db.SaveChangesAsync(cancellationToken);
        return EvidenceDispositionActed.Of(access.Request);
    }
}

public sealed class DecideEvidenceDispositionHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IUserLookupService userNames,
    IAgencyTimeZoneProvider timeZones) : IRequestHandler<DecideEvidenceDispositionCommand, EvidenceDispositionActed>
{
    public async Task<EvidenceDispositionActed> Handle(DecideEvidenceDispositionCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        var access = await EvidenceDispositionAccess.FindAsync(db, agencyId, actor.UserId, request.RequestId, cancellationToken);
        access.Request.RequireOpen(request.TermsVersion);
        access.RequireSeesAll();
        var disposition = access.Request;
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        if (request.Approve)
            EvidenceDispositionBatch.RequireAvailable(disposition.Kind, settings);

        var refusals = new List<EvidenceBatchRefusal>();
        var items = access.Named(request.ItemIds, refusals);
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

        disposition.Decide(request.TermsVersion, request.Approve, decided, request.Note, actor, DateTime.UtcNow);
        // An act on an item, or a hold on it, at the same moment as its approval: one of the two conflicts and is read again.
        if (request.Approve)
            foreach (var item in items)
                db.TouchConcurrencyToken(item);
        await db.SaveChangesAsync(cancellationToken);
        return EvidenceDispositionActed.Of(disposition);
    }
}
