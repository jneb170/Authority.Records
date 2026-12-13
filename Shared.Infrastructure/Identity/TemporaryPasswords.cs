using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// The passwords the application generates when an administrator creates an account or resets its password (roadmap 1.5,
/// D14; CJIS IA-5 e): shown once to the administrator, handed over in person, valid for <see cref="Lifetime"/>, and replaced
/// by the user at the first sign-in (<c>/account/set-password</c>). Nobody chooses them, so no administrator ever knows an
/// account's working password. 1.5 PR 9's first administrator uses them too.
/// </summary>
public static class TemporaryPasswords
{
    /// <summary>How long a temporary password works (D14).</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    /// <summary>
    /// Lower-case letters and digits without the ones read as each other (i, l, o, 0, 1): 31 symbols, about 4.95 bits each,
    /// typed from a note without a shift key.
    /// </summary>
    private const string Alphabet = "abcdefghjkmnpqrstuvwxyz23456789";

    private const int GroupLength = 4;

    /// <summary>Five groups of four, 24 characters with the hyphens: about 99 random bits.</summary>
    private const int MinimumGroups = 5;

    /// <summary>
    /// Draws that the rules might refuse before one is kept: a group can spell a context word of four letters (a first name
    /// such as "anna"), about once in two hundred thousand draws.
    /// </summary>
    private const int MaxDraws = 20;

    /// <summary>
    /// A random password every <see cref="IPasswordValidator{TUser}"/> of <paramref name="users"/> accepts for
    /// <paramref name="user"/>, at least as long as the minimum of the account's primary agency
    /// (<see cref="IAccountRules"/>): groups of four characters joined by hyphens ("abcd-efgh-…").
    /// </summary>
    /// <exception cref="InvalidOperationException">No draw was accepted (the rules refuse every password of this form).</exception>
    public static async Task<string> GenerateAsync(
        UserManager<ApplicationUser> users, IAccountRules rules, ApplicationUser user, CancellationToken cancellationToken = default)
    {
        var minimum = await rules.PasswordMinimumLengthAsync(user.AgencyId, cancellationToken);
        for (var draw = 1; draw <= MaxDraws; draw++)
        {
            var candidate = Draw(minimum);
            if (await AcceptedAsync(users, user, candidate))
                return candidate;
        }
        throw new InvalidOperationException("No temporary password the password rules accept could be generated.");
    }

    /// <summary>Marks <paramref name="user"/>'s password, about to be set, as temporary from <paramref name="nowUtc"/> (D14).</summary>
    public static void Mark(ApplicationUser user, DateTime nowUtc)
    {
        user.PasswordChangeRequired = PasswordChangeReasons.Temporary;
        user.TemporaryPasswordExpiresUtc = nowUtc + Lifetime;
    }

    /// <summary>True when <paramref name="user"/>'s password is a temporary one whose time has passed: it no longer signs in.</summary>
    public static bool HasExpired(ApplicationUser user, DateTime nowUtc) =>
        user.PasswordChangeRequired == PasswordChangeReasons.Temporary
        && user.TemporaryPasswordExpiresUtc is { } until
        && nowUtc >= until;

    /// <summary>A password of at least <paramref name="minimumLength"/> characters, groups of four joined by hyphens.</summary>
    internal static string Draw(int minimumLength)
    {
        // n groups make 5n - 1 characters.
        var groups = Math.Max(MinimumGroups, (minimumLength + GroupLength + 1) / (GroupLength + 1));
        var text = new StringBuilder(groups * (GroupLength + 1));
        for (var group = 0; group < groups; group++)
        {
            if (group > 0)
                text.Append('-');
            for (var i = 0; i < GroupLength; i++)
                text.Append(Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]);
        }
        return text.ToString();
    }

    private static async Task<bool> AcceptedAsync(UserManager<ApplicationUser> users, ApplicationUser user, string candidate)
    {
        foreach (var validator in users.PasswordValidators)
        {
            if (!(await validator.ValidateAsync(users, user, candidate)).Succeeded)
                return false;
        }
        return true;
    }
}
