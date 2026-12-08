using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Shared.Infrastructure.Persistence;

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
    /// Refuses a configured identifier key that is, or ever was, an integrity key: one key for both would let anyone who
    /// learned it for one purpose use it for the other. Compared by check value (an HMAC of a fixed label under the key),
    /// so a key HMAC treats as the same (padded with zero bytes, or a long key and its hash) is refused too, and a key
    /// once configured as the integrity key and since rotated out is still known by its stored check value.
    /// </summary>
    protected override async Task CheckConfiguredKeyAsync(byte[] key, AuthDbContext db, CancellationToken cancellationToken)
    {
        var check = AuditKeyRing.KeyCheck(key);
        var integrity = ReadConfiguredKey(Configuration, AuditKeyRing.IntegrityKeySetting);
        if ((integrity is not null && AuditKeyRing.KeyCheck(integrity) == check)
            || await db.AuditKeys.AnyAsync(k => k.Purpose == AuditKeyPurposes.Integrity && k.KeyCheck == check, cancellationToken))
            throw new InvalidOperationException($"{IdentifierKeySetting} must differ from {AuditKeyRing.IntegrityKeySetting}, now and before.");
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
    ILogger<AuditIdentifierTokenizer> logger,
    AuditAlertBook? alerts = null) : IAuditIdentifierTokenizer
{
    public const string Writer = "AuditKeyRing";

    public string Tokenize(AuditIdentifier identifier, string value) =>
        AuditTokens.Make(identifier == AuditIdentifier.UserName ? userNames.Current() : identifiers.Current(), identifier, value);

    /// <summary>
    /// Loads both keys, making each the first time, before the host serves anything, and makes the trail say which key
    /// each purpose uses. What happened to a key is worked out from the trail at every start, never remembered from the
    /// start that did it, so a start that stopped, or a row that could not be written, is caught up by the next:
    /// <list type="bullet">
    /// <item>the trail names no key of the purpose yet (the first start of PR 5b, a records database created afresh): a
    /// <see cref="IntegrityActions.KeyRecorded"/> row names the current one;</item>
    /// <item>the trail's latest key of the purpose is another, still readable (a configured key set over a generated
    /// one): a <see cref="IntegrityActions.KeyReplaced"/> row says so, and its tokens are still matched;</item>
    /// <item>it is another that cannot be read (the Data Protection keys lost, a configured key changed or removed), or
    /// that is no longer in the accounts database at all (its row deleted or altered): a critical log line and a
    /// <see cref="IntegrityActions.KeyReplaced"/> row at <c>Warning</c> say that the tokens made with it can no longer be
    /// matched.</item>
    /// </list>
    /// The rows are in the system's records chain, MAC'd and sealed, so deleting one is a break.
    /// </summary>
    public async Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        await RecordAsync(identifiers, AuditKeyPurposes.Identifier, "identifier", cancellationToken);
        await RecordAsync(userNames, AuditKeyPurposes.UserName, "user-name", cancellationToken);
    }

    private async Task RecordAsync(AuditKeyRingBase ring, string purpose, string name, CancellationToken cancellationToken)
    {
        var current = await ring.EnsureLoadedAsync(cancellationToken);
        var recorded = await RecordedKeyAsync(purpose, cancellationToken);
        if (recorded == current.Id)
            return;

        if (recorded is null)
        {
            await AuditIntegrityRows.WriteAsync(scopes, logger, IntegrityActions.KeyRecorded, Writer, "Information", null, null,
                $"Audit {name} tokens are made with key {current.Id}.",
                new { purpose, keyId = current.Id }, cancellationToken);
            return;
        }

        var (state, _) = await ring.FindAsync(recorded, refreshNow: true, cancellationToken);
        var previous = state switch
        {
            AuditKeyState.Available => "readable",
            AuditKeyState.Unavailable => "unreadable",
            _ => "missing",
        };
        var message = state switch
        {
            AuditKeyState.Available =>
                $"The audit {name} key {recorded} was replaced by key {current.Id}. It can still be read, so tokens made with it are still matched.",
            AuditKeyState.Unavailable =>
                $"The audit {name} key {recorded} could not be read, so key {current.Id} replaced it. Tokens made with it can no longer be matched.",
            _ =>
                $"The audit {name} key {recorded} the trail names is not in the accounts database; key {current.Id} replaced it. Tokens made with it can no longer be matched.",
        };
        if (state != AuditKeyState.Available)
        {
            logger.LogCritical(
                "The audit {Purpose} key {KeyId} is {State}; key {NewKeyId} replaced it, and tokens made with it can no longer be matched.",
                purpose, recorded, previous, current.Id);
            // CJIS AU-5 (PR 5e): an investigator can no longer find who searched an identifier before the replacement.
            if (alerts is not null)
                await alerts.OpenOrRaiseAsync(AuditAlertKinds.KeyUnavailable, AuditChainNames.Key(purpose),
                    $"The audit {name} key the trail names is {previous}; a new key replaced it, and the tokens made with the old one can no longer be matched.",
                    cancellationToken);
        }
        await AuditIntegrityRows.WriteAsync(scopes, logger, IntegrityActions.KeyReplaced, Writer,
            state == AuditKeyState.Available ? "Information" : "Warning", null, null, message,
            new { purpose, keyId = current.Id, previousKeyId = recorded, previous }, cancellationToken);
    }

    /// <summary>The key the trail last named for <paramref name="purpose"/>, or null when it names none.</summary>
    private async Task<Guid?> RecordedKeyAsync(string purpose, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var rows = await db.Set<AuditLogReadModel>().IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.Category == AuditCategories.Integrity && r.EventType == Writer
                && (r.ActionType == IntegrityActions.KeyRecorded || r.ActionType == IntegrityActions.KeyReplaced))
            .OrderByDescending(r => r.OccurredOnUtc)
            .Select(r => r.Payload)
            .ToListAsync(cancellationToken);

        foreach (var payload in rows)
        {
            try
            {
                using var json = JsonDocument.Parse(payload);
                var root = json.RootElement;
                if (root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("purpose", out var p) && p.ValueKind == JsonValueKind.String && p.GetString() == purpose
                    && root.TryGetProperty("keyId", out var id) && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var keyId))
                    return keyId;
            }
            catch (JsonException)
            {
                // Not a row this step wrote, or one changed since: passed over, never a reason not to start. The verifier
                // reports a row whose content was changed.
            }
        }
        return null;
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
