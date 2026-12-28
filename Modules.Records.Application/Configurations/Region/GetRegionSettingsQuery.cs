using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Commands;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Region;

/// <summary>
/// The settings a region may hold, each with the region's value, its lock and which of the region's agencies uses it (roadmap
/// 3.11, D9 and D15). It names agencies and holds nothing of their records, nor what their own values are.
/// </summary>
[RequiresPermission(Permissions.JurisdictionSettings)]
[Audited(AuditKind.Reference)]
public sealed record GetRegionSettingsQuery : IRequest<IReadOnlyList<RegionSettingDto>>;

/// <param name="Value">The region's value; null when it has none, and each agency has its own, its state's or the product's.</param>
/// <param name="CanLock">False for a setting of the region alone: there is no agency's value to stop.</param>
/// <param name="LockMeans">What a lock on it would do: fix the value, or limit agencies to it or a stricter one.</param>
/// <param name="Stricter">For a limit: which way is stricter; null otherwise.</param>
/// <param name="Problem">
/// Why the setting's rules would refuse the stored value now, or null: a shortcut from before they had any is still used.
/// </param>
public sealed record RegionSettingDto(
    string Key,
    string Area,
    string Title,
    string Description,
    SettingKind Kind,
    int? Minimum,
    int? Maximum,
    IReadOnlyList<SettingChoice> AllowedValues,
    string? LegalBasis,
    string? DefaultValue,
    string? Value,
    bool Locked,
    bool CanLock,
    RegionLock LockMeans,
    Stricter? Stricter,
    string? Problem,
    IReadOnlyList<RegionAgencyDto> Agencies);

public sealed class GetRegionSettingsHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyDirectory directory)
    : IRequestHandler<GetRegionSettingsQuery, IReadOnlyList<RegionSettingDto>>
{
    public async Task<IReadOnlyList<RegionSettingDto>> Handle(GetRegionSettingsQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = RegionSettingWrites.RegionOf(tenant);
        var rows = await RegionSettingRows.LoadAsync(db, jurisdictionId, [.. RegionAgencies.Settings.Select(d => d.Key)], cancellationToken);
        var agencies = await RegionAgencies.LoadAsync(db, directory, jurisdictionId, cancellationToken);
        return
        [
            .. RegionAgencies.Settings.Select(d =>
            {
                var region = rows.Current(d.Key);
                return new RegionSettingDto(
                    d.Key, d.Area, d.Title, d.Description, d.Kind, d.Minimum, d.Maximum, d.AllowedValues, d.LegalBasis(StateProfile.Unknown),
                    d.Default(StateProfile.Unknown), region?.Value, region?.Locked == true, SettingLayerRules.RegionMayLock(d), d.LockMeans,
                    d.StricterIs, region is null ? null : d.Validate(region.Value), agencies.Beside(d, region));
            }),
        ];
    }
}

/// <summary>
/// What setting a region's value, locking it, or taking it away (no value) would do to each agency, changing nothing (roadmap
/// 3.11, D7): asked before a lock is placed or lifted, so the person sees whose own value stops or resumes.
/// </summary>
[RequiresPermission(Permissions.JurisdictionSettings)]
[Audited(AuditKind.Reference)]
public sealed record PreviewRegionSettingQuery(string Key, string? Value, bool? Locked) : IRequest<RegionSettingEffectDto>;

public sealed class PreviewRegionSettingValidator : AbstractValidator<PreviewRegionSettingQuery>
{
    public PreviewRegionSettingValidator()
    {
        RuleFor(x => x.Key).NotEmpty().WithMessage("Key is required.").DependentRules(() => RuleFor(x => x.Key).IsTheRegions());
        RuleFor(x => x.Value).IsAllowed(x => x.Key);
        RuleFor(x => x.Locked).MayBeLocked(x => x.Key);
        RuleFor(x => x.Locked).NotNull().When(x => x.Value is not null).WithMessage("Say whether the value would be locked.");
        RuleFor(x => x.Locked).NotEqual(true).When(x => x.Value is null).WithMessage("Name the value to lock.");
    }
}

public sealed class PreviewRegionSettingHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyDirectory directory)
    : IRequestHandler<PreviewRegionSettingQuery, RegionSettingEffectDto>
{
    public async Task<RegionSettingEffectDto> Handle(PreviewRegionSettingQuery request, CancellationToken cancellationToken)
    {
        var definition = SettingsCatalog.Get(request.Key);
        var after = request.Value is null ? null : new RegionSetting(definition.Key, definition.Canonical(request.Value), request.Locked == true);
        return (await RegionAgencies.LoadAsync(db, directory, RegionSettingWrites.RegionOf(tenant), cancellationToken)).Effect(definition, after);
    }
}
