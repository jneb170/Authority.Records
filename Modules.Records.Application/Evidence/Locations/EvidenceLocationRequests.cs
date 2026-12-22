using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Evidence.Inventories;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Application.Evidence.Locations;

/// <summary>One of the agency's evidence storage locations (roadmap 1.11, D10), in tree order with its depth (0 at the top, as a unit's).</summary>
/// <param name="LabelBarcode">What its label's barcode encodes: <c>LOC:</c> and the code.</param>
public sealed record EvidenceLocationDto(
    Guid Id,
    Guid? ParentId,
    string Code,
    string Name,
    EvidenceLocationKind Kind,
    bool IsTemporary,
    string? Address,
    bool IsActive,
    int SortOrder,
    int Depth,
    string LabelBarcode,
    long Version);

/// <summary>What seeding the evidence defaults added to the agency: none of each when it already had them.</summary>
/// <param name="LocationsCreated">The starter locations created (none when the agency had any location).</param>
/// <param name="PicklistsSeeded">The evidence picklists given their default items (only those the agency had no item of).</param>
public sealed record EvidenceDefaultsSeeded(int LocationsCreated, IReadOnlyList<string> PicklistsSeeded);

/// <summary>
/// The active agency's evidence storage locations (roadmap 1.11, D10), parents before children, each level by its order and
/// code. The same for every scope of <c>evidence.read</c>: a location holds no item of its own (item counts come with the
/// items, from 1.11 PR 3a).
/// </summary>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetEvidenceLocationsQuery(bool IncludeInactive = false) : IRequest<IReadOnlyList<EvidenceLocationDto>>;

/// <summary>
/// Adds a storage location under <paramref name="ParentId"/>, or at the top of the agency's tree. Returns its id. The audit row
/// leaves out a facility's address, a value someone typed (the spec's "What rows hold").
/// </summary>
[RequiresPermission(Permissions.EvidenceManage)]
[Audited(AuditKind.Admin)]
public sealed record CreateEvidenceLocationCommand(
    string Code, string Name, EvidenceLocationKind Kind, bool IsTemporary, [property: AuditRedact(AuditMask.Omit)] string? Address, int SortOrder,
    Guid? ParentId) : IRequest<Guid>;

/// <summary>
/// Changes a location's code, name, kind, temporary flag, address and order (roadmap 1.11, D10); its place in the tree changes
/// only by <see cref="MoveEvidenceLocationCommand"/>. <paramref name="ExpectedVersion"/> is the version the editor loaded;
/// returns the new one.
/// </summary>
[RequiresPermission(Permissions.EvidenceManage)]
[Audited(AuditKind.Admin)]
public sealed record UpdateEvidenceLocationCommand(
    Guid LocationId, string Code, string Name, EvidenceLocationKind Kind, bool IsTemporary, [property: AuditRedact(AuditMask.Omit)] string? Address,
    int SortOrder, long ExpectedVersion) : IRequest<long>;

/// <summary>
/// Moves a location, with everything beneath it, under <paramref name="ParentId"/> or to the top (roadmap 1.11, D10). Refused
/// while it or a location beneath it holds items, and while a count of it is open (D19). Returns the new version.
/// </summary>
[RequiresPermission(Permissions.EvidenceManage)]
[Audited(AuditKind.Admin)]
public sealed record MoveEvidenceLocationCommand(Guid LocationId, Guid? ParentId, long ExpectedVersion) : IRequest<long>;

/// <summary>Deactivates a location; refused while it or a location beneath it holds items, or a location beneath it is active.</summary>
[RequiresPermission(Permissions.EvidenceManage)]
[Audited(AuditKind.Admin)]
public sealed record DeactivateEvidenceLocationCommand(Guid LocationId) : IRequest;

/// <summary>Reactivates a location; refused while the location above it is inactive.</summary>
[RequiresPermission(Permissions.EvidenceManage)]
[Audited(AuditKind.Admin)]
public sealed record ReactivateEvidenceLocationCommand(Guid LocationId) : IRequest;

/// <summary>
/// Gives an existing agency the evidence defaults it has none of (roadmap 1.11, D10 and its picklists table): the starter
/// location tree when it has no location, and the default items of each evidence picklist it has no item of. A new agency gets
/// both from its setup (1.26). Running it again adds nothing.
/// </summary>
[RequiresPermission(Permissions.EvidenceManage)]
[Audited(AuditKind.Admin)]
public sealed record SeedEvidenceDefaultsCommand : IRequest<EvidenceDefaultsSeeded>;

public sealed class CreateEvidenceLocationValidator : AbstractValidator<CreateEvidenceLocationCommand>
{
    public CreateEvidenceLocationValidator()
    {
        RuleFor(c => c.Code).NotEmpty().MaximumLength(EvidenceStorageLocation.CodeMaxLength)
            .Must(c => EvidenceStorageLocation.NormalizeCode(c) is not null)
            .WithMessage($"A location code is 1 to {EvidenceStorageLocation.CodeMaxLength} letters, digits and dashes.");
        RuleFor(c => c.Name).NotEmpty().MaximumLength(EvidenceStorageLocation.NameMaxLength);
        RuleFor(c => c.Kind).IsInEnum();
        RuleFor(c => c.Address).MaximumLength(EvidenceStorageLocation.AddressMaxLength);
        RuleFor(c => c.SortOrder).InclusiveBetween(0, EvidenceStorageLocation.MaxSortOrder);
    }
}

public sealed class UpdateEvidenceLocationValidator : AbstractValidator<UpdateEvidenceLocationCommand>
{
    public UpdateEvidenceLocationValidator()
    {
        RuleFor(c => c.LocationId).NotEmpty();
        RuleFor(c => c.Code).NotEmpty().MaximumLength(EvidenceStorageLocation.CodeMaxLength)
            .Must(c => EvidenceStorageLocation.NormalizeCode(c) is not null)
            .WithMessage($"A location code is 1 to {EvidenceStorageLocation.CodeMaxLength} letters, digits and dashes.");
        RuleFor(c => c.Name).NotEmpty().MaximumLength(EvidenceStorageLocation.NameMaxLength);
        RuleFor(c => c.Kind).IsInEnum();
        RuleFor(c => c.Address).MaximumLength(EvidenceStorageLocation.AddressMaxLength);
        RuleFor(c => c.SortOrder).InclusiveBetween(0, EvidenceStorageLocation.MaxSortOrder);
        RuleFor(c => c.ExpectedVersion).GreaterThanOrEqualTo(0);
    }
}

public sealed class MoveEvidenceLocationValidator : AbstractValidator<MoveEvidenceLocationCommand>
{
    public MoveEvidenceLocationValidator()
    {
        RuleFor(c => c.LocationId).NotEmpty();
        RuleFor(c => c.ParentId).NotEqual(c => c.LocationId).WithMessage("A location cannot be placed under itself.");
        RuleFor(c => c.ExpectedVersion).GreaterThanOrEqualTo(0);
    }
}

/// <summary>Rules the location handlers share: the agency's locations, unique codes, and what a location holds.</summary>
internal static class EvidenceLocationRules
{
    internal const string ChangedMeanwhile = "Someone else changed this location at the same time. Reload the locations and try again.";
    internal const string CodeTakenCode = "evidence-location.code-taken";
    internal const string BeingCountedCode = "evidence-location.being-counted";

    public static Guid RequireAgency(ITenantProvider tenant)
    {
        var agencyId = tenant.GetAgencyId();
        if (agencyId == Guid.Empty)
            throw new InvalidOperationException("Choose an agency before changing its storage locations.");
        return agencyId;
    }

    /// <summary>The agency's location, or "Evidence location record not found.": another agency's is never found.</summary>
    public static async Task<EvidenceStorageLocation> FindAsync(
        IApplicationDbContext db, Guid agencyId, Guid locationId, CancellationToken cancellationToken)
        => await db.EvidenceStorageLocations.FirstOrDefaultAsync(l => l.Id == locationId && l.AgencyId == agencyId, cancellationToken)
           ?? throw new InvalidOperationException("Evidence location record not found.");

    /// <summary>
    /// Refuses a code another location of the agency already has, active or not, so a label never scans as two places (the
    /// unique index holds it too). Since a used code is never changed (<see cref="CodeUsedAsync"/>), that keeps it from every other
    /// location for good.
    /// </summary>
    public static async Task EnsureCodeFreeAsync(
        IApplicationDbContext db, Guid agencyId, Guid? locationId, string code, CancellationToken cancellationToken)
    {
        var normalized = EvidenceStorageLocation.NormalizeCode(code);
        if (normalized is null)
            return; // The domain refuses it with its own message.
        if (await db.EvidenceStorageLocations.AnyAsync(l => l.AgencyId == agencyId && l.Code == normalized && l.Id != locationId, cancellationToken))
            throw new DomainException(CodeTakenCode, $"The code {normalized} is already used by another storage location of the agency, active or not.");
    }

    /// <summary>
    /// Saves a location whose code was checked free: when another request took the code first, the unique index refuses the
    /// save, and that is the code-taken refusal, not a server error.
    /// </summary>
    public static async Task SaveWithCodeAsync(
        IApplicationDbContext db, Guid agencyId, EvidenceStorageLocation location, CancellationToken cancellationToken)
    {
        try
        {
            await SaveAsync(db, cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            await EnsureCodeFreeAsync(db, agencyId, location.Id, location.Code, cancellationToken);
            throw;
        }
    }

    /// <summary>
    /// Saves, answering a save that lost to another change of the same locations (their concurrency tokens) as a stale
    /// <c>ExpectedVersion</c> is answered, as the unit handlers do: someone else changed it, reload.
    /// </summary>
    public static async Task SaveAsync(IApplicationDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new InvalidOperationException(ChangedMeanwhile, ex);
        }
    }

    /// <summary>
    /// Whether the location, or one beneath it, holds an evidence item now (D10): an item of the agency, not disposed of, whose
    /// current location is in the subtree. An item checked out is in no location; a submission waiting in a drop locker is in that
    /// locker. An item on its way to someone from a location in the subtree counts too: a withdrawn hand-off puts it back there (D7).
    /// </summary>
    public static Task<bool> HoldsItemsAsync(
        IApplicationDbContext db, Guid agencyId, EvidenceStorageLocation location, CancellationToken cancellationToken)
    {
        var path = location.Path;
        var subtree = db.EvidenceStorageLocations
            .Where(l => l.AgencyId == agencyId && l.Path.StartsWith(path))
            .Select(l => l.Id);
        return db.EvidenceItems.AnyAsync(
            i => i.AgencyId == agencyId && i.Status != EvidenceStatus.Disposed
                && ((i.LocationId != null && subtree.Contains(i.LocationId.Value))
                    || (i.Status == EvidenceStatus.InTransit && db.EvidenceCustodyEvents.Any(e =>
                        e.EvidenceItemId == i.Id && e.Id == i.PendingHandOffEventId
                        && e.FromLocationId != null && subtree.Contains(e.FromLocationId.Value)))),
            cancellationToken);
    }

    /// <summary>
    /// Whether something that lasts names the location by its code, after which the code is its own for good (owner, 8 December 2026;
    /// <see cref="EvidenceStorageLocation.Update"/>): a label printed for it, or a custody event or a count whose recorded path holds
    /// the code, its own or that of a location beneath it when the act was recorded. The path is read as text, since the tree may have
    /// changed since: a name typed to look like a path can only make a code read as used.
    /// </summary>
    public static async Task<bool> CodeUsedAsync(
        IApplicationDbContext db, Guid agencyId, EvidenceStorageLocation location, CancellationToken cancellationToken)
    {
        // A path is "CODE Name / CODE Name" (EvidencePlace.Of): the code starts it, or follows a separator.
        var first = location.Code + " ";
        var further = EvidencePlace.PathSeparator + first;
        return await db.RecordOutputSubjects.AnyAsync(s => s.AgencyId == agencyId
                   && s.RecordType == RecordOutputSubject.EvidenceLocation && s.RecordId == location.Id, cancellationToken)
               || await db.EvidenceCustodyEvents.AnyAsync(e => e.AgencyId == agencyId
                   && ((e.ToLocationPath != null && (e.ToLocationPath.StartsWith(first) || e.ToLocationPath.Contains(further)))
                       || (e.FromLocationPath != null && (e.FromLocationPath.StartsWith(first) || e.FromLocationPath.Contains(further)))), cancellationToken)
               || await db.EvidenceInventories.AnyAsync(i => i.AgencyId == agencyId
                   && (i.LocationPath.StartsWith(first) || i.LocationPath.Contains(further)), cancellationToken)
               || await db.EvidenceInventoryLines.AnyAsync(l => l.AgencyId == agencyId && l.ScannedLocationPath != null
                   && (l.ScannedLocationPath.StartsWith(first) || l.ScannedLocationPath.Contains(further)), cancellationToken);
    }

    /// <summary>The agency's locations beneath <paramref name="location"/> (by path), tracked so a move can rewrite their paths.</summary>
    public static Task<List<EvidenceStorageLocation>> DescendantsAsync(
        IApplicationDbContext db, Guid agencyId, EvidenceStorageLocation location, CancellationToken cancellationToken)
    {
        var path = location.Path;
        return db.EvidenceStorageLocations
            .Where(l => l.AgencyId == agencyId && l.Id != location.Id && l.Path.StartsWith(path))
            .ToListAsync(cancellationToken);
    }

    /// <summary>Locations in tree order: parents before children, each level by order, then code.</summary>
    public static IEnumerable<EvidenceStorageLocation> InTreeOrder(IReadOnlyCollection<EvidenceStorageLocation> locations)
    {
        var byParent = locations.ToLookup(l => l.ParentId);
        var present = locations.Select(l => l.Id).ToHashSet();
        // The roots of what was read: the top of the tree, and any location whose parent was not read (an inactive parent left out).
        var stack = new Stack<EvidenceStorageLocation>(
            Ordered(locations.Where(l => l.ParentId is null || !present.Contains(l.ParentId.Value))).Reverse());
        while (stack.Count > 0)
        {
            var next = stack.Pop();
            yield return next;
            foreach (var child in Ordered(byParent[next.Id]).Reverse())
                stack.Push(child);
        }
    }

    private static IEnumerable<EvidenceStorageLocation> Ordered(IEnumerable<EvidenceStorageLocation> siblings)
        => siblings.OrderBy(l => l.SortOrder).ThenBy(l => l.Code, StringComparer.Ordinal);

    public static EvidenceLocationDto ToDto(EvidenceStorageLocation l) => new(
        l.Id, l.ParentId, l.Code, l.Name, l.Kind, l.IsTemporary, l.Address, l.IsActive, l.SortOrder, l.Depth - 1, l.LabelBarcode, l.Version);
}

public sealed class GetEvidenceLocationsHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetEvidenceLocationsQuery, IReadOnlyList<EvidenceLocationDto>>
{
    public async Task<IReadOnlyList<EvidenceLocationDto>> Handle(GetEvidenceLocationsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var locations = await db.EvidenceStorageLocations.AsNoTracking()
            .Where(l => l.AgencyId == agencyId && (request.IncludeInactive || l.IsActive))
            .ToListAsync(cancellationToken);
        return EvidenceLocationRules.InTreeOrder(locations).Select(EvidenceLocationRules.ToDto).ToList();
    }
}

public sealed class CreateEvidenceLocationHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<CreateEvidenceLocationCommand, Guid>
{
    public async Task<Guid> Handle(CreateEvidenceLocationCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceLocationRules.RequireAgency(tenant);
        var parent = request.ParentId is { } parentId
            ? await EvidenceLocationRules.FindAsync(db, agencyId, parentId, cancellationToken)
            : null;
        // The new location's path and the rule that an active location sits under an active one are read from the parent: a
        // move or deactivation of the parent saved meanwhile makes this save conflict instead of leaving a stale path or an
        // active location under an inactive one.
        if (parent is not null)
            db.TouchConcurrencyToken(parent);
        await EvidenceLocationRules.EnsureCodeFreeAsync(db, agencyId, null, request.Code, cancellationToken);

        var location = EvidenceStorageLocation.Create(tenant.GetJurisdictionId(), agencyId, request.Code, request.Name, request.Kind,
            request.IsTemporary, request.Address, request.SortOrder, parent);
        db.EvidenceStorageLocations.Add(location);
        await EvidenceLocationRules.SaveWithCodeAsync(db, agencyId, location, cancellationToken);
        return location.Id;
    }
}

public sealed class UpdateEvidenceLocationHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<UpdateEvidenceLocationCommand, long>
{
    public async Task<long> Handle(UpdateEvidenceLocationCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceLocationRules.RequireAgency(tenant);
        var location = await EvidenceLocationRules.FindAsync(db, agencyId, request.LocationId, cancellationToken);
        if (location.Version != request.ExpectedVersion)
            throw new InvalidOperationException(EvidenceLocationRules.ChangedMeanwhile);
        await EvidenceLocationRules.EnsureCodeFreeAsync(db, agencyId, location.Id, request.Code, cancellationToken);

        var codeUsed = false;
        if (EvidenceStorageLocation.NormalizeCode(request.Code) is { } code && code != location.Code)
        {
            // An act that puts an item in this location, or in one beneath it, keeps a path with the code as it was, and writes the
            // token of the location the item goes into (a correction, which must fit the acts around it, names no other for the first
            // time); a scan in a count writes the scanned location's, and a label print those of the locations it prints. This writes
            // them all, read before the check, so a code cannot be changed while it is being used for the first time.
            foreach (var beneath in await EvidenceLocationRules.DescendantsAsync(db, agencyId, location, cancellationToken))
                db.TouchConcurrencyToken(beneath);
            codeUsed = await EvidenceLocationRules.CodeUsedAsync(db, agencyId, location, cancellationToken);
        }
        location.Update(request.Code, request.Name, request.Kind, request.IsTemporary, request.Address, request.SortOrder, codeUsed);
        await EvidenceLocationRules.SaveWithCodeAsync(db, agencyId, location, cancellationToken);
        return location.Version;
    }
}

public sealed class MoveEvidenceLocationHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<MoveEvidenceLocationCommand, long>
{
    public async Task<long> Handle(MoveEvidenceLocationCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceLocationRules.RequireAgency(tenant);
        var location = await EvidenceLocationRules.FindAsync(db, agencyId, request.LocationId, cancellationToken);
        if (location.Version != request.ExpectedVersion)
            throw new InvalidOperationException(EvidenceLocationRules.ChangedMeanwhile);
        var parent = request.ParentId is { } parentId
            ? await EvidenceLocationRules.FindAsync(db, agencyId, parentId, cancellationToken)
            : null;
        if (parent?.Id == location.ParentId)
            return location.Version;

        // No location is moved out of, into or within the ones being counted while a count is open (D19); a new one can still be added
        // beneath them, since it is empty and what is put there meanwhile is scanned there. A count writes the token of its location
        // and of those above it as it opens, and this writes the tokens of those above the old place and the new one, read before
        // the check, so the two at once conflict.
        var aboveIds = location.AncestorsAndSelf().Concat(parent?.AncestorsAndSelf() ?? []).Where(id => id != location.Id && id != parent?.Id).ToList();
        var above = await db.EvidenceStorageLocations.Where(l => l.AgencyId == agencyId && aboveIds.Contains(l.Id)).ToListAsync(cancellationToken);
        var counted = await EvidenceInventoryRules.OpenSubtreesAsync(db, agencyId, cancellationToken);
        if (counted.Any(root => EvidenceInventory.Overlap(root, location.Path)
                || (parent is not null && parent.Path.StartsWith(root, StringComparison.Ordinal))))
            throw new DomainException(EvidenceLocationRules.BeingCountedCode,
                "This location, one above or beneath it, or the one it would go under, is being counted. Move it when the count is completed or cancelled.");

        var descendants = await EvidenceLocationRules.DescendantsAsync(db, agencyId, location, cancellationToken);
        location.MoveTo(parent, descendants, await EvidenceLocationRules.HoldsItemsAsync(db, agencyId, location, cancellationToken));
        // The new parent is written too, so two moves that cross (X under Y while Y goes under X), each checked against the
        // other's old path, both write both locations and the second conflicts instead of making a cycle; and a deactivation
        // or move of the parent saved meanwhile conflicts instead of leaving a stale path.
        if (parent is not null)
            db.TouchConcurrencyToken(parent);
        foreach (var one in above)
            db.TouchConcurrencyToken(one);
        await EvidenceLocationRules.SaveAsync(db, cancellationToken);
        return location.Version;
    }
}

public sealed class DeactivateEvidenceLocationHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<DeactivateEvidenceLocationCommand>
{
    public async Task Handle(DeactivateEvidenceLocationCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceLocationRules.RequireAgency(tenant);
        var location = await EvidenceLocationRules.FindAsync(db, agencyId, request.LocationId, cancellationToken);
        var hasActiveChildren = await db.EvidenceStorageLocations
            .AnyAsync(l => l.AgencyId == agencyId && l.ParentId == location.Id && l.IsActive, cancellationToken);
        location.Deactivate(hasActiveChildren, await EvidenceLocationRules.HoldsItemsAsync(db, agencyId, location, cancellationToken));
        await EvidenceLocationRules.SaveAsync(db, cancellationToken);
    }
}

public sealed class ReactivateEvidenceLocationHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<ReactivateEvidenceLocationCommand>
{
    public async Task Handle(ReactivateEvidenceLocationCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceLocationRules.RequireAgency(tenant);
        var location = await EvidenceLocationRules.FindAsync(db, agencyId, request.LocationId, cancellationToken);
        var parent = location.ParentId is { } parentId
            ? await EvidenceLocationRules.FindAsync(db, agencyId, parentId, cancellationToken)
            : null;
        // The parent must stay active: its deactivation saved meanwhile makes this save conflict.
        if (parent is not null && !location.IsActive)
            db.TouchConcurrencyToken(parent);
        location.Reactivate(parent);
        await EvidenceLocationRules.SaveAsync(db, cancellationToken);
    }
}

public sealed class SeedEvidenceDefaultsHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<SeedEvidenceDefaultsCommand, EvidenceDefaultsSeeded>
{
    public async Task<EvidenceDefaultsSeeded> Handle(SeedEvidenceDefaultsCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceLocationRules.RequireAgency(tenant);
        var seeded = await EvidenceDefaults.AddMissingAsync(db, tenant.GetJurisdictionId(), agencyId, cancellationToken);
        if (seeded.LocationsCreated == 0 && seeded.PicklistsSeeded.Count == 0)
            return seeded;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            // Another request seeded the same defaults at the same moment (the unique indexes on code and picklist value).
            throw new DomainException(EvidenceDefaults.ChangedMeanwhileCode,
                "The agency's evidence defaults were being added at the same time. Seed them again: only what is still missing is added.", ex);
        }
        return seeded;
    }
}
