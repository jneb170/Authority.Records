using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Region;

/// <summary>What the region's requests share about which settings they take and which values.</summary>
internal static class RegionSettingWrites
{
    /// <summary>The signed-in user's region. The permission is held in one alone, so there always is one.</summary>
    public static Guid RegionOf(ITenantProvider tenant) =>
        tenant.GetJurisdictionId() is var id && id != Guid.Empty
            ? id
            : throw new UnauthorizedAccessException("A region's settings need a region.");

    /// <summary>The setting is one a region may be given a value of (D4).</summary>
    public static IRuleBuilderOptions<T, string> IsTheRegions<T>(this IRuleBuilder<T, string> rule) =>
        rule
            .Must(key => SettingsCatalog.Find(key) is { } definition && SettingLayerRules.HeldByRegion(definition))
            .WithMessage((_, key) =>
                SettingsCatalog.Find(key) is not { } definition ? $"{key} is not a setting."
                : SettingLayerRules.NotOpenYet.ContainsKey(definition.Key) ? SettingWrites.NotTheAgencysRefusal(definition.Key)
                : SettingLayerRules.HeldByAgency(definition) ? $"{definition.Title} is each agency's own to set, not its region's."
                : $"{definition.Title} is each person's own choice, not the region's.");

    /// <summary>
    /// The value keeps to the setting's own rules. An agency's state is not asked here: a region may hold agencies of two, so
    /// a value is judged for each where it is used (D9).
    /// </summary>
    public static void IsAllowed<T>(this IRuleBuilder<T, string?> rule, Func<T, string> key) =>
        rule.Custom((value, context) =>
        {
            if (value is null || SettingsCatalog.Find(key(context.InstanceToValidate)) is not { } definition)
                return;
            if (definition.Canonical(value).Length > ConfigurationKeys.MaxValueLength)
                context.AddFailure($"A setting's value can be at most {ConfigurationKeys.MaxValueLength} characters.");
            else if (definition.Validate(value) is { } refusal)
                context.AddFailure(refusal);
        });

    /// <summary>A lock needs a layer below it that could hold a value.</summary>
    public static IRuleBuilderOptions<T, bool?> MayBeLocked<T>(this IRuleBuilder<T, bool?> rule, Func<T, string> key) =>
        rule
            .Must((request, locked) => locked != true || SettingsCatalog.Find(key(request)) is not { } definition || SettingLayerRules.RegionMayLock(definition))
            .WithMessage("This setting is the region's alone, so there is nothing to lock: every agency already uses it.");
}
