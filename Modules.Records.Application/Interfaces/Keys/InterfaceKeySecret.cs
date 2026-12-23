using System.Security.Cryptography;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Keys;

/// <summary>
/// The text of a key (roadmap 1G.0, D28): <c>ar_live_</c> or <c>ar_test_</c>, its identifier (16 hexadecimal digits), an
/// underscore, and its secret, 256 random bits as 64 hexadecimal digits. One fixed shape, so a secret scanner can find one
/// that leaked, and anything else is refused before the database is asked. Only the identifier, the secret's SHA-256 hash and
/// the last four characters are ever kept.
/// </summary>
public static class InterfaceKeySecret
{
    public const string LivePrefix = "ar_live_";
    public const string TestPrefix = "ar_test_";

    private const int SecretBytes = 32;
    private const int PrefixLength = 8;

    /// <summary>A key's length, every key's.</summary>
    public const int Length = PrefixLength + InterfaceKey.IdentifierLength + 1 + SecretBytes * 2;

    /// <summary>A new key: its text, which is shown once and kept nowhere, and what is kept of it.</summary>
    public static NewInterfaceKey New(InterfaceKeyMode mode)
    {
        var identifier = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(InterfaceKey.IdentifierLength / 2));
        var secret = RandomNumberGenerator.GetBytes(SecretBytes);
        var text = $"{Prefix(mode)}{identifier}_{Convert.ToHexStringLower(secret)}";
        return new NewInterfaceKey(text, identifier, SHA256.HashData(secret), text[^InterfaceKey.LastFourLength..]);
    }

    public static string Prefix(InterfaceKeyMode mode) => mode == InterfaceKeyMode.Live ? LivePrefix : TestPrefix;

    /// <summary>
    /// Reads <paramref name="text"/> as a key: its mode, its identifier and its secret's hash. False for anything that is not
    /// exactly a key's shape.
    /// </summary>
    public static bool TryRead(string? text, out InterfaceKeyMode mode, out string identifier, out byte[] secretHash)
    {
        (mode, identifier, secretHash) = (default, string.Empty, []);
        if (text is not { Length: Length })
            return false;
        if (text.StartsWith(LivePrefix, StringComparison.Ordinal))
            mode = InterfaceKeyMode.Live;
        else if (text.StartsWith(TestPrefix, StringComparison.Ordinal))
            mode = InterfaceKeyMode.Test;
        else
            return false;

        var named = text.AsSpan(PrefixLength, InterfaceKey.IdentifierLength);
        var secret = text.AsSpan(PrefixLength + InterfaceKey.IdentifierLength + 1);
        if (text[PrefixLength + InterfaceKey.IdentifierLength] != '_' || !IsLowerHex(named) || !IsLowerHex(secret))
            return false;
        identifier = named.ToString();
        secretHash = SHA256.HashData(Convert.FromHexString(secret));
        return true;
    }

    /// <summary>Whether two hashes are the same, taking as long either way.</summary>
    public static bool Matches(byte[] kept, byte[] presented) => CryptographicOperations.FixedTimeEquals(kept, presented);

    private static bool IsLowerHex(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
            if (!char.IsAsciiHexDigitLower(c))
                return false;
        return true;
    }
}

/// <summary>A key just made: <paramref name="Text"/> is the whole key, for the one answer that shows it.</summary>
public sealed record NewInterfaceKey(string Text, string Identifier, byte[] SecretHash, string LastFour)
{
    /// <summary>Never the key: a record's own text would print it.</summary>
    public override string ToString() => $"key {Identifier}";
}
