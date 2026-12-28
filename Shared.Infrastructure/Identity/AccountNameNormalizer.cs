using Microsoft.AspNetCore.Identity;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// The form accounts are looked up by: Identity's own (<see cref="UpperInvariantLookupNormalizer"/>), except that a name holding a
/// character no name can (one that is no Unicode text, or a NUL, which PostgreSQL does not store) is a name no account has, where
/// Identity's throws. Anybody can type one, and the sign-in it was typed in is then refused, counted and recorded like any other
/// (roadmap 1.5 PR 7a). <see cref="SignInThrottle"/> counts by the same form, so two spellings that find one account are one count.
/// </summary>
public sealed class AccountNameNormalizer : ILookupNormalizer
{
    /// <summary>A name no account can have: Identity allows none of its characters in one.</summary>
    private const string NobodysName = "\uFFFD";

    public string? NormalizeName(string? name) => Normalize(name);

    public string? NormalizeEmail(string? email) => Normalize(email);

    internal static string? Normalize(string? name)
    {
        if (name is null)
            return null;
        if (name.Contains('\0'))
            return NobodysName;
        try
        {
            return name.Normalize().ToUpperInvariant();
        }
        catch (ArgumentException)
        {
            return NobodysName;
        }
    }
}
