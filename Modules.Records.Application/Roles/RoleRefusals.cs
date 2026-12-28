namespace Modules.Records.Application.Roles;

/// <summary>
/// A change to a role or to the agency's structure that widens restricted access without saying so (roadmap 1.3R, R10): refused, naming each permission that
/// needs the confirmation, until the request carries <c>confirmRestrictedAccess</c>. A 422 <see cref="Code"/> over HTTP, with
/// <see cref="Permissions"/> and <see cref="Reasons"/>.
/// </summary>
/// <param name="permissions">What needs the confirmation.</param>
/// <param name="reasons">Of these, why each restricted-access permission is kept apart, in the agency's state.</param>
public sealed class ConfirmationRequiredException(IReadOnlyList<string> permissions, IReadOnlyDictionary<string, string>? reasons = null)
    : InvalidOperationException(
        $"This change gives restricted access, or access to a module limited to some units: {string.Join(", ", permissions)}. Confirm it to save the change.")
{
    /// <summary>The problem code of this refusal.</summary>
    public const string Code = "confirmation-required";

    /// <summary>What needs the confirmation: each permission widened that is restricted access or of a module limited to units.</summary>
    public IReadOnlyList<string> Permissions { get; } = permissions;

    /// <summary>
    /// What each restricted-access permission among <see cref="Permissions"/> opens and why it is kept apart, with the law the
    /// agency's state has on file (<c>RestrictedAccessTexts</c>), for the screen that asks. None for one that only a module's
    /// limit to units brings here.
    /// </summary>
    public IReadOnlyDictionary<string, string> Reasons { get; } = reasons ?? new Dictionary<string, string>();
}

/// <summary>
/// A change to a retired role (roadmap 1.3R, R5): it keeps its grants unchanged until reinstated. A 422 <see cref="Code"/>
/// over HTTP.
/// </summary>
public sealed class RoleRetiredException(string role)
    : InvalidOperationException($"The role {role} is retired. Reinstate it before changing it.")
{
    /// <summary>The problem code of this refusal.</summary>
    public const string Code = "role-retired";

    /// <summary>The retired role's key.</summary>
    public string Role { get; } = role;
}

/// <summary>
/// Retiring a role that is in use (roadmap 1.3R, R5): someone holds it, or a setting names it. A 422 <see cref="Code"/> over
/// HTTP, with <see cref="Holders"/> (their names, never an email, at most <see cref="HoldersNamed"/>, and how many there are
/// in all) or
/// <see cref="Settings"/> (the setting keys).
/// </summary>
public sealed class RoleInUseException : InvalidOperationException
{
    /// <summary>The problem code of this refusal.</summary>
    public const string Code = "role-in-use";

    /// <summary>The most holders a refusal names; <see cref="HolderCount"/> says how many there are.</summary>
    public const int HoldersNamed = 25;

    private RoleInUseException(string role, string message, IReadOnlyList<string> holders, int holderCount, IReadOnlyList<string> settings)
        : base(message)
    {
        Role = role;
        Holders = holders;
        HolderCount = holderCount;
        Settings = settings;
    }

    /// <summary>The role's key.</summary>
    public string Role { get; }

    /// <summary>Who holds the role, by name, in order, at most <see cref="HoldersNamed"/>; empty when a setting is the reason.</summary>
    public IReadOnlyList<string> Holders { get; }

    /// <summary>How many hold the role.</summary>
    public int HolderCount { get; }

    /// <summary>The settings that name the role, by key; empty when holders are the reason.</summary>
    public IReadOnlyList<string> Settings { get; }

    /// <summary>The refusal of retiring <paramref name="role"/> (named <paramref name="name"/>) while <paramref name="holders"/> hold it.</summary>
    public static RoleInUseException Held(string role, string name, IReadOnlyList<string> holders)
    {
        var named = holders.Take(HoldersNamed).ToList();
        var more = holders.Count > named.Count ? $" and {holders.Count - named.Count} more" : "";
        return new(role, $"The {name} role can't be retired while anyone holds it. It is held by {string.Join(", ", named)}{more}: "
            + "take it from them first.", named, holders.Count, []);
    }

    /// <summary>The refusal of retiring <paramref name="role"/> (named <paramref name="name"/>) while <paramref name="settings"/> name it.</summary>
    public static RoleInUseException NamedBySettings(string role, string name, IReadOnlyList<string> settings)
        => new(role, $"The {name} role can't be retired while a setting names it: {string.Join(", ", settings)}. Change the setting first.",
            [], 0, settings);
}
