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
    /// The settings that take the region layer despite a mark of D5, each with why: the specification's "Region reach" table.
    /// </summary>
    public static IReadOnlyDictionary<string, string> RegionDespiteMarks { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ConfigurationKeys.SessionIdleLockMinutes] = SessionLimitReason,
        [ConfigurationKeys.SessionAbsoluteLimitHours] = SessionLimitReason,
        [ConfigurationKeys.PrivilegedReauthenticationMinutes] = SessionLimitReason,
    };

    private const string SessionLimitReason =
        "an agency changes it with admin.users, and a region can only tighten it (D8), so the region's permission is enough for the region's value";

    /// <summary>
    /// The experience settings allowed a permission other than <c>admin.config</c> and an agency check, each with why.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ExperienceExceptions { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ConfigurationKeys.RoleOrder] =
            "it ranks the agency's own roles, custom ones included, so it is changed where they are, with admin.roles, and checked against them (D21)",
    };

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
        ConfigurationKeys.InterfaceCallDays,
    };

    /// <summary>
    /// Settings that carry none of D5's marks but whose change is still a decision about access, or whose values are the
    /// agency's own, each with why. Each counts as a mark: it keeps the setting off the region unless
    /// <see cref="RegionDespiteMarks"/> names it with a reason.
    /// </summary>
    public static IReadOnlyDictionary<string, string> MarkedByName { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ConfigurationKeys.JuvenileRestrictionRoles] =
            "it decides which reports become restricted juvenile records (a decision about access), from the agency's own person-role picklist",
        [ConfigurationKeys.FieldContactJuvenileRestrictionRoles] =
            "it decides which field contacts become restricted juvenile records (a decision about access)",
    };

    /// <summary>The kinds an experience setting may be (D18): a closed set of values, never typed text.</summary>
    public static IReadOnlySet<SettingKind> ExperienceKinds { get; } =
        new HashSet<SettingKind> { SettingKind.Choice, SettingKind.ChoiceList, SettingKind.WholeNumber, SettingKind.KeyCombination };

    /// <summary>
    /// The settings nobody may set yet, at any layer, each with why. The citation close rule is to
    /// ask that an incident's linked citations are closed before it closes (<c>Documents/rulings/3.11.md</c>), but nothing in the
    /// application closes a citation, so on, it would stop every incident with one from closing.
    /// </summary>
    public static IReadOnlyDictionary<string, string> NotOpenYet { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ConfigurationKeys.MustCloseAllCitations] = "it asks for closed citations, and a citation can't be closed yet",
    };

    /// <summary>
    /// Whether an agency may hold a value of its own (D4). Where it may not, its settings page and export leave the setting
    /// out, its commands and imports refuse it, and a row stored under the key all the same is never read.
    /// </summary>
    public static bool HeldByAgency(SettingDefinition d) => d.Layers.HasFlag(SettingLayers.Agency) && !NotOpenYet.ContainsKey(d.Key);

    /// <summary>Whether a region may be given a value (D4): what its page lists and its commands accept.</summary>
    public static bool HeldByRegion(SettingDefinition d) => d.Layers.HasFlag(SettingLayers.Region) && !NotOpenYet.ContainsKey(d.Key);

    /// <summary>
    /// Whether an agency may give one of its roles a value (D20, D22): a row of <c>AgencyRoleSettings</c>, which
    /// <c>SetRoleSettingCommand</c> writes.
    /// </summary>
    public static bool HeldByRole(SettingDefinition d) => d.Layers.HasFlag(SettingLayers.Role) && !NotOpenYet.ContainsKey(d.Key);

    /// <summary>
    /// Whether a person's own value is a row of <c>UserSettings</c> (D25): what <c>/me/settings</c> lists and
    /// <c>SetMySettingsCommand</c> accepts.
    /// </summary>
    public static bool HeldByUser(SettingDefinition d) => d.Layers.HasFlag(SettingLayers.User);

    /// <summary>
    /// Whether a region may lock its value: only where a layer below may hold one. A setting of the region alone has nothing
    /// to lock.
    /// </summary>
    public static bool RegionMayLock(SettingDefinition d) => HeldByRegion(d) && HeldByAgency(d);

    /// <summary>
    /// Whether an agency may lock its value against its roles and its people (D20): only an experience setting that one of them
    /// may hold. A rule setting has nobody below the agency.
    /// </summary>
    public static bool AgencyMayLock(SettingDefinition d) => HeldByAgency(d) && (HeldByRole(d) || HeldByUser(d));

    /// <summary>Whether an agency may lock a role's value against the people who hold the role (D20, D22).</summary>
    public static bool RoleMayLock(SettingDefinition d) => HeldByRole(d) && HeldByUser(d);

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
        if (d.Loosening is not null)
            marks.Add("its loosening waits, and a change of the region's value would reach the agency at once");
        if (MarkedByName.TryGetValue(d.Key, out var why))
            marks.Add(why);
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
            // A region stores no value equal to the product's default (D36), so a default that differs by state would come back
            // in one of its agencies in place of the value the region chose.
            if (UsStates.All.Any(st => !string.Equals(d.Default(new StateProfile(st.Code)), d.Default(StateProfile.Unknown), StringComparison.Ordinal)))
                problems.Add($"{d.Key} takes the region layer, but its default differs by state: RegionSettingRows must keep a region's value equal to the product's default first (D36).");
        }

        if (d.Purpose == SettingPurpose.Experience)
        {
            if (HasLegalBasis(d))
                problems.Add($"{d.Key} is an experience setting with a legal basis: a setting the law bounds is a rule (D5).");
            if (d.StateMinimum is not null || d.StricterIs is not null)
                problems.Add($"{d.Key} is an experience setting with a state floor or a stricter direction (D5).");
            var named = ExperienceExceptions.TryGetValue(d.Key, out var why) && !string.IsNullOrWhiteSpace(why);
            if (d.Permission != Permissions.AdminConfig && !named)
                problems.Add($"{d.Key} is an experience setting changed with {d.Permission}: only a named one (the role order) may need a permission of its own (D5, D21).");
            if (d.CheckForAgency is not null && !named)
                problems.Add($"{d.Key} is an experience setting checked against the agency: only a named one (the role order, against the agency's roles) may be (D21).");
            // Stricter than D5, on purpose: a value a person picks for their own screens is never required, never names the
            // agency, is never the application's or the audit log's, and never needs a second permission to change.
            if (d.Required || d.IdentifiesAgency || d.Scope != SettingScope.Agency || d.AlsoNeedsToChange is not null)
                problems.Add($"{d.Key} is an experience setting that is required, identifies the agency, is not the agency's own, or needs a second permission to change.");
            if (d.OpenedBy.Keys.Any(v => d.AllowedValues.All(a => a.Code != v)))
                problems.Add($"{d.Key} says who can open a screen that is none of its values (D20).");
            if (!ExperienceKinds.Contains(d.Kind))
                problems.Add($"{d.Key} is an experience setting of kind {d.Kind}: its values must come from a closed set (D18).");
        }

        if (d.Purpose == SettingPurpose.Rule && d.OpenedBy.Count > 0)
            problems.Add($"{d.Key} is a rule setting whose value depends on what a person may open (D3, D20).");
        if (d.Ordered && d.Kind != SettingKind.ChoiceList)
            problems.Add($"{d.Key} declares an order but is not a list.");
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
