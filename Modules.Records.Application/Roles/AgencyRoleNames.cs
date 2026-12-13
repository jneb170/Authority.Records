using System.Text.RegularExpressions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Roles;

/// <summary>
/// The keys and names of an agency's roles (roadmap 1.3R, R1 and R4). A default role's key is its code name
/// (<see cref="RoleNames.Agency"/>); a custom role's is <c>custom-</c> and twelve lower-case letters and digits, so it can never
/// be a default key, a future one or <c>Super</c>, nor an Identity role.
/// </summary>
public static partial class AgencyRoleNames
{
    /// <summary>What every custom role's key starts with.</summary>
    public const string CustomPrefix = "custom-";

    private static readonly HashSet<string> DefaultKeys = new(RoleNames.Agency, StringComparer.Ordinal);

    /// <summary>True for one of the code's default agency roles (not <c>Super</c>), exact.</summary>
    public static bool IsDefaultKey(string? key) => key is not null && DefaultKeys.Contains(key);

    /// <summary>True for a key shaped as a custom role's (R1): <c>custom-</c> and twelve lower-case letters and digits.</summary>
    public static bool IsCustomKey(string? key) => key is not null && CustomKey().IsMatch(key);

    /// <summary>True for a key that may name one of an agency's roles: a default key, or a custom one.</summary>
    public static bool IsRoleKey(string? key) => IsDefaultKey(key) || IsCustomKey(key);

    /// <summary>
    /// True when <paramref name="row"/> is one of the agency's roles: a default role's, by its key, or a custom role's. Any other
    /// row (a key the code no longer knows, or a custom row with a key no custom role can have) holds nothing.
    /// </summary>
    public static bool Counts(AgencyRole row) => IsDefaultKey(row.RoleName) || (row.IsCustom && IsCustomKey(row.RoleName));

    /// <summary>What people read for a role: the agency's name for it, else the code's (R4).</summary>
    public static string NameShown(string key, AgencyRole? row) => RoleNames.DisplayName(key, row?.DisplayName);

    [GeneratedRegex(@"^custom-[a-z0-9]{12}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CustomKey();
}
