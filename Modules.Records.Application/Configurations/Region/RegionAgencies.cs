using System.Text.Json.Serialization;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Hotkeys;

namespace Modules.Records.Application.Configurations.Region;

/// <summary>Whose value of a setting an agency uses, as its region sees it. A string in the API.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RegionValueUse>))]
public enum RegionValueUse
{
    /// <summary>It has none of its own: its region's, or the default where the region has none it may use.</summary>
    Inherited,

    /// <summary>Its own.</summary>
    Own,

    /// <summary>It has one of its own, which the region's lock keeps out of use (D7).</summary>
    OwnLockedOut,
}

/// <summary>
/// One agency beside a region's setting: which value it uses, never what its own is (roadmap 3.11, "Permissions, visibility
/// and audit").
/// </summary>
/// <param name="RegionValueRefused">
/// The region has a value the agency may not use: its state's floor refuses it, or it is looser than the agency's default (D8, D9).
/// </param>
public sealed record RegionAgencyDto(Guid AgencyId, string Name, RegionValueUse Use, bool RegionValueRefused);

/// <summary>
/// The region's active agencies and what a value of the region's does to each (roadmap 3.11, D7, D9 and D16): for the
/// region's page, for the list shown before a lock is placed or lifted, and for the counts its change row keeps.
/// </summary>
internal sealed class RegionAgencies
{
    private readonly IReadOnlyList<(AgencyListing Agency, AgencySettings Settings)> _agencies;

    private RegionAgencies(IReadOnlyList<(AgencyListing, AgencySettings)> agencies) => _agencies = agencies;

    /// <summary>Every setting a region may be given a value of, in the catalog's order.</summary>
    public static IReadOnlyList<SettingDefinition> Settings { get; } = [.. SettingsCatalog.All.Where(SettingLayerRules.HeldByRegion)];

    /// <summary>The agencies of the jurisdiction, which is the signed-in user's: the jurisdiction filter stays on.</summary>
    public static async Task<RegionAgencies> LoadAsync(
        IApplicationDbContext db, IAgencyDirectory directory, Guid jurisdictionId, CancellationToken cancellationToken)
    {
        var agencies = await directory.ListActiveAsync(jurisdictionId, cancellationToken);
        var settings = await AgencySettings.ReadAgenciesAsync(
            db, agencies.Select(a => a.Id), [.. Settings.Select(d => d.Key)], anyJurisdiction: false, cancellationToken);
        return new RegionAgencies([.. agencies.Select(a => (a, settings.For(jurisdictionId, a.Id)))]);
    }

    /// <summary>Each agency beside the region's stored value.</summary>
    public IReadOnlyList<RegionAgencyDto> Beside(SettingDefinition definition, RegionSetting? region) =>
    [
        .. _agencies.Select(a => new RegionAgencyDto(
            a.Agency.Id, a.Agency.Name, Use(definition, a.Settings), region is not null && !Counts(definition, a.Settings, region))),
    ];

    /// <summary>What the region's value becoming <paramref name="after"/> (null: none) does to each agency.</summary>
    public RegionSettingEffectDto Effect(SettingDefinition definition, RegionSetting? after)
    {
        var changes = _agencies.Select(a =>
        {
            var changed = a.Settings.WithRegion(definition.Key, after);
            return (a.Agency.Name, Before: Use(definition, a.Settings), After: Use(definition, changed), Settings: changed);
        }).ToList();
        return new RegionSettingEffectDto(
            OwnValueStops: [.. changes.Where(c => c.Before == RegionValueUse.Own && c.After != RegionValueUse.Own).Select(c => c.Name)],
            OwnValueResumes: [.. changes.Where(c => c.Before != RegionValueUse.Own && c.After == RegionValueUse.Own).Select(c => c.Name)],
            RegionValueRefused: [.. changes.Where(c => after is not null && !Counts(definition, c.Settings, after)).Select(c => c.Name)],
            KeysAlreadyUsed: [.. changes.Where(c => SharesKeys(definition, c.Settings)).Select(c => c.Name)]);
    }

    private static RegionValueUse Use(SettingDefinition definition, AgencySettings settings)
    {
        if (settings.Row(definition) is null)
            return RegionValueUse.Inherited;
        var source = Experience(definition) ? MySettings.Over(settings).InUse(definition).Source : settings.InUse(definition).Source;
        // A stored value that is out of use for another reason (the rules now refuse it) is no value the lock keeps out.
        return source == SettingSource.Agency ? RegionValueUse.Own
            : settings.Region(definition) is { Locked: true } ? RegionValueUse.OwnLockedOut
            : RegionValueUse.Inherited;
    }

    /// <summary>A shortcut is used as the region stored it, rules or no rules (PR 4a); every other value has to count (D8, D9).</summary>
    private static bool Counts(SettingDefinition definition, AgencySettings settings, RegionSetting region) =>
        Experience(definition) || settings.RegionCounts(definition, region.Value);

    /// <summary>Whether two of the agency's shortcuts would then be the same keys, one of them this setting's.</summary>
    private static bool SharesKeys(SettingDefinition definition, AgencySettings settings)
    {
        if (definition.Kind != SettingKind.KeyCombination)
            return false;
        var mine = MySettings.Over(settings);
        return AgencyShortcuts.Shared(definition.Key, mine.Effective(definition.Key)!, key => mine.Effective(key)!) is not null;
    }

    private static bool Experience(SettingDefinition definition) => definition.Purpose == SettingPurpose.Experience;
}

/// <summary>
/// What a change of the region's value would do, agency by agency (roadmap 3.11, D7): shown before a lock is placed or lifted.
/// Names only, never an agency's own value.
/// </summary>
/// <param name="OwnValueStops">Agencies whose own value stops being used. It is kept, and returns when the lock is lifted.</param>
/// <param name="OwnValueResumes">Agencies whose own value, kept out of use until now, is used again.</param>
/// <param name="RegionValueRefused">Agencies the region's value would not reach: their state, or their default, is stricter.</param>
/// <param name="KeysAlreadyUsed">For a shortcut: agencies where another action already has these keys, so one of the two would not work.</param>
public sealed record RegionSettingEffectDto(
    IReadOnlyList<string> OwnValueStops,
    IReadOnlyList<string> OwnValueResumes,
    IReadOnlyList<string> RegionValueRefused,
    IReadOnlyList<string> KeysAlreadyUsed);
