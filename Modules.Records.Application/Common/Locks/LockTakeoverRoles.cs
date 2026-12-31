using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common.Locks;

/// <summary>
/// Reads and checks <see cref="ConfigurationKeys.LockTakeoverRoles"/>: the roles in an agency that may
/// take over a live record lock another user holds (issue #127). Which roles is the agency's choice;
/// the recommended default is <see cref="RoleNames.Supervisor"/> and <see cref="RoleNames.Admin"/>.
/// </summary>
/// <remarks>
/// The setting may name any active role of the agency, its own roles included (roadmap 1.3R, R16; <see cref="Roles.NamedRoles"/>),
/// by key. A takeover puts the record in modify mode, so a role that does not edit records in the agency is refused when the setting
/// is saved (<see cref="NotEditingRecords"/>), since each agency decides what its roles hold.
/// </remarks>
public static class LockTakeoverRoles
{
    /// <summary>The setting value that turns takeover off for every role.</summary>
    public const string None = "None";

    /// <summary>
    /// The roles among <paramref name="roles"/> that do not edit records in the agency, or do not see who holds a lock
    /// (<see cref="Permissions.RecordsRead"/>, which a takeover needs: <c>LockTakeover.EnsureMayTakeOver</c>).
    /// </summary>
    public static IReadOnlyList<string> NotEditingRecords(
        IEnumerable<string> roles, IAgencyRolePermissions agencyRoles, Guid agencyId)
        => roles.Where(r => agencyRoles.For(agencyId, r) is var held && !(held.Contains(Permissions.RecordsWrite) && held.Contains(Permissions.RecordsRead)))
            .ToList();

    /// <summary>Who may take over when the agency has not chosen: supervisors and administrators.</summary>
    public static readonly IReadOnlyList<string> Default = [RoleNames.Supervisor, RoleNames.Admin];

    /// <summary><see cref="Default"/> written as a setting value.</summary>
    public static string DefaultValue => string.Join(",", Default);

    /// <summary>
    /// Parses a setting value into role keys. Accepts <see cref="None"/> (an empty list) or keys separated by commas or semicolons: a
    /// default role's in any letter case, or a custom role's. Whether the agency has the role, and has not retired it, is
    /// <see cref="Roles.NamedRoles.Refusal"/>'s, asked when the setting is saved; a role given by name was put as its key before.
    /// </summary>
    public static bool TryParse(string? value, out IReadOnlyList<string> roles, out string? error)
    {
        roles = [];
        error = null;

        var trimmed = value?.Trim();
        if (string.Equals(trimmed, None, StringComparison.OrdinalIgnoreCase))
            return true;

        var parsed = new List<string>();
        foreach (var part in (trimmed ?? "").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Roles.NamedRoles.KeyOf(part) is not { } role)
            {
                error = $"\"{part}\" is not one of the agency's roles. Name one or more of the agency's roles, or {None}.";
                return false;
            }

            if (!parsed.Contains(role))
                parsed.Add(role);
        }

        if (parsed.Count == 0)
        {
            error = $"name one or more of the agency's roles, or {None}.";
            return false;
        }

        roles = parsed;
        return true;
    }

    /// <summary>The agency's roles, or <see cref="Default"/> when the setting is unset or invalid.</summary>
    public static async Task<IReadOnlyList<string>> ResolveAsync(
        IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        return Of(await AgencySettings.ReadAsync(db, agencyId, cancellationToken));
    }

    /// <summary>As <see cref="ResolveAsync"/>, from settings already read.</summary>
    internal static IReadOnlyList<string> Of(AgencySettings settings) =>
        TryParse(settings.Effective(ConfigurationKeys.LockTakeoverRoles), out var roles, out _) ? roles : Default;

    /// <summary>
    /// True when the current user holds one of the agency's takeover roles that the agency has not retired: a retired role
    /// confers nothing, whatever the setting names (roadmap 1.3R, R5, <see cref="Roles.AgencyRoleNames.NotRetiredAsync"/>).
    /// </summary>
    public static async Task<bool> IsPermittedAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Guid agencyId, CancellationToken cancellationToken)
    {
        var roles = await ResolveAsync(db, agencyId, cancellationToken);
        if (!roles.Any(currentUser.IsInRole))
            return false;
        return (await Roles.AgencyRoleNames.NotRetiredAsync(db, agencyId, roles, cancellationToken)).Any(currentUser.IsInRole);
    }
}
