using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>
/// The identifier key (roadmap 1.4 PR 5b, D11): the key every identifier token is made with, an SSN, licence, plate, phone
/// number, e-mail address or date of birth among them, so the trail can be searched for an identifier without holding it.
/// Generated and protected as the integrity key is (its own Data Protection purpose), or <c>Audit:IdentifierKey</c> in host
/// configuration, which must differ from <c>Audit:IntegrityKey</c>.
/// </summary>
public sealed class AuditIdentifierKeyRing(
    IServiceScopeFactory scopes,
    IDataProtectionProvider dataProtection,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<AuditIdentifierKeyRing> logger)
    : AuditKeyRingBase(scopes, dataProtection, configuration, time, logger)
{
    public const string IdentifierKeySetting = "Audit:IdentifierKey";

    protected override string Purpose => AuditKeyPurposes.Identifier;
    protected override string? ConfiguredSetting => IdentifierKeySetting;
    protected override string LostKeyConsequence =>
        "identifiers tokenized with the old one can no longer be matched (no identifier is lost: none was ever stored).";

    /// <summary>
    /// The configured identifier key, refused when it is the configured integrity key: one key for both would let anyone
    /// who learned it for one purpose use it for the other.
    /// </summary>
    protected override byte[]? ConfiguredKey()
    {
        var key = ReadConfiguredKey(Configuration, IdentifierKeySetting);
        if (key is not null && ReadConfiguredKey(Configuration, AuditKeyRing.IntegrityKeySetting) is { } integrity
            && CryptographicOperations.FixedTimeEquals(key, integrity))
            throw new InvalidOperationException($"{IdentifierKeySetting} must differ from {AuditKeyRing.IntegrityKeySetting}.");
        return key;
    }
}

/// <summary>
/// The key of the tokens of user names (roadmap 1.4 PR 5b, "Unknown user names"): a name typed at sign-in that no account
/// has is often a password typed in the wrong box, so its token is made with this key, never the identifier key, and no
/// lookup holds it: with it, anyone holding a row could test password guesses at the speed of an HMAC rather than of the
/// password hash. Its tokens still tell the rows of one name tried again and again apart from the rest. Always generated
/// and protected by Data Protection; no host setting overrides it, since nobody ever needs to make one of its tokens
/// outside the application.
/// </summary>
public sealed class AuditUserNameKeyRing(
    IServiceScopeFactory scopes,
    IDataProtectionProvider dataProtection,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<AuditUserNameKeyRing> logger)
    : AuditKeyRingBase(scopes, dataProtection, configuration, time, logger)
{
    protected override string Purpose => AuditKeyPurposes.UserName;
    protected override string? ConfiguredSetting => null;
    protected override string LostKeyConsequence =>
        "user names tokenized with the old one can no longer be told apart from those tokenized with the new one.";
}

/// <summary>How a token is made from a key: the HMAC of the identifier's kind and normalized value (PR 5b).</summary>
internal static class AuditTokens
{
    /// <summary>
    /// The token of <paramref name="value"/> as <paramref name="identifier"/>, under <paramref name="key"/>. A user name
    /// needs a user-name key and every other identifier the identifier key: the identifier key refuses a user name, so no
    /// holder of it can make (or look up) one. The value is never quoted in what this throws.
    /// </summary>
    public static string Make(AuditIntegrityKey key, AuditIdentifier identifier, string value)
    {
        var needed = identifier == AuditIdentifier.UserName ? AuditKeyPurposes.UserName : AuditKeyPurposes.Identifier;
        if (key.Purpose != needed)
            throw new InvalidOperationException(
                $"An audit {key.Purpose} key makes no {identifier} token; a {needed} key does.");

        var canonical = AuditCanonical.IdentifierToken(AuditIdentifierTokens.Code(identifier), AuditIdentifierTokens.Normalize(identifier, value));
        return AuditIdentifierTokens.Format(key.Id, Convert.FromHexString(key.Mac(canonical)));
    }
}

/// <summary>
/// The host's identifier tokenizer (D11): a user name with the user-name key, every other identifier with the identifier
/// key. Startup loads both keys before the host serves anything (<see cref="EnsureLoadedAsync"/>), so a token never waits
/// for the accounts database; with no key it throws, never writing the value, and the row's writer decides (a request's
/// criteria are then recorded as unreadable, a change is not saved).
/// </summary>
public sealed class AuditIdentifierTokenizer(
    AuditIdentifierKeyRing identifiers,
    AuditUserNameKeyRing userNames,
    IServiceScopeFactory scopes,
    ILogger<AuditIdentifierTokenizer> logger) : IAuditIdentifierTokenizer
{
    public const string Writer = "AuditKeyRing";

    public string Tokenize(AuditIdentifier identifier, string value) =>
        AuditTokens.Make(identifier == AuditIdentifier.UserName ? userNames.Current() : identifiers.Current(), identifier, value);

    /// <summary>
    /// Loads both keys, making each the first time, before the host serves anything. A key that could not be read and was
    /// replaced is written in the trail as a <see cref="IntegrityActions.KeyReplaced"/> row in the system's records chain,
    /// so a search that no longer finds tokens from before it says why.
    /// </summary>
    public async Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        await identifiers.EnsureLoadedAsync(cancellationToken);
        await userNames.EnsureLoadedAsync(cancellationToken);

        if (identifiers.ReplacedUnavailableKey)
        {
            var key = await identifiers.CurrentAsync(cancellationToken);
            await AuditIntegrityRows.WriteAsync(scopes, logger, IntegrityActions.KeyReplaced, Writer, "Warning", null, null,
                "The audit identifier key could not be read, so a new one was made. Identifiers tokenized before this can no longer be matched by a search.",
                new { purpose = AuditKeyPurposes.Identifier, keyId = key.Id }, cancellationToken);
        }

        if (userNames.ReplacedUnavailableKey)
        {
            var key = await userNames.CurrentAsync(cancellationToken);
            await AuditIntegrityRows.WriteAsync(scopes, logger, IntegrityActions.KeyReplaced, Writer, "Warning", null, null,
                "The audit user-name key could not be read, so a new one was made. User names tokenized before this can no longer be told apart from those after it.",
                new { purpose = AuditKeyPurposes.UserName, keyId = key.Id }, cancellationToken);
        }
    }
}

/// <summary>
/// The investigator's lookup (<see cref="IAuditIdentifierTokenLookup"/>): built over the identifier key ring alone, so it
/// cannot make a user-name token, and it refuses to be asked for one.
/// </summary>
public sealed class AuditIdentifierTokenLookup(AuditIdentifierKeyRing identifiers) : IAuditIdentifierTokenLookup
{
    public async Task<IReadOnlyList<string>> TokensForAsync(AuditIdentifier identifier, string value, CancellationToken cancellationToken)
    {
        if (identifier == AuditIdentifier.UserName)
            throw new ArgumentException(
                "A user name is never looked up: its tokens are made with a key of their own that no lookup holds.", nameof(identifier));
        ArgumentNullException.ThrowIfNull(value);

        var keys = await identifiers.ReadableAsync(cancellationToken);
        return keys.Select(key => AuditTokens.Make(key, identifier, value)).ToList();
    }
}
