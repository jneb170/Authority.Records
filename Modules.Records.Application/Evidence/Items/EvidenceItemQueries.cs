using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Items;

/// <summary>
/// One evidence item (roadmap 1.11), or null when the caller may not see it (D24: <c>evidence.read</c>'s scope, and for an item
/// from a restricted report a custodian within it or a user who qualifies for the report). The report is shown only to a reader
/// who may see that report, so a custodian who does not qualify sees the item without it; the view names the item, and its report
/// when it shows it. Of an item from a report a court sealed, a custodian of evidence is told the tag, the shelf and "legal hold"
/// (<see cref="EvidenceItemDto.TagOnly"/>, roadmap 1.20).
/// </summary>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.EvidenceItem, SubjectKey = nameof(ItemId))]
public sealed record GetEvidenceItemQuery(Guid ItemId) : IRequest<EvidenceItemDto?>;

/// <summary>
/// An item's chain of custody, every event in sequence (D6), or null when the caller may not see the item, or is told of it by its tag alone.
/// </summary>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.EvidenceItem, SubjectKey = nameof(ItemId))]
public sealed record GetEvidenceChainQuery(Guid ItemId) : IRequest<EvidenceChainDto?>;

/// <summary>
/// One page of the agency's evidence items the caller sees, filtered and sorted in the database (the spec's request table):
/// <paramref name="Status"/>, <paramref name="LocationId"/> (that location and every one beneath it),
/// <paramref name="CustodyReason"/>, <paramref name="RetentionClass"/>, <paramref name="HeldByMe"/> (items the caller holds),
/// <paramref name="Overdue"/> (out past their due date on the agency's calendar), and the report (<paramref name="OwnerType"/>
/// and <paramref name="OwnerId"/>), <paramref name="OnHold"/> (active items under any hold, placed or derived, whatever of it the
/// caller may know: PR 4a), <paramref name="Eligible"/> (in storage, under no hold, its keeping time passed: PR 4b, D13). Sorted by
/// tag, intake time or due date (<see cref="EvidenceListSortFields"/>), the tag breaking ties.
/// </summary>
/// <remarks>
/// An item told by its tag alone (<see cref="EvidenceItemListItemDto.TagOnly"/>) is found by what is told of it: with no filter, by where it
/// is kept, as held by the caller, and as on hold, which it is said to be. Any other filter leaves it out, whether or not it would match,
/// and sorted by intake or due date it comes last, by tag: its place would tell the day.
/// </remarks>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.List)]
public sealed record GetEvidenceItemsPageQuery(
    EvidenceStatus? Status = null,
    Guid? LocationId = null,
    EvidenceCustodyReason? CustodyReason = null,
    [property: AuditKeep] string? RetentionClass = null,
    bool HeldByMe = false,
    bool Overdue = false,
    bool OnHold = false,
    bool Eligible = false,
    [property: AuditKeep] string? OwnerType = null,
    Guid? OwnerId = null,
    [property: AuditKeep] string SortField = EvidenceListSortFields.Intake,
    bool SortDescending = true,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<EvidenceItemListItemDto>>
{
    /// <summary>
    /// For a file that leaves the screen: an item of a sealed report is told by its tag alone, whoever asks (<see cref="EvidenceItemRules.OfSealedReports"/>), so
    /// the file of a custodian of records is the property room's. Internal: no request from outside sets it.
    /// </summary>
    internal bool ForPaper { get; init; }
}

/// <summary>The columns the evidence list sorts by.</summary>
public static class EvidenceListSortFields
{
    public const string Tag = "tag";
    public const string Intake = "intake";
    public const string Due = "due";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Tag, Intake, Due };
}

/// <summary>
/// The item whose tag is <paramref name="Tag"/>, typed or scanned (D3, D20): a list of none or one. A tag is a code printed on a
/// bag, not an identifier of a person, so it is kept in the audit row as typed.
/// </summary>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.Search)]
public sealed record FindEvidenceByTagQuery([property: AuditKeep] string Tag) : IRequest<IReadOnlyList<EvidenceItemListItemDto>>;

/// <summary>
/// What waits on the signed-in user (D5, D7): the items they hold, hand-offs on their way to them, submissions handed to them as
/// custodian to accept or reject, acts they are named to witness, and their submissions not yet accepted, each by tag, at most
/// <see cref="ListPaging.MaxPageSize"/> of each.
/// </summary>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.List)]
public sealed record GetMyEvidenceQuery : IRequest<MyEvidenceDto>;

public sealed class GetEvidenceItemsPageValidator : AbstractValidator<GetEvidenceItemsPageQuery>
{
    public GetEvidenceItemsPageValidator()
    {
        this.AddPagingRules(q => q.PageNumber, q => q.PageSize);
        RuleFor(q => q.SortField).Must(EvidenceListSortFields.All.Contains).WithMessage("Unknown sort column.");
        RuleFor(q => q.Status).IsInEnum().When(q => q.Status is not null);
        RuleFor(q => q.CustodyReason).IsInEnum().When(q => q.CustodyReason is not null);
        RuleFor(q => q.RetentionClass).Must(c => EvidenceRetentionClasses.Find(c) is not null).When(q => q.RetentionClass is not null)
            .WithMessage($"The class is one of {string.Join(", ", EvidenceRetentionClasses.All)}.");
        RuleFor(q => q.OwnerType).Must(InvolvementOwnerTypes.IsSupported).When(q => q.OwnerType is not null)
            .WithMessage("The report is an incident, arrest or citation.");
        RuleFor(q => q.OwnerType).NotNull().When(q => q.OwnerId is not null).WithMessage("Name the report's type with its id.");
    }
}

public sealed class FindEvidenceByTagValidator : AbstractValidator<FindEvidenceByTagQuery>
{
    public FindEvidenceByTagValidator()
    {
        RuleFor(q => q.Tag).Must(t => EvidenceTags.NormalizePrePrinted(t) is not null)
            .WithMessage($"A tag is {EvidenceTags.MinLength} to {EvidenceTags.MaxLength} letters, digits and dashes.");
    }
}

/// <summary>Maps items to what the lists show, the report named only to a reader who may see that report.</summary>
internal static class EvidenceItemViews
{
    /// <summary>
    /// The reports of <paramref name="items"/> the caller may see: of a kind their roles read, and the record itself seen through
    /// the read filters (its scope, restrictions and deletion), so a report outside a narrowed read is not named by the evidence
    /// taken in from it.
    /// </summary>
    public static Task<IReadOnlySet<Guid>> VisibleReportsAsync(IApplicationDbContext db, IEnumerable<EvidenceItem> items,
        CancellationToken cancellationToken) => VisibleReportsAsync(db, items.Select(i => (i.OwnerType, i.OwnerId)), cancellationToken);

    /// <summary>Of <paramref name="reports"/>, those the caller may see, as above.</summary>
    public static async Task<IReadOnlySet<Guid>> VisibleReportsAsync(IApplicationDbContext db, IEnumerable<(string OwnerType, Guid OwnerId)> reports,
        CancellationToken cancellationToken)
    {
        var access = db.Access;
        var visible = new HashSet<Guid>();
        foreach (var kind in reports.GroupBy(i => i.OwnerType).Where(g => access.CanReadOwner(g.Key)))
        {
            var ids = kind.Select(i => i.OwnerId).Distinct().ToList();
            visible.UnionWith(kind.Key switch
            {
                InvolvementOwnerTypes.Incident => await db.Incidents.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(cancellationToken),
                InvolvementOwnerTypes.Arrest => await db.Arrests.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(cancellationToken),
                InvolvementOwnerTypes.Citation => await db.Citations.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(cancellationToken),
                _ => [],
            });
        }
        return visible;
    }

    public static IQueryable<EvidenceItem> Ordered(IQueryable<EvidenceItem> query, string sortField, bool descending) => sortField switch
    {
        EvidenceListSortFields.Tag => descending ? query.OrderByDescending(i => i.TagNumber) : query.OrderBy(i => i.TagNumber),
        // Items with no due date last either way, on SQLite and PostgreSQL alike (which put nulls at opposite ends).
        EvidenceListSortFields.Due => descending
            ? query.OrderBy(i => i.DueOn == null).ThenByDescending(i => i.DueOn).ThenByDescending(i => i.TagNumber)
            : query.OrderBy(i => i.DueOn == null).ThenBy(i => i.DueOn).ThenBy(i => i.TagNumber),
        _ => descending
            ? query.OrderByDescending(i => i.SubmittedAtUtc).ThenByDescending(i => i.TagNumber)
            : query.OrderBy(i => i.SubmittedAtUtc).ThenBy(i => i.TagNumber),
    };

    /// <summary>
    /// <paramref name="query"/>, of items seen and items told by their tag alone, in the order asked for: the latter last, by tag, unless the
    /// order is by tag.
    /// </summary>
    public static IQueryable<EvidenceItem> OrderedWithTagOnly(IQueryable<Guid> tagOnly, IQueryable<EvidenceItem> query, string sortField, bool descending)
    {
        if (sortField == EvidenceListSortFields.Tag)
            return Ordered(query, sortField, descending);
        var shownFirst = query.OrderBy(i => tagOnly.Contains(i.Id));
        return (sortField, descending) switch
        {
            (EvidenceListSortFields.Due, true) => shownFirst.ThenBy(i => tagOnly.Contains(i.Id) || i.DueOn == null)
                .ThenByDescending(i => tagOnly.Contains(i.Id) ? null : i.DueOn).ThenByDescending(i => i.TagNumber),
            (EvidenceListSortFields.Due, false) => shownFirst.ThenBy(i => tagOnly.Contains(i.Id) || i.DueOn == null)
                .ThenBy(i => tagOnly.Contains(i.Id) ? null : i.DueOn).ThenBy(i => i.TagNumber),
            (_, true) => shownFirst.ThenByDescending(i => tagOnly.Contains(i.Id) ? null : (DateTime?)i.SubmittedAtUtc).ThenByDescending(i => i.TagNumber),
            _ => shownFirst.ThenBy(i => tagOnly.Contains(i.Id) ? null : (DateTime?)i.SubmittedAtUtc).ThenBy(i => i.TagNumber),
        };
    }

    /// <summary>Items as a list shows them to the caller, whichever way they are told of each, or as a paper of theirs does.</summary>
    public static async Task<List<EvidenceItemListItemDto>> ToListItemsAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyCollection<EvidenceItem> items, CancellationToken cancellationToken, bool forPaper = false)
    {
        var ids = items.Select(i => i.Id).ToList();
        var tagOnly = forPaper
            ? await EvidenceItemRules.TagOnlyOnPaperAsync(db, agencyId, ids, cancellationToken)
            : await EvidenceItemRules.TagOnlyAmongAsync(db, agencyId, ids, cancellationToken);
        var reports = await VisibleReportsAsync(db, items.Where(i => !tagOnly.Contains(i.Id)), cancellationToken);
        return items.Select(i => tagOnly.Contains(i.Id) ? TagOnly(i) : ToListItem(i, reports)).ToList();
    }

    private static EvidenceItemListItemDto TagOnly(EvidenceItem i) => new(
        i.Id, i.TagNumber, TagOnly: true, Status: null, DisposedKind: null, CustodyReason: null, CategoryCode: null, RetentionClass: null,
        PropertyDescriptionCode: null, i.LocationId, i.LocationPath, HolderUserId: null, HolderUserName: null, HolderPartyCode: null,
        PendingReceiverUserId: null, PendingWitnessUserId: null, PendingMissingEventId: null, DueOn: null, OwnerType: null, OwnerId: null,
        ReportItemNumber: null, SubmittedByUserId: null, SubmittedAtUtc: null, Version: null);

    /// <summary>An item the caller sees (<see cref="EvidenceItemRules.Visible"/>).</summary>
    public static EvidenceItemListItemDto ToListItem(EvidenceItem i, IReadOnlySet<Guid> visibleReports)
    {
        var showsReport = visibleReports.Contains(i.OwnerId);
        return new EvidenceItemListItemDto(i.Id, i.TagNumber, TagOnly: false, i.Status, i.DisposedKind, i.CustodyReason, i.CategoryCode, i.RetentionClass,
            i.IntakeCopy.PropertyDescriptionCode, i.LocationId, i.LocationPath, i.HolderUserId, i.HolderUserName, i.HolderPartyCode,
            i.PendingReceiverUserId, i.PendingWitnessUserId, i.PendingMissingEventId, i.DueOn,
            showsReport ? i.OwnerType : null, showsReport ? i.OwnerId : null, showsReport ? i.ReportItemNumber : null,
            i.SubmittedByUserId, i.SubmittedAtUtc, i.Version);
    }
}

public sealed class GetEvidenceItemHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<GetEvidenceItemQuery, EvidenceItemDto?>
{
    public async Task<EvidenceItemDto?> Handle(GetEvidenceItemQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var item = await EvidenceItemRules.VisibleOrTagOnly(db, agencyId).AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == request.ItemId, cancellationToken);
        if (item is null)
            return null;
        if ((await EvidenceItemRules.TagOnlyAmongAsync(db, agencyId, [item.Id], cancellationToken)).Count > 0)
            return EvidenceItemDto.OfTagOnly(item);

        var showsReport = (await EvidenceItemViews.VisibleReportsAsync(db, [item], cancellationToken)).Contains(item.OwnerId);
        var copy = item.IntakeCopy;
        // Roadmap 1.9 D24: a copy taken from a vehicle record withholds the vehicle's identifiers from a reader of no vehicles.
        var withheld = copy.TakenFromVehicle && !currentUser.HasPermission(Permissions.VehicleRead);
        // Roadmap 1.27: a victim with a pseudonym in force on the report is not named in the description to a reader who may not see it.
        var incidents = await ScreenPseudonyms.IncidentsOfAsync(db, item.OwnerType, item.OwnerId, cancellationToken);
        var screen = (await ScreenPseudonyms.LoadAsync(db, currentUser, incidents, cancellationToken)).For(incidents);
        // A description is the report's: shown only with it.
        var description = showsReport ? screen.Text(copy.Description) : null;
        // Nor is a vehicle that leads back to one identified, by its numbers or by the item, whose page names it (the owner's ruling of 23 December
        // 2026), whether or not the report is shown.
        var ofVictim = !screen.IsNothing && screen.HidesVehicle(
            (await VictimVehicles.OfPropertyAsync(db, [item.PropertyItemId], cancellationToken)).GetValueOrDefault(item.PropertyItemId), vin: copy.SerialNumberAsMarked);

        return new EvidenceItemDto(
            item.Id, item.TagNumber, TagOnly: false, ofVictim ? null : item.PropertyItemId,
            showsReport ? item.OwnerType : null, showsReport ? item.OwnerId : null, showsReport ? item.ReportItemNumber : null,
            item.CustodyReason, item.CategoryCode, item.RetentionClass, item.SeizureBasis, item.IsFromPawnshop,
            new EvidenceIntakeCopyDto(copy.PropertyDescriptionCode, copy.IsIdentifiable, copy.ArticleTypeCode,
                withheld ? null : copy.Make, withheld ? null : copy.Model,
                withheld || ofVictim ? PropertySerialStates.Unknown : copy.SerialNumberState,
                withheld || ofVictim ? null : copy.SerialNumberAsMarked, withheld || ofVictim ? null : copy.OwnerAppliedNumberAsMarked,
                withheld ? null : copy.Color, copy.Size, description, copy.GunTypeCode, copy.GunMakeCode, copy.Caliber, copy.BarrelLength,
                ofVictim ? 0 : copy.SourceRecordNumber, copy.CopiedAtUtc, withheld) { VictimVehicleWithheld = ofVictim },
            item.Quantity, item.PackagingCode, item.SealNumber, item.CurrencyAmount, item.GrossWeight, item.WeightUnit, item.Notes,
            item.SubmittedByUserId, item.SubmittedByName, item.SubmittedByNumber, item.SubmittedAtUtc,
            item.IntakeWitnessUserId, item.IntakeWitnessConfirmedAtUtc,
            item.Status, item.DisposedKind, item.ReviewOn,
            item.LocationId, item.LocationPath, item.HolderUserId, item.HolderUserName, item.HolderUserNumber,
            item.HolderPartyCode, item.HolderPartyPersonName, item.HolderPartyPersonNumber,
            item.PendingReceiverUserId, item.PendingHandOffEventId, item.DueOn,
            item.PendingWitnessUserId, item.PendingWitnessEventId, item.PendingMissingEventId, item.PendingReclassificationEventId,
            item.LastSequence, item.Version);
    }
}

public sealed class GetEvidenceChainHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<GetEvidenceChainQuery, EvidenceChainDto?>
{
    public async Task<EvidenceChainDto?> Handle(GetEvidenceChainQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var item = await EvidenceItemRules.Visible(db, agencyId).AsNoTracking()
            .Where(i => i.Id == request.ItemId)
            .Select(i => new { i.Id, i.TagNumber, i.JurisdictionId })
            .FirstOrDefaultAsync(cancellationToken);
        if (item is null)
            return null;

        var events = await EvidenceItemRules.ChainAsync(db, agencyId, item.Id, cancellationToken);
        var (recipient, hidden, wordsHidden) = await EvidenceRecipients.OfChainAsync(db, currentUser, agencyId, events, cancellationToken);
        if (recipient is { } person && !hidden)
            await EvidenceRecipients.RecordShownAsync(db, currentUser, item.JurisdictionId, [person], cancellationToken);
        // One reason and one reference are typed for every item a request disposes of: on one with an item from a report sealed to them (1.20)
        // they may be about that item.
        var withSealed = await EvidenceRecipients.WithSealedItemAsync(db, agencyId,
            events.Select(e => e.DispositionRequestId).OfType<Guid>().Distinct().ToList(), cancellationToken);
        bool WithholdsWords(EvidenceCustodyEvent e) =>
            wordsHidden && e.RecipientName is not null || e.DispositionRequestId is { } on && withSealed.Contains(on);
        // An event is corrected at most once (the replay refuses a second correction of it).
        var correctedBy = events.Where(e => e.CorrectsEventId is not null).ToDictionary(e => e.CorrectsEventId!.Value, e => e.Id);
        return new EvidenceChainDto(item.Id, item.TagNumber, events.Select(e => new EvidenceCustodyEventDto(
            e.Id, e.Sequence, e.Kind, e.OccurredAtUtc, e.RecordedAtUtc, e.IsLateEntry,
            e.RecordedByUserId, e.RecordedByName, e.RecordedByNumber,
            EvidenceEndpointDto.Of(e.From), EvidenceEndpointDto.Of(e.To),
            e.PurposeCode, e.DueOn, WithholdsWords(e) ? null : e.ExternalReference, e.SealIntact,
            EvidenceValuesDto.Of(e.OldPackage), EvidenceValuesDto.Of(e.NewPackage),
            EvidenceClassificationDto.Of(e.OldClassification), EvidenceClassificationDto.Of(e.NewClassification),
            e.WitnessUserId, e.WitnessName, e.WitnessNumber, e.RefersToEventId, e.CorrectsEventId,
            correctedBy.TryGetValue(e.Id, out var by) ? by : null,
            // Why a return was recorded late, and who took it, may name whom it went back to, or was to before.
            WithholdsWords(e) ? null : e.Reason,
            e.DispositionRequestId, e.ReviewOn, e.DestructionMethodCode, e.Attested,
            hidden ? null : e.RecipientName, wordsHidden ? null : e.ReceivedByName, e.IdentificationSeen, RecipientNotShown: hidden && e.RecipientName is not null,
            WordsWithheld: WithholdsWords(e))).ToList());
    }
}

public sealed class GetEvidenceItemsPageHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IAgencyTimeZoneProvider timeZones) : IRequestHandler<GetEvidenceItemsPageQuery, PagedResult<EvidenceItemListItemDto>>
{
    public async Task<PagedResult<EvidenceItemListItemDto>> Handle(GetEvidenceItemsPageQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        // One told by its tag alone answers to no filter that would tell more of it.
        var tellsMore = request is { Status: not null } or { CustodyReason: not null } or { RetentionClass: not null } or { Overdue: true } or { Eligible: true }
            or { OwnerType: not null };
        var tagOnly = request.ForPaper ? EvidenceItemRules.OfSealedReports(db, agencyId) : EvidenceItemRules.TagOnly(db, agencyId);
        var tagOnlyIds = tagOnly.Select(i => i.Id);
        var withTagOnly = !tellsMore && await tagOnly.AnyAsync(cancellationToken);
        var query = (withTagOnly ? EvidenceItemRules.VisibleOrTagOnly(db, agencyId)
            : request.ForPaper ? EvidenceItemRules.Visible(db, agencyId).Where(i => !tagOnlyIds.Contains(i.Id)) : EvidenceItemRules.Visible(db, agencyId)).AsNoTracking();
        if (request.Status is { } status)
            query = query.Where(i => i.Status == status);
        if (request.LocationId is { } locationId)
        {
            var path = await db.EvidenceStorageLocations.AsNoTracking()
                .Where(l => l.AgencyId == agencyId && l.Id == locationId)
                .Select(l => l.Path)
                .FirstOrDefaultAsync(cancellationToken);
            var subtree = db.EvidenceStorageLocations.Where(l => l.AgencyId == agencyId && path != null && l.Path.StartsWith(path)).Select(l => l.Id);
            query = query.Where(i => i.LocationId != null && subtree.Contains(i.LocationId.Value));
        }
        if (request.CustodyReason is { } reason)
            query = query.Where(i => i.CustodyReason == reason);
        if (EvidenceRetentionClasses.Find(request.RetentionClass) is { } retentionClass)
            query = query.Where(i => i.RetentionClass == retentionClass);
        if (request.HeldByMe)
        {
            var me = tenant.GetUserId();
            query = query.Where(i => i.HolderUserId == me);
        }
        if (request.Overdue)
        {
            var today = EvidenceItemRules.AgencyDate(timeZones, agencyId, DateTime.UtcNow);
            query = query.Where(i => (i.Status == EvidenceStatus.CheckedOut || i.Status == EvidenceStatus.InTransit) && i.DueOn != null && i.DueOn < today);
        }
        if (request.OnHold)
            query = EvidenceHoldFacts.WhereOnHold(db, query, withTagOnly ? tagOnlyIds : null);
        if (request.Eligible)
            query = (await EvidenceEligibility.ReadAsync(db, timeZones, agencyId, cancellationToken)).WhereEligible(query);
        if (request.OwnerType is { } ownerType)
        {
            // Only the reports the caller may see (their kind, and the record itself through its own visibility: scope,
            // restrictions, deletion), as the items name them: a filter by a report they may not see would tie the items to it.
            var reports = VisibleReportIds(ownerType);
            query = query.Where(i => i.OwnerType == ownerType && reports.Contains(i.OwnerId));
            if (request.OwnerId is { } ownerId)
                query = query.Where(i => i.OwnerId == ownerId);
        }

        var ordered = withTagOnly
            ? EvidenceItemViews.OrderedWithTagOnly(tagOnlyIds, query, request.SortField, request.SortDescending)
            : EvidenceItemViews.Ordered(query, request.SortField, request.SortDescending);
        var (rows, totalCount, page) = await ordered.ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        return new PagedResult<EvidenceItemListItemDto>(await EvidenceItemViews.ToListItemsAsync(db, agencyId, rows, cancellationToken, request.ForPaper), totalCount, page,
            request.PageSize);
    }

    /// <summary>
    /// The ids of the reports of <paramref name="ownerType"/> the caller may see: none of a kind their roles do not read. It says so
    /// itself, not by the read filters, which the on-hold and eligible filters switch off for the whole query (<c>WhereOnHold</c>).
    /// </summary>
    private IQueryable<Guid> VisibleReportIds(string ownerType) => !db.Access.CanReadOwner(ownerType)
        ? db.Incidents.Where(_ => false).Select(x => x.Id)
        : ownerType switch
        {
            InvolvementOwnerTypes.Incident => db.Incidents.WhereVisibleTo(db.Access).Where(x => !x.IsDeleted).Select(x => x.Id),
            InvolvementOwnerTypes.Arrest => db.Arrests.WhereVisibleTo(db.Access).Where(x => !x.IsDeleted).Select(x => x.Id),
            InvolvementOwnerTypes.Citation => db.Citations.WhereVisibleTo(db.Access).Where(x => !x.IsDeleted).Select(x => x.Id),
            _ => db.Incidents.Where(_ => false).Select(x => x.Id),
        };
}

public sealed class FindEvidenceByTagHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<FindEvidenceByTagQuery, IReadOnlyList<EvidenceItemListItemDto>>
{
    public async Task<IReadOnlyList<EvidenceItemListItemDto>> Handle(FindEvidenceByTagQuery request, CancellationToken cancellationToken)
    {
        var tag = EvidenceTags.NormalizePrePrinted(request.Tag);
        if (tag is null)
            return [];
        var agencyId = tenant.GetAgencyId();
        var item = await EvidenceItemRules.VisibleOrTagOnly(db, agencyId).AsNoTracking()
            .FirstOrDefaultAsync(i => i.TagNumber == tag, cancellationToken);
        return item is null ? [] : await EvidenceItemViews.ToListItemsAsync(db, agencyId, [item], cancellationToken);
    }
}

public sealed class GetMyEvidenceHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetMyEvidenceQuery, MyEvidenceDto>
{
    public async Task<MyEvidenceDto> Handle(GetMyEvidenceQuery request, CancellationToken cancellationToken)
    {
        var me = tenant.GetUserId();
        var agencyId = tenant.GetAgencyId();
        var visible = EvidenceItemRules.Visible(db, agencyId).AsNoTracking();
        async Task<IReadOnlyList<EvidenceItemListItemDto>> Read(IQueryable<EvidenceItem> query) =>
            await EvidenceItemViews.ToListItemsAsync(db, agencyId,
                await query.OrderBy(i => i.TagNumber).Take(ListPaging.MaxPageSize).ToListAsync(cancellationToken), cancellationToken);

        // A submission waits for acceptance in a drop locker or handed to a custodian (pending); a rejected one is back with its
        // submitter, who holds it to submit again.
        var waiting = visible.Where(i => i.Status == EvidenceStatus.Submitted && (i.LocationId != null || i.PendingReceiverUserId != null));
        return new MyEvidenceDto(
            // One told by its tag alone too: they have it, and it has to come back.
            await Read(EvidenceItemRules.VisibleOrTagOnly(db, agencyId).AsNoTracking().Where(i => i.HolderUserId == me && !(i.Status == EvidenceStatus.Submitted && i.PendingReceiverUserId != null))),
            await Read(visible.Where(i => i.PendingReceiverUserId == me && i.Status != EvidenceStatus.Submitted)),
            await Read(waiting.Where(i => i.PendingReceiverUserId == me)),
            await Read(visible.Where(i => i.PendingWitnessUserId == me)),
            await Read(waiting.Where(i => i.SubmittedByUserId == me)));
    }
}
