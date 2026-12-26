using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// The check of an authenticator app's code (RFC 6238: HMAC-SHA1, 30-second steps, six digits), in place of Identity's own
/// (roadmap 1.5 PR 5a, D12; CJIS IA-2(8), IA-5(1)(d)): a code is accepted once, for the current step and one either side, and
/// only for a step later than the last one the account used (<see cref="ApplicationUser.LastAuthenticatorStep"/>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Checking a code spends it.</b> <see cref="ValidateAsync"/> records the step it accepts, so it is called once for each
/// code a person enters, through <see cref="UserManager{TUser}.VerifyTwoFactorTokenAsync"/>: at the sign-in's second step, an
/// unlock or a re-authentication, and an authenticator's enrolment. Nothing else compares codes.
/// </para>
/// <para>
/// <b>Of requests with one code at once, one is accepted.</b> The step is stored by one conditional update, which the database
/// decides on the row: whoever updates no row is refused. The column is written nowhere else (EF Core leaves it out of every
/// save, <see cref="AuthDbContext"/>), so an account read before a code was used and saved after it cannot put the old step back.
/// The update also asks for the security stamp the account was read with, which a new key changes: a code checked against the
/// old key while the key is replaced, and its last step forgotten, is refused.
/// </para>
/// </remarks>
public sealed class RecordsAuthenticatorTokenProvider(
    AuthDbContext accounts,
    [FromKeyedServices(RecordsAuthenticatorTokenProvider.ClockKey)] TimeProvider clock,
    ILogger<RecordsAuthenticatorTokenProvider> logger) : AuthenticatorTokenProvider<ApplicationUser>
{
    /// <summary>
    /// The key of the clock codes are checked by: real time, as the person's phone keeps it, also on a Development host whose
    /// own clock a test moves (<c>TestClock</c>).
    /// </summary>
    public const string ClockKey = "authenticator";

    private const int StepSeconds = 30;
    private const int Digits = 6;

    /// <summary>Steps accepted either side of the current one: a phone's clock up to about half a minute off, and a slow typist.</summary>
    private const int Window = 1;

    private static readonly AsyncLocal<CodeCheck?> Watching = new();

    /// <summary>What the check of a code found, for the audit row of a refusal (<see cref="Watch"/>).</summary>
    internal sealed class CodeCheck : IDisposable
    {
        private readonly CodeCheck? _outer = Watching.Value;

        /// <summary>The code was right for a step in the window, but that step or a later one was used already.</summary>
        public bool AlreadyUsed { get; internal set; }

        /// <summary>
        /// The code, or the recovery code, was right and not used before: accepted, unless the account changed at that moment.
        /// </summary>
        public bool Right { get; internal set; }

        public void Dispose() => Watching.Value = _outer;
    }

    /// <summary>Watches the checks the caller is about to make on this flow, until disposed.</summary>
    internal static CodeCheck Watch()
    {
        var check = new CodeCheck();
        Watching.Value = check;
        return check;
    }

    /// <summary>A recovery code was right (<see cref="AuditingUserManager.RedeemTwoFactorRecoveryCodeAsync"/>).</summary>
    internal static void NoteRecoveryCodeRight()
    {
        if (Watching.Value is { } check)
            check.Right = true;
    }

    public override async Task<bool> ValidateAsync(string purpose, string token, UserManager<ApplicationUser> manager, ApplicationUser user)
    {
        if (token is not { Length: Digits } || !token.All(char.IsAsciiDigit)
            || await manager.GetAuthenticatorKeyAsync(user) is not { Length: > 0 } key)
            return false;

        if (Base32(key) is not { Length: > 0 } secret)
        {
            logger.LogError("User {UserId}'s authenticator key cannot be read, so every code is refused until an administrator resets it.", user.Id);
            return false;
        }

        // The latest step the code is right for: were it ever right for two of them, it would still be accepted once.
        var now = clock.GetUtcNow().ToUnixTimeSeconds() / StepSeconds;
        long? matched = null;
        for (var step = now - Window; step <= now + Window; step++)
        {
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Code(secret, step)), Encoding.ASCII.GetBytes(token)))
                matched = step;
        }
        if (matched is not { } accepted)
            return false;

        var stored = await accounts.Users
            .Where(u => u.Id == user.Id && u.SecurityStamp == user.SecurityStamp
                && (u.LastAuthenticatorStep == null || u.LastAuthenticatorStep < accepted))
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.LastAuthenticatorStep, (long?)accepted));
        var last = stored == 1 ? accepted : await LastStepAsync(accounts, user.Id);
        if (Watching.Value is { } check)
            (check.AlreadyUsed, check.Right) = (stored == 0 && last >= accepted, stored == 1 || last is null || last < accepted);

        // Refused by a step still to come: the server's clock was ahead when that code was accepted, and has been put right.
        if (last > now + Window)
        {
            logger.LogWarning("User {UserId}'s last authenticator code was accepted at a time this server's clock has not reached, " +
                "so their codes are refused until it does. A recovery code still works, and so does a new authenticator.", user.Id);
        }
        return stored == 1;
    }

    /// <summary>The step of the last code <paramref name="userId"/> used, as the database holds it; null when none was.</summary>
    internal static Task<long?> LastStepAsync(AuthDbContext accounts, string userId) =>
        accounts.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.LastAuthenticatorStep).SingleOrDefaultAsync();

    /// <summary>
    /// Forgets the last step used once the account has a new key, whose codes were never used: <paramref name="step"/> as it was
    /// before the key was replaced, so a code of the new key accepted meanwhile stays used.
    /// </summary>
    internal static Task ForgetStepAsync(AuthDbContext accounts, string userId, long step) =>
        accounts.Users
            .Where(u => u.Id == userId && u.LastAuthenticatorStep == step)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.LastAuthenticatorStep, (long?)null));

    /// <summary>The code of <paramref name="step"/> (RFC 6238, RFC 4226 5.3).</summary>
    private static string Code(byte[] secret, long step)
    {
        Span<byte> counter = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        Span<byte> hash = stackalloc byte[HMACSHA1.HashSizeInBytes];
        HMACSHA1.HashData(secret, counter, hash);
        var number = BinaryPrimitives.ReadInt32BigEndian(hash[(hash[^1] & 0x0F)..]) & 0x7FFFFFFF;
        return (number % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The key as Identity makes it (RFC 4648 base32, no padding); null when it is not that.</summary>
    private static byte[]? Base32(string key)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var text = key.TrimEnd('=').ToUpperInvariant();
        var bytes = new byte[text.Length * 5 / 8];
        int buffer = 0, bits = 0, length = 0;
        foreach (var character in text)
        {
            var value = alphabet.IndexOf(character);
            if (value < 0)
                return null;
            buffer = ((buffer << 5) | value) & 0xFFF;
            bits += 5;
            if (bits < 8)
                continue;
            bits -= 8;
            bytes[length++] = (byte)(buffer >> bits);
        }
        return bytes;
    }
}
