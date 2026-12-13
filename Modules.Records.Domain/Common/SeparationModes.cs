namespace Modules.Records.Domain.Common;

/// <summary>
/// What an agency does about a conflict of duties (roadmap 1.3 PR 7c, D27): a role or a user holding both sides of a
/// separation rule, the <c>user-admin-restricted</c> rule (<see cref="ConfigurationKeys.UserAdminRestrictedMode"/>) or a
/// pair of permissions the agency added.
/// </summary>
public static class SeparationModes
{
    /// <summary>The rule does nothing: no conflict is listed and no warning row is written.</summary>
    public const string Off = "Off";

    /// <summary>
    /// The roles and users in conflict are listed, and a grant of restricted access the administrator does not hold is
    /// recorded first as a warning row (D27's default).
    /// </summary>
    public const string Warn = "Warn";

    /// <summary>A role or user save that would add to a conflict is refused, and so is a grant the warning row would record.</summary>
    public const string Enforce = "Enforce";

    public const string Default = Warn;

    public static readonly IReadOnlyList<string> All = [Off, Warn, Enforce];

    /// <summary>The configured mode, or the default when unset or unknown.</summary>
    public static string FromConfigValue(string? value)
    {
        var trimmed = value?.Trim();
        return trimmed is not null && All.Contains(trimmed) ? trimmed : Default;
    }
}
