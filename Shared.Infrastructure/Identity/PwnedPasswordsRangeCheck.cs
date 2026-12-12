using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// The optional Pwned Passwords range check (roadmap 1.5 PR 6a, D13; CJIS IA-5(1)(a)(1)), on only when
/// <c>Authentication:PasswordRangeCheck</c> is <see cref="SignInSecurityOptions.PwnedPasswordsRangeCheckName"/>. It sends the
/// first five hex characters of the password's SHA-1 (k-anonymity: hundreds of breached hashes share them), asks for a padded
/// answer so its size does not tell which prefix was asked, and looks for the rest of the hash in it. It never sends the
/// password or its whole hash, follows no redirect and waits at most <see cref="Timeout"/>. When the API cannot be reached,
/// or answers anything but a success, it says so with <see langword="null"/> and logs a warning, and the bundled list
/// alone decides.
/// </summary>
public sealed class PwnedPasswordsRangeCheck(
    IHttpClientFactory clients, IOptionsMonitor<SignInSecurityOptions> options, ILogger<PwnedPasswordsRangeCheck> logger)
{
    /// <summary>The named <see cref="HttpClient"/>, registered with <see cref="Timeout"/> and no redirects.</summary>
    public const string ClientName = "PwnedPasswordsRangeCheck";

    /// <summary>The range API; the five-character prefix is appended.</summary>
    public static readonly Uri Endpoint = new("https://api.pwnedpasswords.com/range/");

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    /// <summary>A padded answer holds about a thousand lines of 40 bytes; anything far larger is not the API's.</summary>
    public const long MaxResponseBytes = 1024 * 1024;

    private static readonly System.Buffers.SearchValues<char> HexDigits =
        System.Buffers.SearchValues.Create("0123456789ABCDEFabcdef");

    private int _warnedUnknownSetting;

    /// <summary>Whether the host turned the check on. An unrecognised value leaves it off, with one warning.</summary>
    public bool Enabled
    {
        get
        {
            var value = options.CurrentValue.PasswordRangeCheck?.Trim();
            if (string.IsNullOrEmpty(value) || string.Equals(value, "None", StringComparison.OrdinalIgnoreCase))
                return false;
            if (string.Equals(value, SignInSecurityOptions.PwnedPasswordsRangeCheckName, StringComparison.OrdinalIgnoreCase))
                return true;
            if (Interlocked.Exchange(ref _warnedUnknownSetting, 1) == 0)
                logger.LogWarning(
                    "Authentication:PasswordRangeCheck is not {Expected} or None; the Pwned Passwords range check is off and only the " +
                    "bundled banned password list applies.", SignInSecurityOptions.PwnedPasswordsRangeCheckName);
            return false;
        }
    }

    /// <summary>
    /// True when the range API lists <paramref name="password"/> as breached, false when it does not, and null when the check
    /// is off or the API could not answer (the caller then relies on the bundled list).
    /// </summary>
    public async Task<bool?> IsBreachedAsync(string password)
    {
        if (!Enabled)
            return null;

        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(password)));
        var prefix = hash[..5];
        var suffix = hash[5..];

        try
        {
            var client = clients.CreateClient(ClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Endpoint, prefix));
            request.Headers.Add("Add-Padding", "true");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "The Pwned Passwords range check answered {Status}; only the bundled banned password list was checked.",
                    (int)response.StatusCode);
                return null;
            }

            var body = await response.Content.ReadAsStringAsync();
            var rangeLines = 0;
            bool? breached = null;
            foreach (var raw in body.Split('\n'))
            {
                var line = raw.Trim();
                var separator = line.IndexOf(':');
                if (separator != suffix.Length || !IsHex(line.AsSpan(0, separator))
                    || !long.TryParse(line.AsSpan(separator + 1), out var count))
                    continue;
                rangeLines++;
                // A padding line has a count of 0: not a breached password.
                if (line.AsSpan(0, separator).Equals(suffix, StringComparison.OrdinalIgnoreCase))
                    breached = count > 0;
            }

            // A real answer is padded to hundreds of lines; a success with none (a proxy's or portal's page, an empty body)
            // is not the API's, so it says nothing about the password.
            if (rangeLines == 0)
            {
                logger.LogWarning(
                    "The Pwned Passwords range check answered with something that is not a range answer; only the bundled banned " +
                    "password list was checked.");
                return null;
            }

            return breached ?? false;

            static bool IsHex(ReadOnlySpan<char> text) => !text.ContainsAnyExcept(HexDigits);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or OperationCanceledException
                                              or InvalidOperationException)
        {
            logger.LogWarning(
                "The Pwned Passwords range check could not be reached ({Reason}); only the bundled banned password list was checked.",
                exception.GetType().Name);
            return null;
        }
    }
}
