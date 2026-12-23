using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Organization.Queries;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Inventories;

/// <summary>
/// Opens a count of a storage location and every location beneath it (roadmap 1.11, D19): a line for each item the system places
/// there now, whoever may see it. An inventory needs <c>evidence.custody</c>, an audit <c>evidence.audit</c>; an audit's conductor
/// and witness are independent (<see cref="EvidenceInventory"/>). Refused (409) while another count of one of these locations is open.
/// </summary>
/// <param name="ConductorUserId">Who carries it out; whoever opens it when none is named.</param>
/// <param name="WitnessUserId">A second person present; never the conductor.</param>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.Change)]
public sealed record OpenEvidenceInventoryCommand(
    EvidenceInventoryKind Kind, Guid LocationId, Guid? ConductorUserId = null, Guid? WitnessUserId = null)
    : IRequest<EvidenceInventoryOpened>, IRateLimitedCommand;

/// <summary>
/// Records tags scanned in one of the counted locations, at most <see cref="EvidenceInventory.MaxScans"/> at a time, each compared
/// with where the system places its item now. A batch whose answer was lost is sent again: it changes nothing, unless a tag was
/// scanned elsewhere or its item moved in between, when it is a new scan.
/// </summary>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.Change, Subject = AuditSubjects.EvidenceInventory, SubjectKey = nameof(InventoryId))]
public sealed record RecordInventoryScansCommand(Guid InventoryId, Guid LocationId, IReadOnlyList<string> Tags)
    : IRequest<EvidenceInventoryScansRecorded>, IRateLimitedCommand;

/// <summary>
/// Completes a count: each expected item no scan found is missing, or moved during the count when a custody event moved it since.
/// It changes no item: a custodian resolves each discrepancy with ordinary custody acts (D19).
/// </summary>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.Change, Subject = AuditSubjects.EvidenceInventory, SubjectKey = nameof(InventoryId))]
public sealed record CompleteEvidenceInventoryCommand(Guid InventoryId) : IRequest;

/// <summary>
/// Cancels an open count, with the reason. Its lines stay. Whoever may run one of its kind and, for an inventory, whoever may audit:
/// one left open keeps every other count of the location out.
/// </summary>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.Change, Subject = AuditSubjects.EvidenceInventory, SubjectKey = nameof(InventoryId))]
public sealed record CancelEvidenceInventoryCommand(Guid InventoryId, [property: AuditRedact(AuditMask.Omit)] string Reason) : IRequest;

/// <summary>Which of a count's tags to read, by what the count says of them now.</summary>
public enum EvidenceInventoryShow
{
    /// <summary>What a custodian must resolve: found elsewhere, unexpected, unknown and missing.</summary>
    Discrepancies = 0,

    /// <summary>Expected and not scanned yet (none once the count is completed).</summary>
    StillToFind = 1,

    /// <summary>Not scanned, and moved by a custody event after the count opened.</summary>
    MovedDuringCount = 2,

    Found = 3,
    All = 4,
}

/// <summary>
/// One count (roadmap 1.11, D19), with its totals and a page of its tags, or null when there is none the caller may read: an audit
/// needs <c>evidence.audit</c>; an inventory that, <c>evidence.read</c> of the whole agency, <c>evidence.custody</c>, or a part in it.
/// An item the caller may not see shows as its tag only (D24).
/// </summary>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.EvidenceInventory, SubjectKey = nameof(InventoryId))]
public sealed record GetEvidenceInventoryQuery(
    Guid InventoryId, EvidenceInventoryShow Show = EvidenceInventoryShow.Discrepancies, int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize)
    : IRequest<EvidenceInventoryDto?>;

/// <summary>
/// One page of the agency's counts the caller may read, newest first unless asked otherwise. <paramref name="LocationId"/> keeps
/// the counts of that location and of every one beneath it.
/// </summary>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.List)]
public sealed record GetEvidenceInventoriesPageQuery(
    EvidenceInventoryStatus? Status = null,
    EvidenceInventoryKind? Kind = null,
    Guid? LocationId = null,
    [property: AuditKeep] string SortField = EvidenceInventorySortFields.Opened,
    bool SortDescending = true,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<EvidenceInventoryListItemDto>>;

/// <summary>
/// Who may be named as a count's witness, for the form that opens one (roadmap 1.11 PR 10b): the agency's other active users, as
/// <see cref="EvidencePeople.CountWitnessAsync"/> asks (the owner, 21 December 2026: any active user may stand by, a commander or an
/// auditor who does no act on evidence included). Told to who may open a count, of either kind, and to nobody else (403): unlike
/// <see cref="GetEvidencePeopleQuery"/>, it names people who have no part in evidence. An act on an item never takes its witness from here.
/// </summary>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetEvidenceInventoryWitnessesQuery : IRequest<IReadOnlyList<EvidenceInventoryWitnessDto>>;

/// <param name="Name">Their name; "User without a name" for an account with none set, never its email.</param>
public sealed record EvidenceInventoryWitnessDto(Guid UserId, string Name);

/// <summary>The columns the list of counts sorts by.</summary>
public static class EvidenceInventorySortFields
{
    public const string Opened = "opened";
    public const string Number = "number";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Opened, Number };
}

public sealed class OpenEvidenceInventoryValidator : AbstractValidator<OpenEvidenceInventoryCommand>
{
    public OpenEvidenceInventoryValidator()
    {
        RuleFor(c => c.Kind).IsInEnum();
        RuleFor(c => c.LocationId).NotEmpty();
        RuleFor(c => c.ConductorUserId).NotEqual(Guid.Empty);
        RuleFor(c => c.WitnessUserId).NotEqual(Guid.Empty);
    }
}

public sealed class RecordInventoryScansValidator : AbstractValidator<RecordInventoryScansCommand>
{
    public RecordInventoryScansValidator()
    {
        RuleFor(c => c.InventoryId).NotEmpty();
        RuleFor(c => c.LocationId).NotEmpty();
        RuleFor(c => c.Tags).NotEmpty().Must(t => t is null || t.Count <= EvidenceInventory.MaxScans)
            .WithMessage($"Scan 1 to {EvidenceInventory.MaxScans} tags at a time.");
        RuleForEach(c => c.Tags).Must(t => EvidenceTags.NormalizePrePrinted(t) is not null)
            .When(c => c.Tags is { Count: <= EvidenceInventory.MaxScans })
            .WithMessage($"A tag is {EvidenceTags.MinLength} to {EvidenceTags.MaxLength} letters, digits and dashes.");
    }
}

public sealed class CompleteEvidenceInventoryValidator : AbstractValidator<CompleteEvidenceInventoryCommand>
{
    public CompleteEvidenceInventoryValidator() => RuleFor(c => c.InventoryId).NotEmpty();
}

public sealed class CancelEvidenceInventoryValidator : AbstractValidator<CancelEvidenceInventoryCommand>
{
    public CancelEvidenceInventoryValidator()
    {
        RuleFor(c => c.InventoryId).NotEmpty();
        RuleFor(c => c.Reason).NotEmpty().WithMessage("Say why it is cancelled.").MaximumLength(EvidenceInventory.ReasonMaxLength);
    }
}

public sealed class GetEvidenceInventoryValidator : AbstractValidator<GetEvidenceInventoryQuery>
{
    public GetEvidenceInventoryValidator()
    {
        this.AddPagingRules(q => q.PageNumber, q => q.PageSize);
        RuleFor(q => q.Show).IsInEnum();
    }
}

public sealed class GetEvidenceInventoriesPageValidator : AbstractValidator<GetEvidenceInventoriesPageQuery>
{
    public GetEvidenceInventoriesPageValidator()
    {
        this.AddPagingRules(q => q.PageNumber, q => q.PageSize);
        RuleFor(q => q.SortField).Must(EvidenceInventorySortFields.All.Contains).WithMessage("Unknown sort column.");
        RuleFor(q => q.Status).IsInEnum().When(q => q.Status is not null);
        RuleFor(q => q.Kind).IsInEnum().When(q => q.Kind is not null);
    }
}

public sealed class GetEvidenceInventoryWitnessesHandler(
    ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyModules modules, IUserDirectory directory)
    : IRequestHandler<GetEvidenceInventoryWitnessesQuery, IReadOnlyList<EvidenceInventoryWitnessDto>>
{
    public async Task<IReadOnlyList<EvidenceInventoryWitnessDto>> Handle(GetEvidenceInventoryWitnessesQuery request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        if (!currentUser.HasPermission(Permissions.EvidenceAudit))
            EvidenceInventoryRules.EnsureMayRun(currentUser, modules, agencyId, EvidenceInventoryKind.Inventory);
        var me = tenant.GetUserId();
        return [.. (await directory.GetAgencyUsersAsync(agencyId, cancellationToken))
            .Where(u => u.IsActive && u.UserId != me)
            .Select(u => new EvidenceInventoryWitnessDto(u.UserId, OrganizationDtos.ShownName(u, managesUsers: false)))
            .OrderBy(w => w.Name, StringComparer.OrdinalIgnoreCase).ThenBy(w => w.UserId)];
    }
}

public sealed class OpenEvidenceInventoryHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyModules modules,
    IUserLookupService userNames,
    IUserDirectory directory,
    IAgencyRolePermissions roles,
    IUserRecordAccess userAccess) : IRequestHandler<OpenEvidenceInventoryCommand, EvidenceInventoryOpened>
{
    public async Task<EvidenceInventoryOpened> Handle(OpenEvidenceInventoryCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        EvidenceInventoryRules.EnsureMayRun(currentUser, modules, agencyId, request.Kind);

        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        var people = new EvidencePeople(db, directory, roles, userAccess, agencyId);
        var conductor = request.ConductorUserId is { } conductorId && conductorId != actor.UserId
            ? await people.ConductorAsync(conductorId, EvidenceInventoryRules.PermissionToRun(request.Kind), cancellationToken)
            : actor;
        var witness = request.WitnessUserId is not { } witnessId ? null
            : witnessId == actor.UserId ? actor
            : await people.CountWitnessAsync(witnessId, cancellationToken);

        // Two counts that share a location have one root at or above the other's, so each writes its root and those above it: opened
        // at once, the second conflicts instead of both being open. A move of one of them conflicts the same way. They are read
        // before the check, so a count opened after it is a stale token here, never a fresh one.
        var (root, place) = await EvidenceItemRules.PlaceAsync(db, agencyId, request.LocationId, cancellationToken);
        var ids = root.AncestorsAndSelf().ToList();
        var rootAndAbove = await db.EvidenceStorageLocations.Where(l => l.AgencyId == agencyId && ids.Contains(l.Id)).ToListAsync(cancellationToken);
        await EnsureNoneOpenAsync(agencyId, root.Path, cancellationToken);

        // Taken before the first read, so an act saved during the reads is one done after this count opened, to it and to the next audit.
        var openedAt = DateTime.UtcNow;
        var expected = await EvidenceInventoryRules.PlacedInAsync(db, agencyId, root.Path, cancellationToken);
        IReadOnlyCollection<Guid> whoHandled = request.Kind == EvidenceInventoryKind.Audit
            ? await EvidenceInventoryRules.WhoHandledAsync(db, agencyId, root, conductor.UserId, witness?.UserId,
                await EvidenceInventoryRules.LastAuditedAsync(db, agencyId, root, cancellationToken), cancellationToken)
            : [];

        var (count, lines) = EvidenceInventory.Open(tenant.GetJurisdictionId(), agencyId, request.Kind, place, root.Path, actor, conductor, witness,
            expected, whoHandled, openedAt);
        db.EvidenceInventories.Add(count);
        db.EvidenceInventoryLines.AddRange(lines);
        foreach (var location in rootAndAbove)
            db.TouchConcurrencyToken(location);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.DetachAllTracked();
            await EnsureNoneOpenAsync(agencyId, root.Path, cancellationToken);
            throw; // Something else changed one of these locations at the same moment: read them again and open it again.
        }
        return new EvidenceInventoryOpened(count.Id, count.RecordNumber, count.ExpectedCount);
    }

    /// <summary>
    /// One open count per location (D19). The refusal says no more than that one is open, not its kind or whose it is. A custodian who
    /// finds no open inventory in the list can tell that it is an audit: the price of one count at a time, and they need to know that
    /// the room is being counted.
    /// </summary>
    private async Task EnsureNoneOpenAsync(Guid agencyId, string path, CancellationToken cancellationToken)
    {
        if ((await EvidenceInventoryRules.OpenSubtreesAsync(db, agencyId, cancellationToken)).Any(counted => EvidenceInventory.Overlap(counted, path)))
            throw new DomainException(EvidenceInventoryCodes.AlreadyOpen,
                "A count of this location, or of one above or beneath it, is already open. Open this one when it is completed or cancelled.");
    }
}

public sealed class RecordInventoryScansHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyModules modules,
    IUserLookupService userNames) : IRequestHandler<RecordInventoryScansCommand, EvidenceInventoryScansRecorded>
{
    private const int Attempts = 3;

    public async Task<EvidenceInventoryScansRecorded> Handle(RecordInventoryScansCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await RecordAsync(agencyId, actor, request, cancellationToken);
            }
            catch (DbUpdateConcurrencyException) when (attempt < Attempts)
            {
                // Two people scanning one inventory: this batch lost to the other's, and is compared again after it. A count
                // completed or cancelled meanwhile refuses it. Or something else wrote the location at this moment.
                db.DetachAllTracked();
            }
        }
    }

    private async Task<EvidenceInventoryScansRecorded> RecordAsync(Guid agencyId, EvidencePerson actor, RecordInventoryScansCommand request,
        CancellationToken cancellationToken)
    {
        var count = await EvidenceInventoryRules.FindToRunAsync(db, currentUser, modules, agencyId, actor.UserId, request.InventoryId, cancellationToken);
        var (location, place) = await EvidenceItemRules.PlaceAsync(db, agencyId, request.LocationId, cancellationToken);

        var tags = request.Tags.Select(t => EvidenceTags.NormalizePrePrinted(t)!).Distinct(StringComparer.Ordinal).ToList();
        var items = (await EvidenceInventoryRules.CountedAsync(db, db.EvidenceItems.Where(i => i.AgencyId == agencyId && tags.Contains(i.TagNumber)),
            cancellationToken)).ToDictionary(i => i.TagNumber, StringComparer.Ordinal);
        var before = (await db.EvidenceInventoryLines.AsNoTracking()
                .Where(l => l.EvidenceInventoryId == count.Id && tags.Contains(l.TagNumber))
                .Select(l => new { l.TagNumber, l.Sequence, l.Result, l.ScannedLocationId })
                .ToListAsync(cancellationToken))
            .GroupBy(l => l.TagNumber, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.MaxBy(l => l.Sequence)!, StringComparer.Ordinal);

        var lines = count.RecordScans(place, location.Path,
            tags.Select(t => new EvidenceScan(t, items.GetValueOrDefault(t),
                before.TryGetValue(t, out var said) ? new EvidenceTagOutcome(said.Result, said.ScannedLocationId) : null)).ToList(),
            actor, DateTime.UtcNow);
        db.EvidenceInventoryLines.AddRange(lines);
        // A line keeps the location's path, so its code and those above it are used from here on (EvidenceLocationRules.CodeUsedAsync):
        // a change of one saved at this moment makes this save conflict, or this makes that one.
        if (lines.Count > 0)
            db.TouchConcurrencyToken(location);
        await db.SaveChangesAsync(cancellationToken);

        var added = lines.ToDictionary(l => l.TagNumber, l => l.Result, StringComparer.Ordinal);
        return new EvidenceInventoryScansRecorded(count.Id, lines.Count,
            tags.Select(t => new EvidenceInventoryTagDto(t, added.TryGetValue(t, out var result) ? result : before[t].Result)).ToList());
    }
}

public sealed class CompleteEvidenceInventoryHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyModules modules,
    IUserLookupService userNames) : IRequestHandler<CompleteEvidenceInventoryCommand>
{
    public async Task Handle(CompleteEvidenceInventoryCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        var count = await EvidenceInventoryRules.FindToRunAsync(db, currentUser, modules, agencyId, actor.UserId, request.InventoryId, cancellationToken);
        var root = await db.EvidenceStorageLocations.AsNoTracking().FirstAsync(l => l.Id == count.LocationId && l.AgencyId == agencyId, cancellationToken);

        var last = await EvidenceInventoryRules.LastLinesAsync(db, count.Id, cancellationToken);
        var totals = EvidenceInventoryRules.Totals(last);
        var notFound = await NotFoundAsync(count, last, cancellationToken);
        IReadOnlyCollection<Guid> whoHandled = count.Kind == EvidenceInventoryKind.Audit
            ? await EvidenceInventoryRules.WhoHandledAsync(db, agencyId, root, count.ConductorUserId, count.WitnessUserId, count.OpenedAtUtc, cancellationToken)
            : [];

        db.EvidenceInventoryLines.AddRange(count.Complete(notFound,
            new EvidenceInventoryTally(totals.Found, totals.FoundElsewhere, totals.Unexpected, totals.UnknownTag, MovedDuringCount: 0, Missing: 0),
            whoHandled, actor, DateTime.UtcNow));
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// The items still to find, as the system has them now, and whether each was moved since its line
    /// (<see cref="EvidenceInventory.MovedMeanwhile"/>).
    /// </summary>
    private async Task<List<EvidenceNotFound>> NotFoundAsync(EvidenceInventory count, List<EvidenceTagLine> last, CancellationToken cancellationToken)
    {
        var toFind = last.Where(l => l.Result == EvidenceInventoryResult.Expected).Select(l => l.Sequence).ToHashSet();
        var expected = (await db.EvidenceInventoryLines.AsNoTracking()
                .Where(l => l.EvidenceInventoryId == count.Id && l.Result == EvidenceInventoryResult.Expected)
                .Select(l => new { l.Sequence, ItemId = l.EvidenceItemId!.Value, l.ItemSequence, l.ItemLocationId })
                .ToListAsync(cancellationToken))
            .Where(l => toFind.Contains(l.Sequence))
            .ToDictionary(l => l.ItemId);

        // The items are named by id, not joined to the lines, for the reason LastLinesAsync gives. Few have an act since the opening.
        var ids = expected.Keys.ToList();
        var items = await EvidenceInventoryRules.CountedAsync(db,
            db.EvidenceItems.Where(i => i.AgencyId == count.AgencyId && ids.Contains(i.Id)), cancellationToken);
        var acted = items.Where(i => i.LastSequence > expected[i.Id].ItemSequence).Select(i => i.Id).ToList();
        var since = (await db.EvidenceCustodyEvents.AsNoTracking().Where(e => acted.Contains(e.EvidenceItemId)).ToListAsync(cancellationToken))
            .Where(e => e.Sequence > expected[e.EvidenceItemId].ItemSequence)
            .ToLookup(e => e.EvidenceItemId);
        return items.Select(i => new EvidenceNotFound(i, EvidenceInventory.MovedMeanwhile(i, since[i.Id], expected[i.Id].ItemLocationId))).ToList();
    }
}

public sealed class CancelEvidenceInventoryHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyModules modules,
    IUserLookupService userNames) : IRequestHandler<CancelEvidenceInventoryCommand>
{
    public async Task Handle(CancelEvidenceInventoryCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        var count = await EvidenceInventoryRules.FindToCancelAsync(db, currentUser, modules, agencyId, actor.UserId, request.InventoryId, cancellationToken);
        count.Cancel(request.Reason, actor, DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class GetEvidenceInventoryHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<GetEvidenceInventoryQuery, EvidenceInventoryDto?>
{
    public async Task<EvidenceInventoryDto?> Handle(GetEvidenceInventoryQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var count = await EvidenceInventoryRules.Readable(db, currentUser, agencyId, tenant.GetUserId()).AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == request.InventoryId, cancellationToken);
        if (count is null)
            return null;

        var last = await EvidenceInventoryRules.LastLinesAsync(db, count.Id, cancellationToken);
        var asked = request.Show switch
        {
            EvidenceInventoryShow.Discrepancies => last.Where(l => EvidenceInventoryTally.IsDiscrepancy(l.Result)),
            EvidenceInventoryShow.StillToFind => last.Where(l => l.Result == EvidenceInventoryResult.Expected),
            EvidenceInventoryShow.MovedDuringCount => last.Where(l => l.Result == EvidenceInventoryResult.MovedDuringCount),
            EvidenceInventoryShow.Found => last.Where(l => l.Result == EvidenceInventoryResult.Found),
            _ => last,
        };
        var pages = asked.Select(l => l.Sequence).Chunk(request.PageSize).ToList();
        var page = Math.Clamp(request.PageNumber, 1, Math.Max(1, pages.Count));
        List<int> sequences = [.. pages.ElementAtOrDefault(page - 1) ?? []];
        var lines = await EvidenceInventoryRules.LinesAsync(db, agencyId, count.Id, sequences, cancellationToken);

        return new EvidenceInventoryDto(count.Id, count.RecordNumber, count.Kind, count.Status, count.LocationId, count.LocationPath,
            count.OpenedByUserId, count.OpenedByName, count.OpenedAtUtc, count.ConductorUserId, count.ConductorName,
            count.WitnessUserId, count.WitnessName, count.CompletedAtUtc, count.CancelledAtUtc, count.ClosedByName, count.CancelReason,
            count.ExpectedCount, EvidenceInventoryRules.Totals(last), request.Show,
            new PagedResult<EvidenceInventoryLineDto>(lines, pages.Sum(p => p.Length), page, request.PageSize));
    }
}

public sealed class GetEvidenceInventoriesPageHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyModules modules) : IRequestHandler<GetEvidenceInventoriesPageQuery, PagedResult<EvidenceInventoryListItemDto>>
{
    public async Task<PagedResult<EvidenceInventoryListItemDto>> Handle(GetEvidenceInventoriesPageQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        // Asked for by name, audits are refused to someone who may not read them; otherwise they are left out of the list.
        if (request.Kind == EvidenceInventoryKind.Audit)
            EvidenceInventoryRules.EnsureMayRun(currentUser, modules, agencyId, EvidenceInventoryKind.Audit);

        var query = EvidenceInventoryRules.Readable(db, currentUser, agencyId, tenant.GetUserId()).AsNoTracking();
        if (request.Status is { } status)
            query = query.Where(c => c.Status == status);
        if (request.Kind is { } kind)
            query = query.Where(c => c.Kind == kind);
        if (request.LocationId is { } locationId)
        {
            var path = await db.EvidenceStorageLocations.AsNoTracking()
                .Where(l => l.AgencyId == agencyId && l.Id == locationId)
                .Select(l => l.Path)
                .FirstOrDefaultAsync(cancellationToken);
            var subtree = db.EvidenceStorageLocations.Where(l => l.AgencyId == agencyId && path != null && l.Path.StartsWith(path)).Select(l => l.Id);
            query = query.Where(c => subtree.Contains(c.LocationId));
        }

        var ordered = (request.SortField, request.SortDescending) switch
        {
            (EvidenceInventorySortFields.Number, true) => query.OrderByDescending(c => c.RecordNumber),
            (EvidenceInventorySortFields.Number, false) => query.OrderBy(c => c.RecordNumber),
            (_, true) => query.OrderByDescending(c => c.OpenedAtUtc).ThenByDescending(c => c.RecordNumber),
            _ => query.OrderBy(c => c.OpenedAtUtc).ThenBy(c => c.RecordNumber),
        };
        var (rows, totalCount, page) = await ordered
            .Select(c => new EvidenceInventoryListItemDto(c.Id, c.RecordNumber, c.Kind, c.Status, c.LocationId, c.LocationPath, c.ConductorUserId,
                c.ConductorName, c.OpenedAtUtc, c.CompletedAtUtc, c.CancelledAtUtc, c.ClosedByName, c.ExpectedCount, c.DiscrepancyCount))
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        return new PagedResult<EvidenceInventoryListItemDto>(rows, totalCount, page, request.PageSize);
    }
}
