using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>RFC 6238 code for an Identity authenticator key, as an authenticator app computes it.</summary>
internal static class Totp
{
    private static readonly ConcurrentDictionary<string, long> Given = new();

    /// <summary>
    /// A code this has not given for the key before, that a host on real time accepts now: a code works once (roadmap 1.5
    /// PR 5a), so a test that checks two for one account takes the second from the step ahead, as a phone half a minute fast
    /// would show it. Never the step behind, which may have passed by the time it is checked. Two at most in half a minute.
    /// </summary>
    public static string Next(string base32Key)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
        var step = Given.AddOrUpdate(base32Key, now, (_, last) => Math.Max(now, last + 1));
        if (step > now + 1)
            throw new InvalidOperationException("A third code within half a minute: enrol without checking one, or use another account.");
        return Code(base32Key, DateTimeOffset.FromUnixTimeSeconds(step * 30));
    }

    public static string Code(string base32Key, DateTimeOffset? at = null)
    {
        var key = Base32Decode(base32Key);
        var counter = (at ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds() / 30;
        var counterBytes = BitConverter.GetBytes(counter);
        if (BitConverter.IsLittleEndian) Array.Reverse(counterBytes);

        var hash = HMACSHA1.HashData(key, counterBytes);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6");
    }

    private static byte[] Base32Decode(string input)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bits = 0;
        var value = 0;
        var output = new List<byte>();
        foreach (var c in input.TrimEnd('=').ToUpperInvariant())
        {
            value = (value << 5) | alphabet.IndexOf(c);
            bits += 5;
            if (bits >= 8)
            {
                output.Add((byte)(value >> (bits - 8)));
                bits -= 8;
            }
        }
        return [.. output];
    }
}
