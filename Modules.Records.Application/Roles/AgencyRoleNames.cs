using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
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

    /// <summary>How many default agency roles there are: the most entries a list naming each at most once can hold.</summary>
    public static int DefaultCount => DefaultKeys.Count;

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

    /// <summary>
    /// The most custom roles an agency may have, retired ones included (R18): fixed, a bound on the role cache, the screens
    /// and the configuration file, not an agency's choice.
    /// </summary>
    public const int MaxCustomRoles = 50;

    /// <summary>The shortest name a role may be given (R4).</summary>
    public const int MinNameLength = 2;

    private const string KeyAlphabet = "abcdefghijklmnopqrstuvwxyz0123456789";

    /// <summary>
    /// A new custom role key (R1): <c>custom-</c> and twelve lower-case letters and digits, drawn at random. The caller keeps
    /// drawing while the agency already used it, a deleted role included, so a key is never reused in the agency.
    /// </summary>
    public static string NewCustomKey()
        => CustomPrefix + RandomNumberGenerator.GetString(KeyAlphabet, 12);

    /// <summary>
    /// The key of a custom role a configuration file brings to <paramref name="agencyId"/> under <paramref name="name"/> (R17): a new
    /// one of the agency's, the same each time it is asked while <paramref name="taken"/> answers the same, so the preview shows the
    /// key the import then makes. <paramref name="taken"/> says which keys the agency has used, a deleted role's included (R1).
    /// </summary>
    public static string NewCustomKeyFor(Guid agencyId, string name, Func<string, bool> taken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{agencyId:N}\n{name.Trim().ToUpperInvariant()}\n{attempt}"));
            var key = CustomPrefix + string.Concat(hash.Take(12).Select(b => KeyAlphabet[b % KeyAlphabet.Length]));
            if (!taken(key))
                return key;
        }
    }

    /// <summary>What an agency that has <see cref="MaxCustomRoles"/> custom roles is told when it would make another (R18).</summary>
    internal static readonly string NoMoreRoles =
        $"An agency has at most {MaxCustomRoles} roles of its own, retired ones included. Reuse a retired role instead.";

    /// <summary>
    /// The names no role may be given but its own (R4), case ignored: every default role's key and its code display name, and
    /// <c>Super</c> and its name, whatever the agency renamed that default to, so a custom role can never pass for a default one
    /// in a screen or the log.
    /// </summary>
    public static IReadOnlyList<string> ReservedNames { get; } =
        RoleNames.Agency.SelectMany(k => new[] { k, RoleNames.DisplayName(k) })
            .Append(RoleNames.Super).Append(RoleNames.DisplayName(RoleNames.Super))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Why <paramref name="name"/> cannot be the name of the role <paramref name="key"/> (null for a role still to be made) in an
    /// agency whose roles are <paramref name="agencyRows"/>, or null when it can (R4): 2 to 60 characters once trimmed, no
    /// double quote, nor a mark that reads as one, nor a control or formatting character (<see cref="AgencyRole.UnsafeCharacter"/>);
    /// no two spaces in a row, no space but the ordinary one and no typographic quotation mark or apostrophe; never a default role's key
    /// or code name nor <c>Super</c> unless it is the role's own, never "None" nor what is shaped as a custom role's key, and unique among the agency's roles, retired ones included,
    /// case ignored. Compared in memory: an agency has at most <see cref="MaxCustomRoles"/> custom roles and the defaults.
    /// </summary>
    public static string? NameRefusal(string? name, string? key, IEnumerable<AgencyRole> agencyRows)
    {
        var trimmed = name?.Trim() ?? "";
        if (trimmed.Length < MinNameLength || trimmed.Length > AgencyRole.DisplayNameMaxLength)
            return $"A role's name is {MinNameLength} to {AgencyRole.DisplayNameMaxLength} characters.";
        if (AgencyRole.UnsafeCharacter(trimmed) is { } unsafeCharacter)
            return $"A role's name cannot hold {unsafeCharacter}.";
        // A name that looks like another (two spaces, a space other than the ordinary one, a typographic apostrophe or single
        // quotation mark beside the ordinary ') is refused; a double one is refused above, in a description too, as it could close
        // the quotes an audit row puts around the name. The log names every role by its key as well (R1).
        if (trimmed.Contains("  ", StringComparison.Ordinal))
            return "A role's name cannot hold two spaces in a row.";
        if (trimmed.Any(c => c != ' ' && char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.SpaceSeparator))
            return "A role's name cannot hold a space other than an ordinary one.";
        if (trimmed.Any(c => char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.InitialQuotePunctuation
                or System.Globalization.UnicodeCategory.FinalQuotePunctuation))
            return "A role's name cannot hold a typographic quotation mark or apostrophe. Use the ordinary apostrophe (').";

        var own = IsDefaultKey(key) ? new[] { key!, RoleNames.DisplayName(key!) } : [];
        if (ReservedNames.Any(r => Same(r, trimmed)) && !own.Any(o => Same(o, trimmed)))
            return $"\"{trimmed}\" is the name of one of the code's roles. Choose another name.";
        // A setting that lists roles reads these as no role and as a key (NamedRoles), never as this role's name.
        if (Same(NamedRoles.None, trimmed) || IsCustomKey(trimmed))
            return $"\"{trimmed}\" cannot be a role's name: a setting that lists roles reads it as {(IsCustomKey(trimmed) ? "a role's key" : "no role")}. Choose another name.";

        var taken = agencyRows
            .Where(r => Counts(r) && !string.Equals(r.RoleName, key, StringComparison.Ordinal))
            .FirstOrDefault(r => Same(NameShown(r.RoleName, r), trimmed));
        return taken is null
            ? null
            : $"Another role of the agency{(taken.IsRetired ? ", retired," : "")} is called \"{NameShown(taken.RoleName, taken)}\". Choose another name.";
    }

    /// <summary>
    /// Why <paramref name="description"/> cannot describe a role, or null when it can (R4): up to 400 characters, none unsafe
    /// (<see cref="AgencyRole.UnsafeCharacter"/>: no double quote nor a mark that reads as one, which could close the quotes the
    /// audit rows put around it). An apostrophe, typographic or not, is ordinary text.
    /// </summary>
    public static string? DescriptionRefusal(string? description)
    {
        var trimmed = description?.Trim() ?? "";
        if (trimmed.Length > AgencyRole.DescriptionMaxLength)
            return $"A role's description is at most {AgencyRole.DescriptionMaxLength} characters.";
        return AgencyRole.UnsafeCharacter(trimmed) is { } unsafeCharacter ? $"A role's description cannot hold {unsafeCharacter}." : null;
    }

    /// <summary>
    /// The roles among <paramref name="roles"/> that <paramref name="agencyId"/> has not retired (roadmap 1.3R, R5), in their
    /// order. A setting that names roles (<c>LockTakeoverRoles</c>, <c>PublicOutputPreparerRoles</c>) confers nothing through a
    /// retired one: retiring is refused while such a setting names the role, but a standing role can be given while it is
    /// retired, and the setting can name it again afterwards (a reset to its default names Supervisor or Command). Read from
    /// the agency's rows, as the setting is.
    /// </summary>
    public static async Task<IReadOnlyList<string>> NotRetiredAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyList<string> roles, CancellationToken cancellationToken)
    {
        if (roles.Count == 0)
            return roles;
        var retired = await db.AgencyRoles.AsNoTracking()
            .Where(r => r.AgencyId == agencyId && r.RetiredAtUtc != null)
            .Select(r => r.RoleName)
            .ToListAsync(cancellationToken);
        return retired.Count == 0 ? roles : roles.Where(r => !retired.Contains(r, StringComparer.Ordinal)).ToList();
    }

    // Case ignored as the culture-free upper and lower cases have it, so "ADMIN" and "admin" are the same name everywhere.
    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^custom-[a-z0-9]{12}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CustomKey();
}
