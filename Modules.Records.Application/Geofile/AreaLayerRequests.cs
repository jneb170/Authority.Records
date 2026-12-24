using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Geofile;

/// <summary>
/// The agency's area layers, by name (roadmap 1.12, D27): beats and districts are no secret, so whoever reads locations reads them, for
/// a filter or the map.
/// </summary>
[RequiresPermission(Permissions.LocationRead)]
[Audited(AuditKind.Reference)]
public sealed record GetAreaLayersQuery : IRequest<IReadOnlyList<AreaLayerDto>>;

/// <summary>A layer's boundary versions, the latest date first, drafts among them.</summary>
[RequiresPermission(Permissions.LocationRead)]
[Audited(AuditKind.Reference)]
public sealed record GetAreaVersionsQuery(Guid LayerId) : IRequest<IReadOnlyList<AreaVersionDto>>;

/// <summary>The areas of a version, by code, with their shapes when <paramref name="IncludeGeometry"/> asks for them.</summary>
[RequiresPermission(Permissions.LocationRead)]
[Audited(AuditKind.Reference)]
public sealed record GetAreasQuery(Guid LayerId, Guid VersionId, bool IncludeGeometry = false) : IRequest<IReadOnlyList<AreaDto>>;

/// <summary>Adds a layer, with no boundaries yet. The name is typed by an administrator, so the trail scrubs it as typed text.</summary>
[RequiresPermission(Permissions.AdminGeofile)]
[Audited(AuditKind.Admin)]
public sealed record CreateAreaLayerCommand(
    [property: AuditKeep] string? Kind,
    [property: AuditRedact(AuditMask.FreeText)] string? Name,
    Guid? ParentLayerId,
    bool UsableInPublicOutputs) : IRequest<AreaLayerDto>;

/// <summary>Replaces what a layer says of itself; its versions stay as they are.</summary>
/// <param name="ExpectedVersion">The <see cref="AreaLayerDto.Version"/> the change was made from.</param>
[RequiresPermission(Permissions.AdminGeofile)]
[Audited(AuditKind.Admin)]
public sealed record UpdateAreaLayerCommand(
    Guid LayerId,
    [property: AuditKeep] string? Kind,
    [property: AuditRedact(AuditMask.FreeText)] string? Name,
    Guid? ParentLayerId,
    bool UsableInPublicOutputs,
    long? ExpectedVersion) : IRequest<AreaLayerDto>;

public sealed class CreateAreaLayerValidator : AbstractValidator<CreateAreaLayerCommand>
{
    public CreateAreaLayerValidator()
    {
        RuleFor(c => c.Kind).IsAnAreaLayerKind();
        RuleFor(c => c.Name).IsAnAreaLayerName();
        RuleFor(c => c.ParentLayerId).NotEqual(Guid.Empty).WithMessage("Choose one of the agency's layers for this one to be within.");
    }
}

public sealed class UpdateAreaLayerValidator : AbstractValidator<UpdateAreaLayerCommand>
{
    public UpdateAreaLayerValidator()
    {
        RuleFor(c => c.LayerId).NotEmpty();
        RuleFor(c => c.Kind).IsAnAreaLayerKind();
        RuleFor(c => c.Name).IsAnAreaLayerName();
        RuleFor(c => c.ParentLayerId).NotEqual(Guid.Empty).WithMessage("Choose one of the agency's layers for this one to be within.")
            .NotEqual(c => c.LayerId).WithMessage("A layer cannot be placed within itself.");
        RuleFor(c => c.ExpectedVersion).NotNull().WithMessage("Say which version of the layer was changed.");
    }
}

internal static class AreaLayerFieldRules
{
    public static void IsAnAreaLayerKind<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(k => AreaLayerKinds.Find(k) is not null).WithMessage($"Choose what kind of area the layer holds: {string.Join(", ", AreaLayerKinds.All)}.");

    public static void IsAnAreaLayerName<T>(this IRuleBuilderInitial<T, string?> rule) =>
        rule.Custom((name, context) =>
        {
            if (AreaLayer.NameRefusal(name) is { } refusal)
                context.AddFailure(refusal);
        });
}

/// <summary>What the geofile's handlers share: whose agency, its layers and their versions, and how each is shown.</summary>
internal static class AreaStore
{
    public const string TooManyLayersCode = "area-layer.too-many";
    public const string NameTakenCode = "area-layer.name-taken";

    /// <summary>The agency a change is made for; the queries' filters keep every read to it as well.</summary>
    public static Guid RequireAgency(ITenantProvider tenant)
    {
        var agencyId = tenant.GetAgencyId();
        return agencyId != Guid.Empty ? agencyId : throw new InvalidOperationException("Choose an agency before changing its area layers.");
    }

    public static async Task<IReadOnlyList<AreaLayer>> LayersAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        await db.AreaLayers.Where(l => l.AgencyId == agencyId).ToListAsync(cancellationToken);

    /// <summary>The agency's layer. Another agency's is not found, not refused.</summary>
    public static async Task<AreaLayer> LayerAsync(IApplicationDbContext db, Guid agencyId, Guid layerId, CancellationToken cancellationToken) =>
        await db.AreaLayers.FirstOrDefaultAsync(l => l.Id == layerId && l.AgencyId == agencyId, cancellationToken) ?? throw LayerNotFound();

    /// <summary>Every version of a layer, without its areas.</summary>
    public static IQueryable<AreaLayerVersion> Versions(IApplicationDbContext db, Guid agencyId, Guid layerId) =>
        db.AreaLayerVersions.Where(v => v.AgencyId == agencyId && v.LayerId == layerId);

    public static InvalidOperationException LayerNotFound() => new("Area layer not found.");

    public static InvalidOperationException VersionNotFound() => new("Area version not found.");

    /// <summary>Saves a change; one that meets another's of the same layer is refused as one made from an older copy is.</summary>
    public static async Task SaveAsync(IApplicationDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw Stale();
        }
    }

    public static RecordVersionConflictException Stale() => new("area layer");

    public static AreaLayerDto ToDto(AreaLayer layer, IReadOnlyCollection<AreaLayerVersion> versions, DateOnly today) => new(
        layer.Id, layer.Kind, layer.Name, layer.ParentLayerId, layer.UsableInPublicOutputs,
        AreaLayerVersion.InForceOn(versions, today)?.Id,
        versions.Count(v => v.Status != AreaVersionStatuses.Draft), versions.Count(v => v.Status == AreaVersionStatuses.Draft),
        layer.Version);

    public static async Task<AreaLayerDto> ToDtoAsync(IApplicationDbContext db, AreaLayer layer, DateOnly today, CancellationToken cancellationToken) =>
        ToDto(layer, await Versions(db, layer.AgencyId, layer.Id).AsNoTracking().ToListAsync(cancellationToken), today);

    /// <summary>The versions as they are shown: the latest date first, and of one date its drafts, the one in force, then those replaced.</summary>
    /// <param name="versions">Every version of one layer.</param>
    public static async Task<IReadOnlyList<AreaVersionDto>> ToDtosAsync(
        IApplicationDbContext db, IUserLookupService users, Guid agencyId, IReadOnlyCollection<AreaLayerVersion> versions, DateOnly today,
        CancellationToken cancellationToken)
    {
        if (versions.Count == 0)
            return [];
        var names = await users.GetDisplayNamesAsync(
            versions.Select(v => v.LoadedByUserId).Concat(versions.Select(v => v.ActivatedByUserId).OfType<Guid>()).Distinct(), cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        (double Latitude, double Longitude)? start = MapCoordinates.TryParse(settings.StoredValue(ConfigurationKeys.MapStartCoordinates), out var latitude, out var longitude)
            ? (latitude, longitude)
            : null;
        var inForce = AreaLayerVersion.InForceOn(versions, today);
        return versions
            .OrderByDescending(v => v.EffectiveOn).ThenBy(v => v.Status == AreaVersionStatuses.Draft ? 0 : v.Counts ? 1 : 2)
            .ThenByDescending(v => v.LoadedAtUtc).ThenBy(v => v.Id)
            .Select(v =>
            {
                var box = v is { South: { } south, West: { } west, North: { } north, East: { } east } ? new AreaBox(south, west, north, east) : null;
                return new AreaVersionDto(
                    v.Id, v.LayerId, v.EffectiveOn, v.Status, v.Format, v.FileName, v.FileBytes, v.FileSha256, v.AreaCount, v.AddressRangeCount,
                    v.RefusedCount, box,
                    box is not null && start is { } from && AreaGeometry.MetersFrom(box, from.Latitude, from.Longitude) > AreaFileLimits.FarMeters,
                    v == inForce, v.Counts ? v.InForceThrough(versions) : null, v.ReplacedByVersionId,
                    v.LoadedAtUtc, names.GetValueOrDefault(v.LoadedByUserId), v.ActivatedAtUtc,
                    v.ActivatedByUserId is { } by ? names.GetValueOrDefault(by) : null);
            })
            .ToList();
    }
}

public sealed class GetAreaLayersHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyWallClock clock)
    : IRequestHandler<GetAreaLayersQuery, IReadOnlyList<AreaLayerDto>>
{
    public async Task<IReadOnlyList<AreaLayerDto>> Handle(GetAreaLayersQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var layers = await db.AreaLayers.AsNoTracking().Where(l => l.AgencyId == agencyId).ToListAsync(cancellationToken);
        var versions = (await db.AreaLayerVersions.AsNoTracking().Where(v => v.AgencyId == agencyId).ToListAsync(cancellationToken)).ToLookup(v => v.LayerId);
        var today = DateOnly.FromDateTime(clock.Now);
        return layers.OrderBy(l => l.FoldedName, StringComparer.Ordinal).Select(l => AreaStore.ToDto(l, [.. versions[l.Id]], today)).ToList();
    }
}

public sealed class GetAreaVersionsHandler(IApplicationDbContext db, ITenantProvider tenant, IUserLookupService users, IAgencyWallClock clock)
    : IRequestHandler<GetAreaVersionsQuery, IReadOnlyList<AreaVersionDto>>
{
    public async Task<IReadOnlyList<AreaVersionDto>> Handle(GetAreaVersionsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        if (!await db.AreaLayers.AnyAsync(l => l.Id == request.LayerId && l.AgencyId == agencyId, cancellationToken))
            throw AreaStore.LayerNotFound();
        var versions = await AreaStore.Versions(db, agencyId, request.LayerId).AsNoTracking().ToListAsync(cancellationToken);
        return await AreaStore.ToDtosAsync(db, users, agencyId, versions, DateOnly.FromDateTime(clock.Now), cancellationToken);
    }
}

public sealed class GetAreasHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<GetAreasQuery, IReadOnlyList<AreaDto>>
{
    public async Task<IReadOnlyList<AreaDto>> Handle(GetAreasQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        if (!await AreaStore.Versions(db, agencyId, request.LayerId).AnyAsync(v => v.Id == request.VersionId, cancellationToken))
            throw AreaStore.VersionNotFound();
        var ranges = await db.AreaAddressRanges.AsNoTracking()
            .Where(r => r.AgencyId == agencyId && r.VersionId == request.VersionId)
            .GroupBy(r => r.AreaCode).Select(g => new { Code = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Code, g => g.Count, cancellationToken);
        var areas = await db.Areas.AsNoTracking()
            .Where(a => a.AgencyId == agencyId && a.VersionId == request.VersionId)
            // A city's shapes are megabytes: read only when they are asked for.
            .Select(a => new { a.Code, a.Name, a.ParentCode, a.South, a.West, a.North, a.East, Shape = request.IncludeGeometry ? a.GeometryJson : null })
            .ToListAsync(cancellationToken);
        return areas.OrderBy(a => a.Code, StringComparer.Ordinal)
            .Select(a => new AreaDto(
                a.Code, a.Name, a.ParentCode,
                a is { South: { } south, West: { } west, North: { } north, East: { } east } ? new AreaBox(south, west, north, east) : null,
                ranges.GetValueOrDefault(a.Code),
                a.Shape is null ? null : new AreaGeometryDto("MultiPolygon", AreaShape.Coordinates(a.Shape))))
            .ToList();
    }
}

public sealed class CreateAreaLayerHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyWallClock clock)
    : IRequestHandler<CreateAreaLayerCommand, AreaLayerDto>
{
    public async Task<AreaLayerDto> Handle(CreateAreaLayerCommand request, CancellationToken cancellationToken)
    {
        var agencyId = AreaStore.RequireAgency(tenant);
        var layers = await AreaStore.LayersAsync(db, agencyId, cancellationToken);
        if (layers.Count >= AreaLayer.MaxPerAgency)
            throw new DomainException(AreaStore.TooManyLayersCode, $"An agency keeps at most {AreaLayer.MaxPerAgency} area layers. Change one that is no longer used.");
        var layer = AreaLayer.Create(
            tenant.GetJurisdictionId(), agencyId, request.Kind, request.Name, request.ParentLayerId, request.UsableInPublicOutputs, layers);
        db.AreaLayers.Add(layer);
        await AreaLayerSaving.SaveAsync(db, layer, layers, cancellationToken);
        return AreaStore.ToDto(layer, [], DateOnly.FromDateTime(clock.Now));
    }
}

public sealed class UpdateAreaLayerHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyWallClock clock)
    : IRequestHandler<UpdateAreaLayerCommand, AreaLayerDto>
{
    public async Task<AreaLayerDto> Handle(UpdateAreaLayerCommand request, CancellationToken cancellationToken)
    {
        var agencyId = AreaStore.RequireAgency(tenant);
        var layers = await AreaStore.LayersAsync(db, agencyId, cancellationToken);
        var layer = layers.FirstOrDefault(l => l.Id == request.LayerId) ?? throw AreaStore.LayerNotFound();
        if (layer.Version != request.ExpectedVersion)
            throw AreaStore.Stale();
        layer.Update(request.Kind, request.Name, request.ParentLayerId, request.UsableInPublicOutputs, layers);
        await AreaLayerSaving.SaveAsync(db, layer, layers, cancellationToken);
        return await AreaStore.ToDtoAsync(db, layer, DateOnly.FromDateTime(clock.Now), cancellationToken);
    }
}

internal static class AreaLayerSaving
{
    /// <summary>
    /// Saves a layer whose name no other has. The layers above it are written too, so that two changes that each place one layer within the
    /// other cannot both be saved.
    /// </summary>
    public static async Task SaveAsync(
        IApplicationDbContext db, AreaLayer layer, IReadOnlyList<AreaLayer> layers, CancellationToken cancellationToken)
    {
        if (layers.Any(l => l.Id != layer.Id && l.FoldedName == layer.FoldedName))
            throw NameTaken();
        var seen = new HashSet<Guid>();
        for (var above = layer.ParentLayerId; above is { } id && seen.Add(id); )
        {
            var parent = layers.First(l => l.Id == id);
            db.TouchConcurrencyToken(parent);
            above = parent.ParentLayerId;
        }
        try
        {
            await AreaStore.SaveAsync(db, cancellationToken);
        }
        catch (DbUpdateException)
        {
            // The same name given to two at one moment (the unique index): the first one has it.
            if (!await db.AreaLayers.AsNoTracking().AnyAsync(
                    l => l.AgencyId == layer.AgencyId && l.Id != layer.Id && l.FoldedName == layer.FoldedName, cancellationToken))
                throw;
            throw NameTaken();
        }
    }

    private static DomainException NameTaken() => new(AreaStore.NameTakenCode, "The agency has a layer of this name already. Choose another name.");
}
