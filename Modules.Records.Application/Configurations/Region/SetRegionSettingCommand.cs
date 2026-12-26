using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Commands;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Hotkeys;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Region;

/// <summary>
/// Sets the region's value of a setting, and whether it is locked, for every agency of the jurisdiction (roadmap 3.11, D7, D8
/// and D15). Unlocked it is a default an agency may set its own over; locked, no agency's own is used, or, on a security
/// limit, no looser one. An agency's own value is never changed or removed by it.
/// </summary>
/// <param name="Locked">
/// Said each time, never assumed: a request that left it out would lift a lock nobody meant to lift.
/// </param>
[RequiresPermission(Permissions.JurisdictionSettings)]
[Audited(AuditKind.Admin)]
public sealed record SetRegionSettingCommand(string Key, string Value, bool? Locked) : IRequest, ISometimesPrivileged
{
    // Roadmap 1.5 PR 7b, D19: the region's value is in force in every agency of it that has no stricter one.
    bool ISometimesPrivileged.IsPrivileged => PrivilegedSettings.IsForRegion(Key);

    // Holding jurisdiction.settings, which the request itself needs, is all a region's value takes.
    string? ISometimesPrivileged.HandlerAlsoRequires => null;
}

public sealed class SetRegionSettingValidator : AbstractValidator<SetRegionSettingCommand>
{
    public SetRegionSettingValidator()
    {
        RuleFor(x => x.Key).NotEmpty().WithMessage("Key is required.").DependentRules(() => RuleFor(x => x.Key).IsTheRegions());
        RuleFor(x => x.Value).NotNull().WithMessage("Value is required. To take the region's value away, reset it.");
        RuleFor(x => x.Value).IsAllowed(x => x.Key);
        RuleFor(x => x.Locked).NotNull().WithMessage("Say whether the value is locked.");
        RuleFor(x => x.Locked).MayBeLocked(x => x.Key);
    }
}

public sealed class SetRegionSettingHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyDirectory directory, IAuditIdentifierTokenizer tokenizer)
    : IRequestHandler<SetRegionSettingCommand>
{
    public Task Handle(SetRegionSettingCommand request, CancellationToken cancellationToken)
    {
        var definition = SettingsCatalog.Get(request.Key);
        return RegionSettingChange.ApplyAsync(
            db, tenant, directory, tokenizer, definition, new RegionSetting(definition.Key, definition.Canonical(request.Value), request.Locked == true),
            cancellationToken);
    }
}

/// <summary>
/// Takes the region's value of a setting away, and its lock with it (roadmap 3.11): each agency is then back to its own value,
/// or its state's or the product's default.
/// </summary>
[RequiresPermission(Permissions.JurisdictionSettings)]
[Audited(AuditKind.Admin)]
public sealed record ResetRegionSettingCommand(string Key) : IRequest, ISometimesPrivileged
{
    // Roadmap 1.5 PR 7b, D19: the region's value is in force in every agency of it that has no stricter one.
    bool ISometimesPrivileged.IsPrivileged => PrivilegedSettings.IsForRegion(Key);

    // Holding jurisdiction.settings, which the request itself needs, is all a region's value takes.
    string? ISometimesPrivileged.HandlerAlsoRequires => null;
}

public sealed class ResetRegionSettingValidator : AbstractValidator<ResetRegionSettingCommand>
{
    public ResetRegionSettingValidator()
    {
        RuleFor(x => x.Key).NotEmpty().WithMessage("Key is required.").DependentRules(() => RuleFor(x => x.Key).IsTheRegions());
    }
}

public sealed class ResetRegionSettingHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyDirectory directory, IAuditIdentifierTokenizer tokenizer)
    : IRequestHandler<ResetRegionSettingCommand>
{
    public Task Handle(ResetRegionSettingCommand request, CancellationToken cancellationToken) =>
        RegionSettingChange.ApplyAsync(db, tenant, directory, tokenizer, SettingsCatalog.Get(request.Key), after: null, cancellationToken);
}

/// <summary>The one path a region's value changes by, with the change row every agency of the region can read (D16).</summary>
internal static class RegionSettingChange
{
    public const string EventType = "RegionSettingChanged";

    /// <param name="after">The value and lock wanted; null takes both away.</param>
    public static async Task ApplyAsync(
        IApplicationDbContext db, ITenantProvider tenant, IAgencyDirectory directory, IAuditIdentifierTokenizer tokenizer,
        SettingDefinition definition, RegionSetting? after, CancellationToken cancellationToken)
    {
        var jurisdictionId = RegionSettingWrites.RegionOf(tenant);
        var shortcut = definition.Kind == SettingKind.KeyCombination;
        var rows = await RegionSettingRows.LoadAsync(
            db, jurisdictionId, shortcut ? [.. AgencyShortcuts.All.Select(s => s.Setting.Key)] : [definition.Key], cancellationToken);
        if (shortcut)
            EnsureKeysFree(definition, after?.Value ?? definition.Default(StateProfile.Unknown)!, rows);

        var before = rows.Current(definition.Key);
        rows.Set(definition.Key, after?.Value, after?.Locked == true, tenant.GetUserId());
        var now = rows.Current(definition.Key);

        if (now != before)
        {
            var effect = (await RegionAgencies.LoadAsync(db, directory, jurisdictionId, cancellationToken)).Effect(definition, now);
            db.AuditLogReadModels.Add(ChangeRow(definition, before, now, effect, rows.IdOf(definition.Key), tenant, tokenizer));
        }

        await rows.SaveAsync(cancellationToken);
    }

    /// <summary>Two of the region's own shortcuts may not be the same keys: every agency that chose none would have both.</summary>
    private static void EnsureKeysFree(SettingDefinition definition, string keys, RegionSettingRows rows)
    {
        if (AgencyShortcuts.Shared(definition.Key, keys, key => rows.Current(key)?.Value ?? SettingsCatalog.Get(key).Default(StateProfile.Unknown)!) is { } shared)
            throw new ValidationException([new ValidationFailure(nameof(SetRegionSettingCommand.Value), shared)]);
    }

    private static ReadModels.AuditLogReadModel ChangeRow(
        SettingDefinition definition, RegionSetting? before, RegionSetting? now, RegionSettingEffectDto effect, Guid rowId,
        ITenantProvider tenant, IAuditIdentifierTokenizer tokenizer)
    {
        string? Kept(RegionSetting? setting) => setting is null ? null : JurisdictionSettingChangeRows.Kept(setting.Value, tokenizer);
        var from = Kept(before);
        var to = Kept(now);
        var (wasLocked, isLocked) = (before?.Locked == true, now?.Locked == true);

        var what = string.Equals(before?.Value, now?.Value, StringComparison.Ordinal)
            ? $"{(isLocked ? "locked" : "unlocked")} at {to}"
            : $"changed from {from ?? "the default"} to {to ?? "the default"}"
              + (wasLocked == isLocked ? isLocked ? ", still locked" : "" : isLocked ? ", and locked" : ", and unlocked");
        var agencies = Counted(effect.OwnValueStops.Count, "is no longer used") + Counted(effect.OwnValueResumes.Count, "is used again");

        return JurisdictionSettingChangeRows.Create(
            tenant.GetJurisdictionId(), rowId, tenant,
            eventType: EventType,
            // How the product looks is a preference; anything else changes a rule or a limit in every agency.
            severity: definition.Purpose == SettingPurpose.Experience ? "Information" : "Warning",
            message: $"Region setting \"{definition.Title}\" {what}.{agencies}",
            payload: new
            {
                definition.Key,
                From = from,
                To = to,
                WasLocked = wasLocked,
                Locked = isLocked,
                AgenciesOwnValueStopped = effect.OwnValueStops.Count,
                AgenciesOwnValueResumed = effect.OwnValueResumes.Count,
            });
    }

    /// <summary>How many agencies, never which: every agency of the region reads the row.</summary>
    private static string Counted(int agencies, string what) => agencies switch
    {
        0 => "",
        1 => $" One agency's own value {what}.",
        _ => $" {agencies} agencies' own value {what}.",
    };
}
