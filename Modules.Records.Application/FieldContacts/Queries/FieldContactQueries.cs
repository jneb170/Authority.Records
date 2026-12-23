using System.Linq.Expressions;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.FieldContacts.Queries;

/// <summary>What a field contact form offers (D24): the kinds, the agency's reasons and actions, and its labels for the roles.</summary>
[RequiresPermission(Permissions.FieldContactRead)]
[Audited(AuditKind.Reference)]
public sealed record GetFieldContactOptionsQuery : IRequest<FieldContactOptionsDto>;

/// <summary>
/// Who holds a contact's edit lock, for the refusal of a change another user's lock stops and for the lock's own routes; null
/// for a contact the caller cannot see, which the trail records as not found. The contact's view carries it with the rest.
/// </summary>
[RequiresPermission(Permissions.FieldContactRead)]
[Audited(AuditKind.Reference, Subject = AuditSubjects.FieldContact, SubjectKey = nameof(FieldContactId))]
public sealed record GetFieldContactLockQuery(Guid FieldContactId) : IRequest<FieldContactLockDto?>, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.FieldContact(FieldContactId)];
}

/// <summary>One contact with everyone on it (D9: the only answer that names more than one person), by its id.</summary>
[RequiresPermission(Permissions.FieldContactRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.FieldContact, SubjectKey = nameof(FieldContactId), OpensRecord = true)]
public sealed record GetFieldContactByIdQuery(Guid FieldContactId) : IRequest<FieldContactDto?>;

/// <summary>As <see cref="GetFieldContactByIdQuery"/>, by the contact's record number.</summary>
[RequiresPermission(Permissions.FieldContactRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.FieldContact, SubjectKey = nameof(RecordNumber), OpensRecord = true)]
public sealed record GetFieldContactByRecordNumberQuery(long RecordNumber) : IRequest<FieldContactDto?>;

/// <summary>
/// A page of the agency's contacts the caller may see, newest first. None of its filters takes typed text: a contact is found by
/// a person, a vehicle or a place through the contact search (<see cref="SearchFieldContactsQuery"/>), which is audited as one.
/// </summary>
/// <param name="StopReason">A code of the state's stop reasons: the stops made for it (A7 a).</param>
/// <param name="HasStopData">Only contacts that hold stop data, complete or not (true), or motor vehicle stops that hold none (false).</param>
/// <param name="AwaitingReviewOnly">Submitted, not reviewed, and one the agency sends to its reviewers (D11), whoever may review them.</param>
/// <param name="From">Contacts on or after this day in the agency's time zone.</param>
/// <param name="To">Contacts on or before this day.</param>
/// <param name="DeletedOnly">Deleted contacts in place of the others, for those who may see them; nothing for anyone else (1.3 D30).</param>
[RequiresPermission(Permissions.FieldContactRead)]
[Audited(AuditKind.List)]
public sealed record GetFieldContactsPageQuery(
    IReadOnlyList<FieldContactKind>? Kinds = null,
    Guid? ReasonId = null,
    FieldContactStatus? Status = null,
    bool AwaitingReviewOnly = false,
    Guid? ReportingOfficerUserId = null,
    DateOnly? From = null,
    DateOnly? To = null,
    bool DeletedOnly = false,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize,
    [property: AuditKeep] string? StopReason = null,
    bool? HasStopData = null) : IRequest<PagedResult<FieldContactListItemDto>>
{
    /// <summary>Set only by the export, whose file replaces a victim's name itself whoever asks for it (1.19, D26): the rows as recorded.</summary>
    internal bool AsRecorded { get; init; }
}

/// <summary>
/// The contacts waiting for the caller to review (D11), the longest waiting first: those that await a review, that the caller's
/// <see cref="Permissions.FieldContactReview"/> reaches, and that they may mark reviewed. It offers nothing the review would
/// refuse, as the reports' queue.
/// </summary>
[RequiresPermission(Permissions.FieldContactReview)]
[ScopeCheckedInHandler("Lists only the contacts the reviewer's fieldcontact.review scope covers.")]
[Audited(AuditKind.List)]
public sealed record GetFieldContactReviewQueueQuery(int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize)
    : IRequest<PagedResult<FieldContactListItemDto>>;

/// <summary>
/// The contacts linked to an incident, arrest or citation (D8, D22), newest first, for a reader of both: a contact the caller may
/// not see is not there, and nothing says so. Needs the record's own read permission, checked in the handler.
/// </summary>
[RequiresPermission(Permissions.FieldContactRead)]
[Audited(AuditKind.List)]
public sealed record GetFieldContactsOnRecordQuery([property: AuditKeep] string RecordType, Guid RecordId)
    : IRequest<IReadOnlyList<FieldContactListItemDto>>, IAuditSubjectSource
{
    /// <summary>The report whose contacts are listed; the contacts are named by the answer.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(RecordType), RecordId)];
}

public sealed class GetFieldContactsPageQueryValidator : AbstractValidator<GetFieldContactsPageQuery>
{
    public GetFieldContactsPageQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleForEach(x => x.Kinds).IsInEnum();
        RuleFor(x => x.Status).IsInEnum().When(x => x.Status is not null);
        RuleFor(x => x.StopReason).MaximumLength(FieldContactStopData.CodeMaxLength);
        RuleFor(x => x.To).GreaterThanOrEqualTo(x => x.From).When(x => x.From is not null && x.To is not null)
            .WithMessage("The last day cannot be before the first.");
    }
}

public sealed class GetFieldContactReviewQueueQueryValidator : AbstractValidator<GetFieldContactReviewQueueQuery>
{
    public GetFieldContactReviewQueueQueryValidator() => this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
}

public sealed class GetFieldContactsOnRecordQueryValidator : AbstractValidator<GetFieldContactsOnRecordQuery>
{
    public GetFieldContactsOnRecordQueryValidator() =>
        RuleFor(x => x.RecordType).Must(FieldContactLink.RecordTypes.Contains).WithMessage("A contact is linked to an incident, an arrest or a citation.");
}

public sealed class GetFieldContactHandlers(IApplicationDbContext db, FieldContactPresenter presenter) :
    IRequestHandler<GetFieldContactByIdQuery, FieldContactDto?>,
    IRequestHandler<GetFieldContactByRecordNumberQuery, FieldContactDto?>
{
    public Task<FieldContactDto?> Handle(GetFieldContactByIdQuery request, CancellationToken cancellationToken) =>
        ReadAsync(c => c.Id == request.FieldContactId, cancellationToken);

    public Task<FieldContactDto?> Handle(GetFieldContactByRecordNumberQuery request, CancellationToken cancellationToken) =>
        ReadAsync(c => c.RecordNumber == request.RecordNumber, cancellationToken);

    private async Task<FieldContactDto?> ReadAsync(Expression<Func<FieldContact, bool>> which, CancellationToken cancellationToken)
    {
        // A deleted contact too, for those WhereVisibleTo lets see one: it is restored from its own view.
        var contact = await db.FieldContacts.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete]).WhereVisibleTo(db.Access)
            .FirstOrDefaultAsync(which, cancellationToken);
        return contact is null ? null : await presenter.ViewAsync(contact, cancellationToken);
    }
}

public sealed class FieldContactListHandlers(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyModules modules, FieldContactPresenter presenter) :
    IRequestHandler<GetFieldContactsPageQuery, PagedResult<FieldContactListItemDto>>,
    IRequestHandler<GetFieldContactReviewQueueQuery, PagedResult<FieldContactListItemDto>>,
    IRequestHandler<GetFieldContactsOnRecordQuery, IReadOnlyList<FieldContactListItemDto>>
{
    public async Task<PagedResult<FieldContactListItemDto>> Handle(GetFieldContactsPageQuery request, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, tenant.GetAgencyId(), cancellationToken);
        var contacts = Rows(deleted: request.DeletedOnly);
        if (request.Kinds is { Count: > 0 })
        {
            var kinds = request.Kinds.Select(k => k.ToString()).Distinct().ToList();
            contacts = contacts.Where(c => kinds.Contains(c.Kind));
        }
        if (request.ReasonId is { } reason)
        {
            // A stop whose stop data gives its reason is shown with that one (A7 a), and found by it.
            var byStopData = settings.State.StopDataCodes is not null;
            contacts = contacts.Where(c => c.ReasonId == reason && !(byStopData && c.StopReason != null));
        }
        if (request.StopReason is { } stopReason)
            contacts = contacts.Where(c => c.StopReason == stopReason);
        if (request.HasStopData is { } hasStopData)
            contacts = hasStopData
                ? contacts.Where(c => c.HasStopData)
                : contacts.Where(c => !c.HasStopData && c.Kind == nameof(FieldContactKind.MotorVehicleStop));
        if (request.Status is { } wanted)
        {
            var status = wanted.ToString();
            contacts = contacts.Where(c => c.ContactStatus == status);
        }
        if (request.AwaitingReviewOnly)
            contacts = contacts.WhereAwaitsReview(settings);
        if (request.ReportingOfficerUserId is { } officer)
            contacts = contacts.Where(c => db.OfficersOfRecord.Any(o => o.OwnerType == RestrictableRecordTypes.FieldContact && o.OwnerId == c.Id
                && o.Role == OfficerOfRecordRoles.Reporting && o.UserId == officer));

        var zone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));
        if (request.From is { } from)
        {
            var start = AgencyTimeZone.DayStartUtc(from, zone);
            contacts = contacts.Where(c => c.ContactedAtUtc >= start);
        }
        if (request.To is { } to && to < DateOnly.MaxValue)
        {
            var end = AgencyTimeZone.DayStartUtc(to.AddDays(1), zone);
            contacts = contacts.Where(c => c.ContactedAtUtc < end);
        }
        return await PageAsync(contacts.OrderByDescending(c => c.ContactedAtUtc).ThenByDescending(c => c.RecordNumber),
            request.PageNumber, request.PageSize, cancellationToken, request.AsRecorded);
    }

    public async Task<PagedResult<FieldContactListItemDto>> Handle(GetFieldContactReviewQueueQuery request, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, tenant.GetAgencyId(), cancellationToken);
        var waiting = Rows().WhereAwaitsReview(settings)
            .WhereInScope(db.Access, db.Access.ScopeFor(Permissions.FieldContactReview), c => c.Id, c => c.OwningUnitId);
        // FieldContactAuthority.EnsureMayMarkReviewed in SQL: another reviewer's, unless the agency lets authors approve their own.
        if (SeparationRules.IsOn(SeparationRules.AuthorApprover, settings))
        {
            var me = tenant.GetUserId();
            waiting = waiting.Where(c => c.CreatedBy != me
                && !db.FieldContacts.Any(f => f.Id == c.Id && f.SubmittedByUserId == me)
                && !db.OfficersOfRecord.Any(o => o.OwnerType == RestrictableRecordTypes.FieldContact && o.OwnerId == c.Id
                    && o.Role == OfficerOfRecordRoles.Reporting && o.UserId == me));
        }
        return await PageAsync(waiting.OrderBy(c => c.SubmittedAtUtc).ThenBy(c => c.RecordNumber),
            request.PageNumber, request.PageSize, cancellationToken);
    }

    public async Task<IReadOnlyList<FieldContactListItemDto>> Handle(GetFieldContactsOnRecordQuery request, CancellationToken cancellationToken)
    {
        var (recordType, recordId) = (request.RecordType, request.RecordId);
        var read = recordType switch
        {
            InvolvementOwnerTypes.Incident => Permissions.IncidentRead,
            InvolvementOwnerTypes.Arrest => Permissions.ArrestRead,
            _ => Permissions.CitationRead,
        };
        // Through PermissionRefusal, so an agency that switched the record's module off is told so, as the pipeline would tell it.
        if (!currentUser.HasPermission(read))
            throw PermissionRefusal.For(modules, db.Access.AgencyId, read);
        if (!await AgencyRecordAccess.CanAccessOwnerAsync(db, recordType, recordId, cancellationToken))
            throw new InvalidOperationException($"{recordType} not found.");

        var rows = await Rows()
            .Where(c => db.FieldContacts.Any(f => f.Id == c.Id && f.Links.Any(l => l.RecordType == recordType && l.RecordId == recordId)))
            .OrderByDescending(c => c.ContactedAtUtc).ThenByDescending(c => c.RecordNumber)
            .ToListAsync(cancellationToken);
        return await presenter.RowsAsync(rows, cancellationToken);
    }

    private IQueryable<FieldContactReadModel> Rows(bool deleted = false) =>
        db.FieldContactReadModels.AsNoTracking().WhereVisibleTo(db.Access).Where(c => c.IsDeleted == deleted);

    private async Task<PagedResult<FieldContactListItemDto>> PageAsync(
        IOrderedQueryable<FieldContactReadModel> ordered, int pageNumber, int pageSize, CancellationToken cancellationToken, bool asRecorded = false)
    {
        var (rows, totalCount, page) = await ordered.ReadPageAsync(pageNumber, pageSize, cancellationToken);
        return new PagedResult<FieldContactListItemDto>(
            await presenter.RowsAsync(rows, cancellationToken, asRecorded: asRecorded), totalCount, page, pageSize);
    }
}

public sealed class GetFieldContactOptionsHandler(IApplicationDbContext db, ITenantProvider tenant, ISender sender)
    : IRequestHandler<GetFieldContactOptionsQuery, FieldContactOptionsDto>
{
    public async Task<FieldContactOptionsDto> Handle(GetFieldContactOptionsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        string[] types = [PicklistTypes.FieldContactReason, PicklistTypes.FieldContactPersonRole, PicklistTypes.FieldContactAction];

        // A list the agency has never used is seeded with its defaults, as every picklist is on first use.
        var held = await db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && types.Contains(p.PicklistType))
            .Select(p => p.PicklistType)
            .Distinct()
            .ToListAsync(cancellationToken);
        foreach (var type in types.Except(held))
            await sender.Send(new SeedDefaultPicklistItemsCommand(type), cancellationToken);

        var items = await db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && p.IsActive && types.Contains(p.PicklistType))
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Label)
            .Select(p => new { p.Id, p.PicklistType, p.Value, p.Label })
            .ToListAsync(cancellationToken);
        var labels = items.Where(i => i.PicklistType == PicklistTypes.FieldContactPersonRole)
            .GroupBy(i => i.Value, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Label, StringComparer.Ordinal);

        var rules = await FieldContactRules.SubmitRulesAsync(db, agencyId, settings, cancellationToken);
        var review = FieldContactRules.ReviewMode(settings);
        return new FieldContactOptionsDto(
            Enum.GetValues<FieldContactKind>().Select(k => new FieldContactKindOptionDto(
                k, rules.BasisRequiredKinds.Contains(k), FieldContactReviewModes.GoesToReview(review, k, notableStop: false),
                k == FieldContactKind.MotorVehicleStop && settings.State.StopDataCodes is not null
                    && FieldContactReviewModes.GoesToReview(review, k, notableStop: true))).ToList(),
            items.Where(i => i.PicklistType == PicklistTypes.FieldContactReason)
                .Select(i => new FieldContactOptionDto(i.Id, i.Value, i.Label)).ToList(),
            Enum.GetValues<FieldContactPersonRole>().Select(r => new FieldContactRoleOptionDto(
                r, labels.GetValueOrDefault(r.ToString(), r.ToString()))).ToList(),
            items.Where(i => i.PicklistType == PicklistTypes.FieldContactAction)
                .Select(i => new FieldContactActionOptionDto(i.Id, i.Value, i.Label, rules.ActionsNeedingBasis.Contains(i.Id))).ToList(),
            StopDataOptionsDto.For(settings.State),
            settings.Effective(ConfigurationKeys.FieldContactSearchPurpose) == FieldContactSearchPurposes.Required);
    }
}

public sealed class GetFieldContactLockHandler(IApplicationDbContext db) : IRequestHandler<GetFieldContactLockQuery, FieldContactLockDto?>
{
    public async Task<FieldContactLockDto?> Handle(GetFieldContactLockQuery request, CancellationToken cancellationToken)
    {
        var contact = await db.FieldContacts.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(c => c.Id == request.FieldContactId)
            .Select(c => new { c.LockedByUserId, c.LockedAtUtc, c.AgencyId })
            .FirstOrDefaultAsync(cancellationToken);
        if (contact is null)
            return null;
        var timeout = await Common.LockTimeoutResolver.ResolveAsync(db, contact.AgencyId, cancellationToken);
        var live = contact.LockedByUserId is not null && contact.LockedAtUtc is { } at && at + timeout > DateTime.UtcNow;
        return new FieldContactLockDto(live, live ? contact.LockedByUserId : null);
    }
}
