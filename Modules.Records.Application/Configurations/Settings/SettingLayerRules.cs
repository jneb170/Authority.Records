using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Settings;

/// <summary>
/// What a setting may declare about its layers (roadmap 3.11, D3, D4, D5, D8 and D18), held for every setting of
/// <see cref="SettingsCatalog"/> by <c>SettingLayerRulesTests</c>. A setting that breaks one fails the build's tests, so a
/// value that belongs to one agency, or whose change is a decision about access, never reaches a region by a slip.
/// </summary>
public static class SettingLayerRules
{
    /// <summary>
    /// The settings that take the region layer despite a mark of D5, each with why: the specification's "Region reach"
    /// table. Empty until the region's commands exist (PR 5), which names the two session limits (a region can only tighten
    /// them, D8, so the region's permission is enough for its value).
    /// </summary>
    public static IReadOnlyDictionary<string, string> RegionDespiteMarks { get; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// The experience settings changed with a permission other than <c>admin.config</c>, each with why. Empty until the role
    /// order (D21, PR 10), changed with <c>admin.roles</c>.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ExperienceWithOwnPermission { get; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// The settings whose <see cref="SettingDefinition.CheckForAgency"/> reads the agency's state and nothing else of it, so
    /// a region's value can be judged for each agency by its state (D9). Any other agency check reads the agency's roles or
    /// what it has sent, which is the agency's alone (D5). A test holds that each one listed gives the same answer for two
    /// agencies of one state whatever their roles and submissions.
    /// </summary>
    public static IReadOnlySet<string> AgencyChecksOfTheStateOnly { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        ConfigurationKeys.AdultCriminalAge,
        ConfigurationKeys.CitationMinimumDaysToAppearance,
        ConfigurationKeys.PseudonymOnScreens,
        ConfigurationKeys.ReleaseResponseDays,
        ConfigurationKeys.ReleaseObservedHolidayDays,
        ConfigurationKeys.ReleaseNonBusinessDays,
    };

    /// <summary>The kinds an experience setting may be (D18): a closed set of values, never typed text.</summary>
    public static IReadOnlySet<SettingKind> ExperienceKinds { get; } =
        new HashSet<SettingKind> { SettingKind.Choice, SettingKind.ChoiceList, SettingKind.WholeNumber };

    /// <summary>Why the setting may not take the region layer (D5), or nothing when it may.</summary>
    public static IReadOnlyList<string> RegionMarks(SettingDefinition d)
    {
        var marks = new List<string>();
        if (d.Required)
            marks.Add("it is required: the agency's own state or time zone");
        if (d.IdentifiesAgency)
            marks.Add("it identifies the agency");
        if (d.Scope != SettingScope.Agency)
            marks.Add($"it is the {(d.Scope == SettingScope.Audit ? "audit log's" : "application's")} own");
        if (d.AlsoNeedsToChange is not null)
            marks.Add("changing it can need a second permission");
        if (d.CheckForAgency is not null && !AgencyChecksOfTheStateOnly.Contains(d.Key))
            marks.Add("its rules read more of the agency than its state");
        if (d.Permission != Permissions.AdminConfig)
            marks.Add($"it is changed with {d.Permission}");
        return marks;
    }

    /// <summary>Every way the setting's declaration breaks the layer rules, or nothing.</summary>
    public static IReadOnlyList<string> Problems(SettingDefinition d)
    {
        var problems = new List<string>();
        if (d.Layers == SettingLayers.None)
            problems.Add($"{d.Key} declares no layer that may hold it (D4).");
        if (d.Purpose == SettingPurpose.Rule && (d.Layers & (SettingLayers.Role | SettingLayers.User)) != 0)
            problems.Add($"{d.Key} is a rule setting, which only the region and the agency may hold; a role or a user may hold an experience setting only (D3).");

        if (d.Layers.HasFlag(SettingLayers.Region))
        {
            if (RegionDespiteMarks.TryGetValue(d.Key, out var why))
            {
                if (string.IsNullOrWhiteSpace(why))
                    problems.Add($"{d.Key} is named to take the region layer with no reason (D5).");
            }
            else
            {
                problems.AddRange(RegionMarks(d).Select(m => $"{d.Key} takes the region layer, but {m} (D5)."));
            }
        }

        if (d.Purpose == SettingPurpose.Experience)
        {
            if (HasLegalBasis(d))
                problems.Add($"{d.Key} is an experience setting with a legal basis: a setting the law bounds is a rule (D5).");
            if (d.StateMinimum is not null || d.StricterIs is not null)
                problems.Add($"{d.Key} is an experience setting with a state floor or a stricter direction (D5).");
            if (d.Permission != Permissions.AdminConfig && !ExperienceWithOwnPermission.ContainsKey(d.Key))
                problems.Add($"{d.Key} is an experience setting changed with {d.Permission}: only the role order may need a permission of its own (D5, D21).");
            if (d.Required || d.IdentifiesAgency || d.Scope != SettingScope.Agency || d.AlsoNeedsToChange is not null || d.CheckForAgency is not null)
                problems.Add($"{d.Key} is an experience setting that is required, identifies the agency, is not the agency's own, or is checked against the agency (D3, D5).");
            if (!ExperienceKinds.Contains(d.Kind))
                problems.Add($"{d.Key} is an experience setting of kind {d.Kind}: its values must come from a closed set (D18).");
        }

        if (d.StricterIs is not null && d.Kind != SettingKind.WholeNumber)
            problems.Add($"{d.Key} declares a stricter direction but is not a whole number (D8).");
        if (d.NoLimit is not null && d.StricterIs is null)
            problems.Add($"{d.Key} declares a value meaning no limit but no stricter direction (D8).");
        if (d.StateMinimum is not null && d.StricterIs != Stricter.Higher)
            problems.Add($"{d.Key} has a state floor, so a higher value is stricter: it must declare StricterIs = Higher (D8).");
        if (d.Kind == SettingKind.WholeNumber && d.Purpose == SettingPurpose.Rule && d.StricterIs is null && (d.StateMinimum is not null || HasLegalBasis(d)))
            problems.Add($"{d.Key} is bounded by law or by the CJIS Security Policy and declares no stricter direction (D8).");

        return problems;
    }

    /// <summary>Whether the setting cites a law or the CJIS Security Policy for any state, or for an agency whose state is unknown.</summary>
    public static bool HasLegalBasis(SettingDefinition d) =>
        d.LegalBasis(StateProfile.Unknown) is not null
        || UsStates.All.Any(s => d.LegalBasis(new StateProfile(s.Code)) is not null);
}
