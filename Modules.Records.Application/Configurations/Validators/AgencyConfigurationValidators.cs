using FluentValidation;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Validators;

/// <summary>
/// Settings whose value is required for correct behavior. Deleting one silently fell back to a
/// default (for TimeZoneId, America/Chicago), which moves every incident time shown and printed
/// (issue #125); deleting AgencyState would quietly switch an agency in another state to Texas
/// forms and statutes. They can be changed but not deleted or reset.
/// </summary>
public static class RequiredConfigurationKeys
{
    /// <summary>The catalog's required settings (<see cref="SettingDefinition.Required"/>).</summary>
    public static IReadOnlySet<string> All => SettingsCatalog.RequiredKeys;
}

/// <summary>
/// Judges a value by its setting's declaration in <see cref="SettingsCatalog"/> (roadmap 1.26). A key the catalog
/// does not declare, or one the application writes itself, is refused. The rules that need the agency's state or
/// roles (<see cref="SettingDefinition.CheckForAgency"/>) are run by <see cref="SetAgencyConfigurationHandler"/>,
/// which can read them. Declare a new setting in the catalog rather than adding a rule here.
/// </summary>
public sealed class SetAgencyConfigurationCommandValidator : AbstractValidator<SetAgencyConfigurationCommand>
{
    // As long as naming every role an agency can have by its name takes: 50 of its own and the defaults, 60 characters each.
    private const int MaxRoleNamesLength = 5000;

    public SetAgencyConfigurationCommandValidator()
    {
        RuleFor(x => x.Key).NotEmpty().WithMessage("Key is required.");
        RuleFor(x => x.Value).NotNull().WithMessage("Value is required.");

        RuleFor(x => x.Key)
            .Must(key => SettingsCatalog.Find(key) is not null)
            .When(x => !string.IsNullOrEmpty(x.Key))
            .WithMessage(x => $"{x.Key} is not a setting.");

        RuleFor(x => x.Key)
            .Must(key => SettingsCatalog.Find(key)?.Scope != SettingScope.System)
            .When(x => !string.IsNullOrEmpty(x.Key))
            .WithMessage(x => SettingWrites.SystemSettingRefusal(x.Key));

        // The audit log's settings are changed only through SetAuditSettingsCommand, under audit.manage (roadmap 1.4, D20).
        RuleFor(x => x.Key)
            .Must(key => SettingsCatalog.Find(key)?.Scope != SettingScope.Audit)
            .When(x => !string.IsNullOrEmpty(x.Key))
            .WithMessage(x => SettingWrites.AuditSettingRefusal(x.Key));

        // A setting the agency may not hold a value of (roadmap 3.11, D4): its region's.
        RuleFor(x => x.Key)
            .Must(key => !SettingWrites.IsNotTheAgencys(key))
            .WithMessage(x => SettingWrites.NotTheAgencysRefusal(x.Key));

        // The column holds 500 characters (AgencyConfigurationEntityConfiguration). SQLite does not
        // enforce it, PostgreSQL does, so refuse a longer value here for every key, measured as it is stored. A setting that names
        // roles is stored by their keys, which the names given for them may outgrow: the handler measures it, and this bounds it.
        RuleFor(x => x.Value)
            .Must((cmd, v) => v is null || SetAgencyConfigurationHandler.Canonical(cmd.Key ?? string.Empty, v).Length
                <= (SettingsCatalog.Find(cmd.Key)?.NamesRoles == true ? MaxRoleNamesLength : ConfigurationKeys.MaxValueLength))
            .WithMessage($"A setting's value can be at most {ConfigurationKeys.MaxValueLength} characters.");

        // Roadmap 3.11, D20: a lock needs a layer below it that could hold a value.
        RuleFor(x => x.Locked)
            .Must((cmd, locked) => locked != true || SettingsCatalog.Find(cmd.Key) is not { } definition || SettingLayerRules.AgencyMayLock(definition))
            .WithMessage(SettingWrites.NothingToLockRefusal);

        RuleFor(x => x.Value)
            .Custom((value, context) =>
            {
                var definition = SettingsCatalog.Find(context.InstanceToValidate.Key);
                if (definition is null || value is null)
                    return;
                if (definition.ValidateGiven(value) is { } error)
                    context.AddFailure(nameof(SetAgencyConfigurationCommand.Value), error);
            });
    }
}

public sealed class DeleteAgencyConfigurationCommandValidator : AbstractValidator<DeleteAgencyConfigurationCommand>
{
    public DeleteAgencyConfigurationCommandValidator()
    {
        RuleFor(x => x.Key)
            .Must(key => !RequiredConfigurationKeys.All.Contains(key))
            .WithMessage(x => $"{x.Key} is a required setting and can't be deleted. Change its value instead.");

        RuleFor(x => x.Key)
            .Must(key => SettingsCatalog.Find(key)?.Scope != SettingScope.System)
            .WithMessage(x => SettingWrites.SystemSettingRefusal(x.Key));

        RuleFor(x => x.Key)
            .Must(key => SettingsCatalog.Find(key)?.Scope != SettingScope.Audit)
            .WithMessage(x => SettingWrites.AuditSettingRefusal(x.Key));

        RuleFor(x => x.Key)
            .Must(key => !SettingWrites.IsNotTheAgencys(key))
            .WithMessage(x => SettingWrites.NotTheAgencysRefusal(x.Key));
    }
}

/// <summary>What the agency settings commands share about which settings they may write.</summary>
public static class SettingWrites
{
    /// <summary>
    /// Why an agency settings command (set, reset, delete) or an import does not write an audit setting
    /// (<see cref="SettingScope.Audit"/>): only <c>SetAuditSettingsCommand</c>, under <c>audit.manage</c>, does (roadmap 1.4, D20).
    /// </summary>
    public static string AuditSettingRefusal(string key) =>
        $"{key} is an audit setting: an audit manager changes it with the audit settings, not with the agency's settings.";

    /// <summary>
    /// Why an agency settings command (set, reset, delete) does not write a setting the application keeps
    /// (<see cref="SettingScope.System"/>): deleting one that holds a waiting change or a former state would undo what it is for.
    /// </summary>
    public static string SystemSettingRefusal(string key) => $"{key} is kept by the application and can't be changed by hand.";

    /// <summary>Whether the setting is one an agency may not hold a value of (<see cref="SettingLayerRules.HeldByAgency"/>).</summary>
    public static bool IsNotTheAgencys(string? key) =>
        SettingsCatalog.Find(key) is { } definition && !SettingLayerRules.HeldByAgency(definition);

    /// <summary>
    /// Why an agency settings command (set, reset, delete) or an import does not write a setting the agency may not hold
    /// (roadmap 3.11, D4): the whole region has one value of it, or each person has their own.
    /// </summary>
    public static string NotTheAgencysRefusal(string key) =>
        SettingLayerRules.NotOpenYet.TryGetValue(key, out var why)
            ? $"{SettingsCatalog.Find(key)?.Title ?? key} can't be changed yet: {why}."
            : SettingsCatalog.Find(key) is { } definition && !definition.Layers.HasFlag(SettingLayers.Region)
                ? $"{definition.Title} is each person's own choice, not the agency's."
                : $"{SettingsCatalog.Find(key)?.Title ?? key} is set for the whole region, not for one agency.";

    /// <summary>Why an agency can't lock a setting that no role or person of it may hold (roadmap 3.11, D20).</summary>
    public const string NothingToLockRefusal = "This setting is the same for everyone in the agency, so there is nothing to lock.";

    /// <summary>
    /// Why an agency's command does not store a value its region's lock would keep out of use (roadmap 3.11, D7 and D8).
    /// </summary>
    public static string LockRefusal(SettingDefinition definition, string? regionsValue) =>
        definition.LockMeans == RegionLock.Limit
            ? $"Your region limits \"{definition.Title}\" to {regionsValue}. Your agency may choose a stricter value ({(definition.StricterIs == Stricter.Lower ? "lower" : "higher")}), not a looser one."
            : $"Your region has set \"{definition.Title}\" to {regionsValue} and locked it, so your agency can't choose its own.";
}
