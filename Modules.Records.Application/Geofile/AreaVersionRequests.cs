using System.Security.Cryptography;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Geofile;

/// <summary>
/// Loads a boundary file as a draft version of a layer (roadmap 1.12, D16). What can be read is in the draft and what cannot is listed; a
/// file of which nothing can be read is refused (<see cref="AreaImportRefusedException"/>). The trail keeps which file it was, never what
/// it held.
/// </summary>
/// <param name="CodeProperty">For GeoJSON, the property that holds an area's code.</param>
/// <param name="NameProperty">The property that holds its name; without one an area goes by its code.</param>
/// <param name="ParentCodeProperty">The property that holds the code of the area above it.</param>
[RequiresPermission(Permissions.AdminGeofile)]
[Audited(AuditKind.Admin)]
public sealed record ImportAreaVersionCommand(
    Guid LayerId,
    DateOnly? EffectiveOn,
    [property: AuditKeep] string? Format,
    [property: AuditRedact(AuditMask.FreeText)] string? FileName,
    [property: AuditRedact(AuditMask.Omit)] byte[]? Content,
    [property: AuditRedact(AuditMask.FreeText)] string? CodeProperty = null,
    [property: AuditRedact(AuditMask.FreeText)] string? NameProperty = null,
    [property: AuditRedact(AuditMask.FreeText)] string? ParentCodeProperty = null) : IRequest<AreaImportDto>, IExemptFromDemoWriteSizeLimit
{
    /// <summary>The file's size and digest, by which the trail names it.</summary>
    public int FileBytes => Content?.Length ?? 0;

    [AuditKeep]
    public string FileSha256 { get; } = Convert.ToHexStringLower(SHA256.HashData(Content ?? []));

    /// <summary>The file by size only: never its content.</summary>
    public override string ToString() => $"Boundary file for layer {LayerId} ({FileBytes} bytes)";
}

/// <summary>
/// Puts a draft in force from its date (D14; the owner, 22 December 2026). No report moves: what a past date changes for the reports
/// since is a later, explicit act (<see cref="RederiveAreaStampsCommand"/>), and the answer says for how many it would.
/// </summary>
/// <param name="ReplacesVersionId">The version of the same date whose place it takes; refused without it when there is one.</param>
[RequiresPermission(Permissions.AdminGeofile)]
[Audited(AuditKind.Admin)]
public sealed record ActivateAreaVersionCommand(Guid LayerId, Guid VersionId, Guid? ReplacesVersionId = null) : IRequest<AreaVersionDto>;

/// <summary>Deletes a draft with its areas. A version once activated is never deleted.</summary>
[RequiresPermission(Permissions.AdminGeofile)]
[Audited(AuditKind.Admin)]
public sealed record DeleteAreaVersionCommand(Guid LayerId, Guid VersionId) : IRequest;

public sealed class ImportAreaVersionValidator : AbstractValidator<ImportAreaVersionCommand>
{
    private const int PropertyMaxLength = 100;

    public ImportAreaVersionValidator()
    {
        RuleFor(c => c.LayerId).NotEmpty();
        RuleFor(c => c.EffectiveOn).NotNull().WithMessage("Give the first day the boundaries apply to.")
            .InclusiveBetween(AreaLayerVersion.EarliestDate, AreaLayerVersion.LatestDate)
            .WithMessage($"The date the boundaries take effect is from {AreaLayerVersion.EarliestDate:yyyy} to {AreaLayerVersion.LatestDate:yyyy}.");
        RuleFor(c => c.Format).Must(f => AreaFileFormats.Find(f) is not null).WithMessage($"Say what the file holds: {string.Join(" or ", AreaFileFormats.All)}.");
        RuleFor(c => c.FileName).NotEmpty().MaximumLength(AreaLayerVersion.FileNameMaxLength)
            .Must(n => n is null || AgencyRole.UnsafeCharacter(n) is null).WithMessage("The file's name holds a character that a name cannot. Rename the file.");
        RuleFor(c => c.Content).Must(c => c is { Length: > 0 }).WithMessage("The file is empty.")
            .Must(c => c is null || c.Length <= AreaFileLimits.MaxBytes).WithMessage($"A boundary file is at most {AreaFileLimits.MaxMegabytes} MB.");
        RuleFor(c => c.CodeProperty).NotEmpty().When(c => AreaFileFormats.Find(c.Format) == AreaFileFormats.GeoJson)
            .WithMessage("Name the property that holds each area's code.");
        RuleFor(c => c.CodeProperty).MaximumLength(PropertyMaxLength);
        RuleFor(c => c.NameProperty).MaximumLength(PropertyMaxLength);
        RuleFor(c => c.ParentCodeProperty).MaximumLength(PropertyMaxLength);
    }
}

public sealed class ActivateAreaVersionValidator : AbstractValidator<ActivateAreaVersionCommand>
{
    public ActivateAreaVersionValidator()
    {
        RuleFor(c => c.LayerId).NotEmpty();
        RuleFor(c => c.VersionId).NotEmpty();
        RuleFor(c => c.ReplacesVersionId).NotEqual(Guid.Empty);
    }
}

public sealed class DeleteAreaVersionValidator : AbstractValidator<DeleteAreaVersionCommand>
{
    public DeleteAreaVersionValidator()
    {
        RuleFor(c => c.LayerId).NotEmpty();
        RuleFor(c => c.VersionId).NotEmpty();
    }
}

public sealed class ImportAreaVersionHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IUserLookupService users, IAgencyWallClock clock)
    : IRequestHandler<ImportAreaVersionCommand, AreaImportDto>
{
    /// <summary>The most drafts a layer keeps, so that uploads nobody activates do not fill the database.</summary>
    public const int MaxDrafts = 10;

    public const string DemoCode = "area.import-demo";
    public const string TooManyDraftsCode = "area.version-too-many-drafts";

    public async Task<AreaImportDto> Handle(ImportAreaVersionCommand request, CancellationToken cancellationToken)
    {
        // A visitor to the demo redraws nobody's beats, whatever role they were given, and the demo's quota counts records, not a file's areas.
        if (currentUser.IsDemoUser)
            throw new DomainException(DemoCode, "The demo takes no boundary files.");
        var agencyId = AreaStore.RequireAgency(tenant);
        var layer = await AreaStore.LayerAsync(db, agencyId, request.LayerId, cancellationToken);
        if (await AreaStore.Versions(db, agencyId, layer.Id).CountAsync(v => v.Status == AreaVersionStatuses.Draft, cancellationToken) >= MaxDrafts)
            throw new DomainException(TooManyDraftsCode, $"A layer keeps at most {MaxDrafts} drafts. Delete one that will not be used.");

        var format = AreaFileFormats.Find(request.Format)!;
        var content = format == AreaFileFormats.GeoJson
            ? GeoJsonAreaReader.Read(request.Content!, new(request.CodeProperty!.Trim(), Named(request.NameProperty), Named(request.ParentCodeProperty)), cancellationToken)
            : AddressRangeCsvReader.Read(request.Content, cancellationToken);
        var version = AreaLayerVersion.Load(
            layer, request.EffectiveOn!.Value, new(format, request.FileName!.Trim(), request.FileBytes, request.FileSha256),
            content.Areas, content.AddressRanges, content.Refused.Count, tenant.GetUserId(), clock.UtcNow);
        db.AreaLayerVersions.Add(version);
        await AreaStore.SaveAsync(db, cancellationToken);

        var shown = await AreaStore.ToDtosAsync(db, users, agencyId, [version], DateOnly.FromDateTime(clock.Now), cancellationToken);
        return new(shown[0], [.. content.Refused.Take(AreaFileLimits.MaxProblemsListed)]);

        static string? Named(string? property) => string.IsNullOrWhiteSpace(property) ? null : property.Trim();
    }
}

public sealed class ActivateAreaVersionHandler(IApplicationDbContext db, ITenantProvider tenant, IUserLookupService users, IAgencyWallClock clock)
    : IRequestHandler<ActivateAreaVersionCommand, AreaVersionDto>
{
    public async Task<AreaVersionDto> Handle(ActivateAreaVersionCommand request, CancellationToken cancellationToken)
    {
        var agencyId = AreaStore.RequireAgency(tenant);
        var layer = await AreaStore.LayerAsync(db, agencyId, request.LayerId, cancellationToken);
        var versions = await AreaStore.Versions(db, agencyId, layer.Id).ToListAsync(cancellationToken);
        var version = versions.FirstOrDefault(v => v.Id == request.VersionId) ?? throw AreaStore.VersionNotFound();

        version.Activate(layer, versions, request.ReplacesVersionId, tenant.GetUserId(), clock.UtcNow);
        var toRederive = await ReportAreaReader.CountVisibleAsync(db, OnOtherBoundaries(version, versions), cancellationToken);
        // Which version is in force is decided among all of the layer's, so two activations at one moment cannot both be saved.
        db.TouchConcurrencyToken(layer);
        await AreaStore.SaveAsync(db, cancellationToken);
        var shown = await AreaStore.ToDtosAsync(db, users, agencyId, versions, DateOnly.FromDateTime(clock.Now), cancellationToken);
        return shown.First(v => v.Id == version.Id) with { ReportsToRederive = toRederive };
    }

    /// <summary>The areas of the reports of the days the version applies to, which were given by another; before the first one's date, by the first.</summary>
    private IQueryable<ReportAreaStamp> OnOtherBoundaries(AreaLayerVersion version, IReadOnlyCollection<AreaLayerVersion> versions)
    {
        var from = AreaLayerVersion.ForReportOn(versions, DateOnly.MinValue) == version ? DateOnly.MinValue : version.EffectiveOn;
        var through = version.InForceThrough(versions) ?? DateOnly.MaxValue;
        return db.ReportAreaStamps.Where(s =>
            s.LayerId == version.LayerId && s.VersionId != version.Id && s.EventDate >= from && s.EventDate <= through);
    }
}

public sealed class DeleteAreaVersionHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<DeleteAreaVersionCommand>
{
    public async Task Handle(DeleteAreaVersionCommand request, CancellationToken cancellationToken)
    {
        var agencyId = AreaStore.RequireAgency(tenant);
        var layer = await AreaStore.LayerAsync(db, agencyId, request.LayerId, cancellationToken);
        var version = await AreaStore.Versions(db, agencyId, layer.Id).FirstOrDefaultAsync(v => v.Id == request.VersionId, cancellationToken)
            ?? throw AreaStore.VersionNotFound();
        version.MarkDeleted(layer);
        db.AreaLayerVersions.Remove(version);
        await AreaStore.SaveAsync(db, cancellationToken);
    }
}
