using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Application.Common.Extensions;

namespace Modules.Records.Application.Vehicles.Queries;

/// <summary>One vehicle, or null when it is not visible to the caller (roadmap 1.9).</summary>
[RequiresPermission(Permissions.VehicleRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record GetVehicleByIdQuery(Guid VehicleId) : IRequest<VehicleDto?>;

/// <summary>One vehicle by its record number, or null when it is not visible to the caller.</summary>
[RequiresPermission(Permissions.VehicleRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(RecordNumber))]
public sealed record GetVehicleByRecordNumberQuery(long RecordNumber) : IRequest<VehicleDto?>;

public sealed class GetVehicleHandlers :
    IRequestHandler<GetVehicleByIdQuery, VehicleDto?>,
    IRequestHandler<GetVehicleByRecordNumberQuery, VehicleDto?>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly ICaseAssigneeDirectory _directory;

    public GetVehicleHandlers(
        IApplicationDbContext db, ITenantProvider tenantProvider, ICurrentUserContext currentUser, ICaseAssigneeDirectory directory)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
        _directory = directory;
    }

    public Task<VehicleDto?> Handle(GetVehicleByIdQuery request, CancellationToken cancellationToken) =>
        LoadAsync(v => v.Id == request.VehicleId, cancellationToken);

    public Task<VehicleDto?> Handle(GetVehicleByRecordNumberQuery request, CancellationToken cancellationToken) =>
        LoadAsync(v => v.RecordNumber == request.RecordNumber, cancellationToken);

    private async Task<VehicleDto?> LoadAsync(
        System.Linq.Expressions.Expression<Func<Vehicle, bool>> match, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var vehicle = await _db.Vehicles
            .AsNoTracking()
            .Include(v => v.Plates)
            .Include(v => v.PersonLinks)
            .Where(v => v.JurisdictionId == jurisdictionId)
            .FirstOrDefaultAsync(match, cancellationToken);
        if (vehicle is null)
            return null;

        var agencyId = _tenantProvider.GetAgencyId();
        // A shared vehicle's lock is judged by the holder's agency's timeout, as the lock commands judge it, so
        // the page shows a lock exactly when acquiring it (the Modify button) would be refused. A save sent
        // without acquiring the lock is refused while anyone else's lock is on the row, expired or not.
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_db, vehicle.LockedByAgencyId ?? agencyId, cancellationToken);
        var dto = await VehicleDtoMapper.ToDtoAsync(_db, _tenantProvider, vehicle, vehicle.GetActiveLockHolder(lockTimeout), cancellationToken);
        var notices = await VehicleStatusNotices.ForVehiclesAsync(_db, _directory, [vehicle.Id], agencyId, cancellationToken);
        // The person section is the name index's: withheld (null), not empty, without name.read (D5).
        var people = _currentUser.HasPermission(Permissions.NameRead)
            ? await VehicleDtoMapper.PersonLinksAsync(_db, _tenantProvider, vehicle, cancellationToken)
            : null;
        return await WithoutHidingSourcesAsync(
            dto with { PersonLinks = people, StatusNotices = notices.GetValueOrDefault(vehicle.Id) ?? [] }, cancellationToken);
    }

    /// <summary>
    /// The vehicle without the reports its plates, people or record came from that show it to this caller only as one that leads
    /// back to a victim with a pseudonym (the owner's ruling of 23 December 2026), as one they may not read is left out.
    /// </summary>
    private async Task<VehicleDto> WithoutHidingSourcesAsync(VehicleDto vehicle, CancellationToken cancellationToken)
    {
        var sources = vehicle.Plates.Select(p => (Type: p.SourceOwnerType, Id: p.SourceOwnerId))
            .Concat((vehicle.PersonLinks ?? []).Select(l => (Type: l.SourceOwnerType, Id: l.SourceOwnerId)))
            .Append((Type: vehicle.CreatedFromOwnerType, Id: vehicle.CreatedFromOwnerId))
            .Where(s => s is { Type: not null, Id: not null }).Select(s => (s.Type!, s.Id!.Value));
        var hiding = await ScreenPseudonyms.ReportsHidingVehicleAsync(_db, _currentUser, vehicle.Id, sources, cancellationToken);
        if (hiding.Count == 0)
            return vehicle;
        bool Hides(string? type, Guid? id) => type is not null && id is { } owner && hiding.Contains((type, owner));
        var shown = vehicle with
        {
            Plates = vehicle.Plates.Select(p => Hides(p.SourceOwnerType, p.SourceOwnerId) ? p with { SourceOwnerType = null, SourceOwnerId = null } : p).ToList(),
            PersonLinks = vehicle.PersonLinks?.Select(l => Hides(l.SourceOwnerType, l.SourceOwnerId) ? l with { SourceOwnerType = null, SourceOwnerId = null } : l).ToList(),
        };
        return Hides(vehicle.CreatedFromOwnerType, vehicle.CreatedFromOwnerId)
            ? shown with { CreatedFromOwnerType = null, CreatedFromOwnerId = null } : shown;
    }
}

/// <summary>
/// A page of the jurisdiction's vehicles, through the query filters (another agency's unidentified vehicles are
/// never listed). VINs and plates are not filters here: they are searched by POST (D21).
/// </summary>
[RequiresPermission(Permissions.VehicleRead)]
[Audited(AuditKind.List)]
public sealed record GetVehiclesPageQuery(
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize,
    [property: AuditKeep] string? MakeCode = null,
    [property: AuditRedact(AuditMask.FreeText)] string? Model = null,
    [property: AuditKeep] string? StyleCode = null,
    [property: AuditKeep] string? ColorCode = null,
    [property: AuditKeep] string? VehicleTypeCode = null,
    int? ModelYearFrom = null,
    int? ModelYearTo = null,
    bool IdentifiedOnly = true,
    [property: AuditKeep] string? SortBy = null,
    bool SortDescending = true,
    // A name's vehicles (D5): those the person is linked to now or was, never by a removed link. Needs name.read.
    Guid? PersonNameId = null) : IRequest<PagedResult<VehicleListItemDto>>;

public static class VehicleListSorts
{
    public const string RecordNumber = "RecordNumber";
    public const string Make = "Make";
    public const string ModelYear = "ModelYear";
    public const string Updated = "Updated";

    public static readonly IReadOnlyList<string> All = [RecordNumber, Make, ModelYear, Updated];
}

public sealed class GetVehiclesPageQueryValidator : AbstractValidator<GetVehiclesPageQuery>
{
    public GetVehiclesPageQueryValidator()
    {
        RuleFor(x => x.PageNumber).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, ListPaging.MaxPageSize);
        RuleFor(x => x.MakeCode).MaximumLength(Vehicle.CodeMaxLength);
        RuleFor(x => x.Model).MaximumLength(Vehicle.ModelMaxLength);
        RuleFor(x => x.StyleCode).MaximumLength(Vehicle.CodeMaxLength);
        RuleFor(x => x.ColorCode).MaximumLength(Vehicle.CodeMaxLength);
        RuleFor(x => x.VehicleTypeCode)
            .Must(t => string.IsNullOrWhiteSpace(t) || VehicleTypes.Find(t) is not null)
            .WithMessage($"The vehicle type must be one of: {string.Join(", ", VehicleTypes.All)}.");
        RuleFor(x => x.ModelYearTo).GreaterThanOrEqualTo(x => x.ModelYearFrom)
            .When(x => x.ModelYearFrom.HasValue && x.ModelYearTo.HasValue);
        RuleFor(x => x.SortBy)
            .Must(s => string.IsNullOrWhiteSpace(s) || VehicleListSorts.All.Contains(s))
            .WithMessage($"Sort by one of: {string.Join(", ", VehicleListSorts.All)}.");
    }
}

public sealed class GetVehiclesPageHandler : IRequestHandler<GetVehiclesPageQuery, PagedResult<VehicleListItemDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public GetVehiclesPageHandler(IApplicationDbContext db, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<PagedResult<VehicleListItemDto>> Handle(GetVehiclesPageQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var query = _db.VehicleReadModels.AsNoTracking().Where(v => v.JurisdictionId == jurisdictionId);

        if (request.PersonNameId is { } nameId)
        {
            // Who owns or uses a vehicle is the name index's: asking by person needs name.read.
            VehicleRules.EnsureCanReadNames(_currentUser);
            // A person who is only a juvenile subject, hidden from this reader, has no vehicles for them (roadmap 1.3, D15).
            var linked = _db.VehiclePersonLinks
                .Where(l => l.JurisdictionId == jurisdictionId && l.NameId == nameId && l.RemovedAtUtc == null)
                .WhereNameAllows(_db.Access, l => l.NameId)
                .WhereSourceAllows(_db.Access, l => l.SourceOwnerId) // nor by a link learned from a report closed to them (3.3 D18)
                .Select(l => l.VehicleId);
            query = query.Where(v => linked.Contains(v.Id));
        }

        if (request.IdentifiedOnly)
            query = query.Where(v => v.IsIdentified);
        if (Code(request.MakeCode) is { } make)
            query = query.Where(v => v.MakeCode == make);
        if (Code(request.StyleCode) is { } style)
            query = query.Where(v => v.StyleCode == style);
        if (Code(request.ColorCode) is { } color)
            query = query.Where(v => v.PrimaryColorCode == color || v.SecondaryColorCode == color);
        if (VehicleTypes.Find(request.VehicleTypeCode) is { } type)
            query = query.Where(v => v.VehicleTypeCode == type);
        if (request.ModelYearFrom is { } from)
            query = query.Where(v => v.ModelYear >= from);
        if (request.ModelYearTo is { } to)
            query = query.Where(v => v.ModelYear <= to);
        if (!string.IsNullOrWhiteSpace(request.Model))
        {
            // Case-insensitive on every provider: both sides lower-cased (PostgreSQL rule).
            var model = request.Model.Trim().ToLower();
            query = query.Where(v => v.Model != null && v.Model.ToLower().Contains(model));
        }

        query = (request.SortBy, request.SortDescending) switch
        {
            (VehicleListSorts.Make, false) => query.OrderBy(v => v.MakeCode).ThenBy(v => v.RecordNumber),
            (VehicleListSorts.Make, true) => query.OrderByDescending(v => v.MakeCode).ThenByDescending(v => v.RecordNumber),
            (VehicleListSorts.ModelYear, false) => query.OrderBy(v => v.ModelYear).ThenBy(v => v.RecordNumber),
            (VehicleListSorts.ModelYear, true) => query.OrderByDescending(v => v.ModelYear).ThenByDescending(v => v.RecordNumber),
            (VehicleListSorts.Updated, false) => query.OrderBy(v => v.UpdatedAtUtc).ThenBy(v => v.RecordNumber),
            (VehicleListSorts.Updated, true) => query.OrderByDescending(v => v.UpdatedAtUtc).ThenByDescending(v => v.RecordNumber),
            (_, false) => query.OrderBy(v => v.RecordNumber),
            _ => query.OrderByDescending(v => v.RecordNumber),
        };

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .Skip((request.PageNumber - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToListAsync(cancellationToken);

        var items = await VehicleListItems.ToDtosAsync(_db, _tenantProvider, rows, cancellationToken);

        return new PagedResult<VehicleListItemDto>(items, total, request.PageNumber, request.PageSize);
    }

    private static string? Code(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();
}

/// <summary>List rows from read model rows, with the viewer's labels: the list, and the plate and VIN searches.</summary>
internal static class VehicleListItems
{
    public static async Task<IReadOnlyList<VehicleListItemDto>> ToDtosAsync(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        IReadOnlyList<Modules.Records.Application.ReadModels.VehicleReadModel> rows,
        CancellationToken cancellationToken)
    {
        var labels = await VehicleRules.LabelsAsync(db, tenantProvider,
            rows.SelectMany(r => new (string, string?)[]
            {
                (PicklistTypes.VehicleMake, r.MakeCode), (PicklistTypes.VehicleColor, r.PrimaryColorCode)
            }),
            cancellationToken);

        return rows.Select(r => new VehicleListItemDto(
            r.Id,
            r.RecordNumber,
            r.VinState,
            r.Vin,
            !string.IsNullOrEmpty(r.VinWarnings),
            r.IsIdentified,
            r.ModelYear,
            r.MakeCode,
            labels(PicklistTypes.VehicleMake, r.MakeCode),
            r.Model,
            r.StyleCode,
            r.PrimaryColorCode,
            labels(PicklistTypes.VehicleColor, r.PrimaryColorCode),
            r.SecondaryColorCode,
            r.VehicleTypeCode,
            r.CurrentPlateNumber,
            r.CurrentPlateStateCode,
            r.IsLocked,
            r.LockedByUserId,
            r.UpdatedAtUtc)).ToList();
    }
}

/// <summary>The vehicle as a reader may see it (D20).</summary>
internal static class VehicleDtoMapper
{
    /// <summary>
    /// The vehicle's person links as the reader may see them (D5, D20): removed ones only to the agency that recorded
    /// them; who recorded a link, and its source report, only to that agency and only when it may read the report.
    /// The caller has checked <see cref="Permissions.NameRead"/>.
    /// </summary>
    public static async Task<IReadOnlyList<VehiclePersonLinkDto>> PersonLinksAsync(
        IApplicationDbContext db, ITenantProvider tenantProvider, Vehicle vehicle, CancellationToken cancellationToken)
    {
        var agencyId = tenantProvider.GetAgencyId();
        var zoneOf = await VehicleRules.RecordingZonesAsync(db, [vehicle], cancellationToken);
        var links = vehicle.PersonLinks
            .Where(l => !l.IsRemoved || l.RecordedByAgencyId == agencyId)
            .OrderByDescending(l => l.IsCurrent)
            .ThenBy(l => VehiclePersonRoles.All.ToList().IndexOf(l.Role))
            .ThenByDescending(l => l.FromDate ?? AgencyTimeZone.ToAgencyTime(l.RecordedAtUtc, zoneOf(l.RecordedByAgencyId)).Date)
            .ThenByDescending(l => l.RecordedAtUtc)
            .ToList();
        if (links.Count == 0)
            return [];

        // A person who is only a juvenile subject, hidden from this reader, is left off the vehicle with their links (roadmap
        // 1.3, D15): a row with no name would still say someone of that role is on file.
        var hidden = await AgencyScopeExtensions.HiddenNamesAsync(
            db.JuvenileOnlyNameRecords, db.Access, links.Select(l => l.NameId).ToList(), cancellationToken);
        // The same for a link learned from a report closed to them (roadmap 1.20; 3.3 D18).
        var vehicleId = vehicle.Id;
        var closed = await db.VehiclePersonLinks.Where(l => l.VehicleId == vehicleId)
            .WhereSourceCloses(db.Access, l => l.SourceOwnerId).Select(l => l.Id).ToListAsync(cancellationToken);
        links = links.Where(l => !hidden.Contains(l.NameId) && !closed.Contains(l.Id)).ToList();
        if (links.Count == 0)
            return [];

        var nameIds = links.Select(l => l.NameId).Distinct().ToList();
        var jurisdictionId = vehicle.JurisdictionId;
        var names = (await db.NameReadModels.AsNoTracking()
                .WhereNameAllows(db.Access, n => n.Id)
                .Where(n => n.JurisdictionId == jurisdictionId && nameIds.Contains(n.Id))
                .Select(n => new { n.Id, n.RecordNumber, n.NameType, n.LastOrBusinessName, n.FirstName, n.MiddleName, n.MergedIntoNameId })
                .ToListAsync(cancellationToken))
            .ToDictionary(n => n.Id);
        // A link a merge left on the merged-away name (its survivor already held the role) says which record it is now.
        var survivorIds = names.Values.Where(n => n.MergedIntoNameId is not null).Select(n => n.MergedIntoNameId!.Value).Distinct().ToList();
        var survivors = survivorIds.Count == 0
            ? new Dictionary<Guid, long>()
            : await db.NameReadModels.AsNoTracking()
                .WhereNameAllows(db.Access, n => n.Id)
                .Where(n => n.JurisdictionId == jurisdictionId && survivorIds.Contains(n.Id))
                .ToDictionaryAsync(n => n.Id, n => n.RecordNumber, cancellationToken);

        var labels = await VehicleRules.LabelsAsync(db, tenantProvider,
            links.Select(l => (PicklistTypes.VehiclePersonRole, (string?)l.Role)), cancellationToken);

        var visibleSources = new HashSet<Guid>();
        foreach (var link in links.Where(l => l.RecordedByAgencyId == agencyId && l.Source is not null))
        {
            if (await AgencyRecordAccess.CanAccessOwnerAsync(db, link.SourceOwnerType!, link.SourceOwnerId!.Value, cancellationToken))
                visibleSources.Add(link.Id);
        }

        return links.Select(l =>
        {
            var name = names.GetValueOrDefault(l.NameId);
            var own = l.RecordedByAgencyId == agencyId;
            var sourceVisible = visibleSources.Contains(l.Id);
            return new VehiclePersonLinkDto(
                l.Id,
                l.NameId,
                name?.RecordNumber,
                name?.NameType,
                name?.LastOrBusinessName,
                name?.FirstName,
                name?.MiddleName,
                l.Role,
                labels(PicklistTypes.VehiclePersonRole, l.Role) ?? VehiclePersonRoles.Label(l.Role),
                l.Basis,
                VehiclePersonBases.Label(l.Basis),
                l.FromDate,
                l.ToDate,
                l.IsCurrent,
                l.IsRemoved,
                own,
                own ? l.RecordedByUserId : null,
                own ? l.RecordedAtUtc : null,
                sourceVisible ? l.SourceOwnerType : null,
                sourceVisible ? l.SourceOwnerId : null,
                name?.MergedIntoNameId is { } survivorId && survivors.TryGetValue(survivorId, out var survivorNumber)
                    ? survivorNumber
                    : null);
        }).ToList();
    }

    public static async Task<VehicleDto> ToDtoAsync(
        IApplicationDbContext db, ITenantProvider tenantProvider, Vehicle vehicle, Guid? lockHolder, CancellationToken cancellationToken)
    {
        var agencyId = tenantProvider.GetAgencyId();
        var own = vehicle.AgencyId == agencyId;

        var zoneOf = await VehicleRules.RecordingZonesAsync(db, [vehicle], cancellationToken);

        // A removed plate is its recording agency's only.
        var plates = vehicle.Plates
            .Where(p => p.IsVisibleTo(agencyId))
            .OrderByDescending(p => p.IsCurrent)
            .ThenByDescending(p => p.CountsFrom(zoneOf))
            .ThenByDescending(p => p.RecordedAtUtc)
            .ToList();

        var labels = await VehicleRules.LabelsAsync(db, tenantProvider,
            new (string, string?)[]
            {
                (PicklistTypes.VehicleMake, vehicle.MakeCode), (PicklistTypes.VehicleStyle, vehicle.StyleCode),
                (PicklistTypes.VehicleColor, vehicle.PrimaryColorCode), (PicklistTypes.VehicleColor, vehicle.SecondaryColorCode),
                (PicklistTypes.VehicleType, vehicle.VehicleTypeCode)
            }
            .Concat(plates.SelectMany(p => new (string, string?)[] { (PicklistTypes.State, p.StateCode), (PicklistTypes.PlateType, p.PlateTypeCode) })),
            cancellationToken);

        var visibleSources = new HashSet<Guid>();
        foreach (var plate in plates.Where(p => p.RecordedByAgencyId == agencyId && p.Source is not null))
        {
            if (await AgencyRecordAccess.CanAccessOwnerAsync(db, plate.SourceOwnerType!, plate.SourceOwnerId!.Value, cancellationToken))
                visibleSources.Add(plate.Id);
        }

        var createdFromVisible = own && vehicle.CreatedFromOwnerType is { } fromType && vehicle.CreatedFromOwnerId is { } fromId
            && await AgencyRecordAccess.CanAccessOwnerAsync(db, fromType, fromId, cancellationToken);

        return new VehicleDto(
            vehicle.Id,
            vehicle.RecordNumber,
            vehicle.VinState,
            vehicle.Vin,
            vehicle.GetVinWarnings(),
            vehicle.IsIdentified,
            vehicle.ModelYear,
            vehicle.MakeCode,
            labels(PicklistTypes.VehicleMake, vehicle.MakeCode),
            vehicle.ModelCode,
            vehicle.Model,
            vehicle.StyleCode,
            labels(PicklistTypes.VehicleStyle, vehicle.StyleCode),
            vehicle.PrimaryColorCode,
            labels(PicklistTypes.VehicleColor, vehicle.PrimaryColorCode),
            vehicle.SecondaryColorCode,
            labels(PicklistTypes.VehicleColor, vehicle.SecondaryColorCode),
            vehicle.VehicleTypeCode,
            labels(PicklistTypes.VehicleType, vehicle.VehicleTypeCode),
            vehicle.OwnerAppliedNumberAsMarked,
            vehicle.Features,
            plates.Select(p =>
            {
                var ownPlate = p.RecordedByAgencyId == agencyId;
                var sourceVisible = visibleSources.Contains(p.Id);
                return new VehiclePlateDto(
                    p.Id,
                    p.Number,
                    p.StateCode,
                    labels(PicklistTypes.State, p.StateCode),
                    p.ExpiryYear,
                    p.IsNonExpiring,
                    p.PlateTypeCode,
                    labels(PicklistTypes.PlateType, p.PlateTypeCode),
                    p.FromDate,
                    p.ToDate,
                    p.IsCurrent,
                    p.IsRemoved,
                    ownPlate,
                    ownPlate ? p.RecordedByUserId : null,
                    ownPlate ? p.RecordedAtUtc : null,
                    sourceVisible ? p.SourceOwnerType : null,
                    sourceVisible ? p.SourceOwnerId : null);
            }).ToList(),
            lockHolder.HasValue,
            lockHolder,
            own,
            own ? vehicle.CreatedBy : null,
            own ? vehicle.CreatedAt : null,
            createdFromVisible ? vehicle.CreatedFromOwnerType : null,
            createdFromVisible ? vehicle.CreatedFromOwnerId : null);
    }
}
