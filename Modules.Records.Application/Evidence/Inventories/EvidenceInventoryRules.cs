using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Application.Evidence.Inventories;

/// <summary>The refusals of a count the API answers with a status of their own.</summary>
public static class EvidenceInventoryCodes
{
    /// <summary>Another count of one of the same locations is open: a 409.</summary>
    public const string AlreadyOpen = "evidence-inventory.open";
}

/// <summary>
/// Rules the count requests share (roadmap 1.11 PR 6, D19): who may run and read a count, which counts are open, the items the
/// system places in the counted locations, who has handled them, and what the count says of each tag now.
/// </summary>
/// <remarks>
/// What a count compares is read past the caller's visibility, or an item from a restricted report could go missing with nobody
/// told. What it shows is not: the read shows such an item as its tag only (D24).
/// </remarks>
internal static class EvidenceInventoryRules
{
    /// <summary>The answer for a count that does not exist, is another agency's, or the caller may not read: a 404.</summary>
    internal const string NotFoundMessage = "Evidence inventory record not found.";

    /// <summary>The permission that opens, scans, completes and cancels a count of <paramref name="kind"/>.</summary>
    public static string PermissionToRun(EvidenceInventoryKind kind) =>
        kind == EvidenceInventoryKind.Audit ? Permissions.EvidenceAudit : Permissions.EvidenceCustody;

    /// <summary>Refuses (403) a caller who may not run a count of <paramref name="kind"/>.</summary>
    public static void EnsureMayRun(ICurrentUserContext user, IAgencyModules modules, Guid agencyId, EvidenceInventoryKind kind)
    {
        var permission = PermissionToRun(kind);
        if (!user.HasPermission(permission))
            throw PermissionRefusal.For(modules, agencyId, permission);
    }

    /// <summary>
    /// The agency's counts the caller may read: audits with <c>evidence.audit</c>; inventories with that, with <c>evidence.read</c> of
    /// the whole agency, with <c>evidence.custody</c>, or as the person who opened, conducts or witnesses it. A reader of their own
    /// items only is not told what the property room was missing.
    /// </summary>
    public static IQueryable<EvidenceInventory> Readable(IApplicationDbContext db, ICurrentUserContext user, Guid agencyId, Guid userId)
    {
        if (agencyId == Guid.Empty)
            return db.EvidenceInventories.Where(_ => false);
        var audits = user.HasPermission(Permissions.EvidenceAudit);
        var inventories = audits || user.ScopeOf(Permissions.EvidenceRead) == PermissionScope.Agency || user.HasPermission(Permissions.EvidenceCustody);
        return db.EvidenceInventories.Where(c => c.AgencyId == agencyId
            && ((c.Kind == EvidenceInventoryKind.Audit && audits)
                || (c.Kind == EvidenceInventoryKind.Inventory
                    && (inventories || c.OpenedByUserId == userId || c.ConductorUserId == userId || c.WitnessUserId == userId))));
    }

    /// <summary>The count, tracked, for someone who may read it and run one of its kind; or its 404 or 403.</summary>
    public static async Task<EvidenceInventory> FindToRunAsync(IApplicationDbContext db, ICurrentUserContext user, IAgencyModules modules,
        Guid agencyId, Guid userId, Guid inventoryId, CancellationToken cancellationToken)
    {
        var count = await FindAsync(db, user, agencyId, userId, inventoryId, cancellationToken);
        EnsureMayRun(user, modules, agencyId, count.Kind);
        return count;
    }

    /// <summary>
    /// The count, tracked, for someone who may cancel it: who may run one of its kind and, for an inventory, whoever may audit. Only
    /// one count of a location is open at a time, so a custodian's inventory left open would otherwise keep every audit out.
    /// </summary>
    public static async Task<EvidenceInventory> FindToCancelAsync(IApplicationDbContext db, ICurrentUserContext user, IAgencyModules modules,
        Guid agencyId, Guid userId, Guid inventoryId, CancellationToken cancellationToken)
    {
        var count = await FindAsync(db, user, agencyId, userId, inventoryId, cancellationToken);
        if (!user.HasPermission(Permissions.EvidenceAudit))
            EnsureMayRun(user, modules, agencyId, count.Kind);
        return count;
    }

    private static async Task<EvidenceInventory> FindAsync(IApplicationDbContext db, ICurrentUserContext user, Guid agencyId, Guid userId,
        Guid inventoryId, CancellationToken cancellationToken) =>
        await Readable(db, user, agencyId, userId).FirstOrDefaultAsync(c => c.Id == inventoryId, cancellationToken)
            ?? throw new InvalidOperationException(NotFoundMessage);

    /// <summary>
    /// The place in the tree of each location being counted. An agency has few counts open at a time, so the callers compare them
    /// (<see cref="EvidenceInventory.Overlap"/>).
    /// </summary>
    public static Task<List<string>> OpenSubtreesAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        db.EvidenceInventories.AsNoTracking()
            .Where(c => c.AgencyId == agencyId && c.Status == EvidenceInventoryStatus.Open)
            .Select(c => c.SubtreePath)
            .ToListAsync(cancellationToken);

    /// <summary>Every item the system places in the location at <paramref name="path"/> or beneath it, whoever may see it.</summary>
    public static Task<List<EvidenceCountedItem>> PlacedInAsync(IApplicationDbContext db, Guid agencyId, string path, CancellationToken cancellationToken)
    {
        var subtree = SubtreeIds(db, agencyId, path);
        return CountedAsync(db, db.EvidenceItems.Where(i => i.AgencyId == agencyId && i.LocationId != null && subtree.Contains(i.LocationId.Value)),
            cancellationToken);
    }

    /// <summary><paramref name="items"/> as the system has them now, with the place in the tree of the location each is in.</summary>
    public static async Task<List<EvidenceCountedItem>> CountedAsync(IApplicationDbContext db, IQueryable<EvidenceItem> items,
        CancellationToken cancellationToken)
        => (await (from i in items.AsNoTracking()
                   join l in db.EvidenceStorageLocations on i.LocationId equals (Guid?)l.Id into at
                   from l in at.DefaultIfEmpty()
                   select new { i.Id, i.TagNumber, i.LastSequence, i.Status, i.LocationId, i.LocationPath, TreePath = l == null ? null : l.Path })
                .ToListAsync(cancellationToken))
            .Select(i => new EvidenceCountedItem(i.Id, i.TagNumber, i.LastSequence, i.Status,
                i.LocationId is { } id ? new EvidenceLocationRef(id, i.LocationPath ?? string.Empty) : null, i.TreePath))
            .ToList();

    /// <summary>
    /// D19's independence rule: which of an audit's conductor and witness recorded a custody event, of any kind, on an item of the
    /// counted locations since their last completed audit (or ever, when there is none). An item is of those locations when it is in
    /// one now, or an event since then took it from one or put it into one, or corrected an act that had. The last completed audit is one that counted all of
    /// them: of this location, or of one above it; from its opening, since it said nothing of what was done after.
    /// </summary>
    public static async Task<IReadOnlyCollection<Guid>> HandledItemsAsync(IApplicationDbContext db, Guid agencyId, EvidenceInventoryKind kind,
        EvidenceStorageLocation root, Guid conductorUserId, Guid? witnessUserId, CancellationToken cancellationToken)
    {
        if (kind != EvidenceInventoryKind.Audit)
            return [];
        var above = root.AncestorsAndSelf().ToList();
        var since = (await db.EvidenceInventories.AsNoTracking()
                .Where(c => c.AgencyId == agencyId && c.Kind == EvidenceInventoryKind.Audit && c.Status == EvidenceInventoryStatus.Completed
                    && above.Contains(c.LocationId))
                .Select(c => new { c.SubtreePath, c.OpenedAtUtc })
                .ToListAsync(cancellationToken))
            .Where(c => root.Path.StartsWith(c.SubtreePath, StringComparison.Ordinal))
            .Select(c => c.OpenedAtUtc)
            .DefaultIfEmpty(DateTime.UnixEpoch)
            .Max();

        var people = witnessUserId is { } witness ? new List<Guid> { conductorUserId, witness } : [conductorUserId];
        var subtree = SubtreeIds(db, agencyId, root.Path);
        return await db.EvidenceCustodyEvents.AsNoTracking()
            .Where(e => e.AgencyId == agencyId && people.Contains(e.RecordedByUserId) && e.RecordedAtUtc >= since)
            .Where(e => db.EvidenceItems.Any(i => i.Id == e.EvidenceItemId && i.LocationId != null && subtree.Contains(i.LocationId.Value))
                || db.EvidenceCustodyEvents.Any(o => o.EvidenceItemId == e.EvidenceItemId && o.RecordedAtUtc >= since
                    && ((o.FromLocationId != null && subtree.Contains(o.FromLocationId.Value))
                        || (o.ToLocationId != null && subtree.Contains(o.ToLocationId.Value))
                        || (o.CorrectsEventId != null && db.EvidenceCustodyEvents.Any(corrected => corrected.Id == o.CorrectsEventId
                            && ((corrected.FromLocationId != null && subtree.Contains(corrected.FromLocationId.Value))
                                || (corrected.ToLocationId != null && subtree.Contains(corrected.ToLocationId.Value))))))))
            .Select(e => e.RecordedByUserId)
            .Distinct()
            .ToListAsync(cancellationToken);
    }

    /// <summary>What the count says of each tag now: its last line.</summary>
    public static IQueryable<EvidenceInventoryLine> LastLines(IApplicationDbContext db, Guid inventoryId) =>
        db.EvidenceInventoryLines.AsNoTracking().Where(l => l.EvidenceInventoryId == inventoryId
            && !db.EvidenceInventoryLines.Any(later => later.EvidenceInventoryId == inventoryId && later.TagNumber == l.TagNumber && later.Sequence > l.Sequence));

    /// <summary>How many tags have each outcome now.</summary>
    public static async Task<EvidenceInventoryTotalsDto> TotalsAsync(IApplicationDbContext db, Guid inventoryId, CancellationToken cancellationToken)
    {
        var counts = await LastLines(db, inventoryId).GroupBy(l => l.Result).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        int Of(EvidenceInventoryResult result) => counts.GetValueOrDefault(result);
        return new EvidenceInventoryTotalsDto(Of(EvidenceInventoryResult.Expected), Of(EvidenceInventoryResult.Found),
            Of(EvidenceInventoryResult.FoundElsewhere), Of(EvidenceInventoryResult.Unexpected), Of(EvidenceInventoryResult.UnknownTag),
            Of(EvidenceInventoryResult.MovedDuringCount), Of(EvidenceInventoryResult.Missing),
            counts.Where(c => EvidenceInventoryTally.IsDiscrepancy(c.Key)).Sum(c => c.Value));
    }

    private static IQueryable<Guid> SubtreeIds(IApplicationDbContext db, Guid agencyId, string path) =>
        db.EvidenceStorageLocations.Where(l => l.AgencyId == agencyId && l.Path.StartsWith(path)).Select(l => l.Id);
}
