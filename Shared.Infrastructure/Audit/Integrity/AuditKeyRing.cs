using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>
/// One readable audit key. The secret never leaves this object: it computes MACs, and its <see cref="ToString"/> names
/// only its id, so a key logged or thrown by mistake shows nothing of it.
/// </summary>
public sealed class AuditIntegrityKey
{
    private readonly byte[] _secret;

    internal AuditIntegrityKey(Guid id, byte[] secret)
    {
        Id = id;
        _secret = secret;
    }

    public Guid Id { get; }

    /// <summary>HMAC-SHA256 of <paramref name="canonical"/> under this key, as lower-case hex (64 characters).</summary>
    public string Mac(byte[] canonical) => Convert.ToHexStringLower(HMACSHA256.HashData(_secret, canonical));

    /// <summary>Whether <paramref name="mac"/> is this key's MAC of <paramref name="canonical"/>, compared in constant time.</summary>
    public bool Verifies(byte[] canonical, string? mac) => AuditCanonical.Same(Mac(canonical), mac);

    public override string ToString() => $"Audit key {Id}";
}

/// <summary>What the key ring knows about a key id a row or a head names.</summary>
public enum AuditKeyState
{
    /// <summary>The key is in the ring and can be read.</summary>
    Available,

    /// <summary>The key is in the ring but cannot be read now (its Data Protection key is gone, or it was configured and is not now).</summary>
    Unavailable,

    /// <summary>No key of this installation has this id.</summary>
    Unknown,
}

/// <summary>
/// The installation's audit key ring (roadmap 1.4 PR 5, D7): the integrity key that MACs every audit row and chain, in the
/// accounts database, so an attacker who holds only the records database cannot forge a row.
/// </summary>
/// <remarks>
/// <para>
/// On first use a 256-bit key is generated (<see cref="RandomNumberGenerator"/>), protected with ASP.NET Data Protection
/// (purpose <see cref="ProtectorPurpose"/>) and stored in <c>AuditKeys</c>. <c>Audit:IntegrityKey</c> in host configuration,
/// base64 of at least 32 bytes, overrides it: that key is never stored, only a check value that tells it apart, so a
/// configured key can be changed (rotated) and the rows of the earlier one stay named by their key id.
/// </para>
/// <para>
/// If the current generated key cannot be read (the Data Protection keys were lost), it is retired and a new one is
/// generated: <see cref="ReplacedUnavailableKey"/> then tells startup to begin a new epoch, and the verifier reports the
/// rows MAC'd with the lost key as <see cref="AuditBreakKinds.KeyUnavailable"/>. There is no unkeyed mode: a key that
/// cannot be loaded or made fails the write that needed it, so the read it would have recorded is refused (D9).
/// </para>
/// <para>Two processes that each generate a first key at once: the unique index on the current key refuses the second,
/// which reads the first's.</para>
/// </remarks>
public sealed class AuditKeyRing(
    IServiceScopeFactory scopes,
    IDataProtectionProvider dataProtection,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<AuditKeyRing> logger)
{
    public const string ProtectorPurpose = "Authority.Records.Audit.Keys";
    public const string IntegrityKeySetting = "Audit:IntegrityKey";
    public const int MinimumKeyBytes = 32;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Loaded? _loaded;

    private sealed record Loaded(AuditIntegrityKey Current, IReadOnlyDictionary<Guid, AuditIntegrityKey?> Keys);

    /// <summary>True when this process retired a current key it could not read and began a new one.</summary>
    public bool ReplacedUnavailableKey { get; private set; }

    /// <summary>The key new rows, chains and heads are MAC'd with.</summary>
    public async ValueTask<AuditIntegrityKey> CurrentAsync(CancellationToken cancellationToken = default) =>
        (_loaded ?? await LoadAsync(cancellationToken)).Current;

    /// <summary>
    /// The key a row or a head names, if this ring can read it. A key id this process has not seen is looked for again in
    /// the accounts database, at most once a minute, so a key another process made since is not taken for a forgery.
    /// </summary>
    public ValueTask<(AuditKeyState State, AuditIntegrityKey? Key)> FindAsync(Guid? id, CancellationToken cancellationToken = default) =>
        FindAsync(id, refreshNow: false, cancellationToken);

    /// <summary>
    /// As <see cref="FindAsync(Guid?, CancellationToken)"/>; with <paramref name="refreshNow"/>, a key id this process has
    /// not seen is looked for in the accounts database at once, for a decision that cannot be undone (the sealer's).
    /// </summary>
    public async ValueTask<(AuditKeyState State, AuditIntegrityKey? Key)> FindAsync(
        Guid? id, bool refreshNow, CancellationToken cancellationToken = default)
    {
        if (id is null)
            return (AuditKeyState.Unknown, null);
        var loaded = _loaded ?? await LoadAsync(cancellationToken);
        if (!loaded.Keys.ContainsKey(id.Value) && (refreshNow || time.GetUtcNow() - _refreshedAt >= RefreshEvery))
            loaded = await RefreshAsync(refreshNow, cancellationToken);
        if (!loaded.Keys.TryGetValue(id.Value, out var key))
            return (AuditKeyState.Unknown, null);
        return key is null ? (AuditKeyState.Unavailable, null) : (AuditKeyState.Available, key);
    }

    private static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(1);
    private DateTimeOffset _refreshedAt = DateTimeOffset.MinValue;

    /// <summary>Reads the stored keys again, keeping this process's current key.</summary>
    private async Task<Loaded> RefreshAsync(bool force, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var loaded = _loaded!;
            if (!force && time.GetUtcNow() - _refreshedAt < RefreshEvery)
                return loaded;
            _refreshedAt = time.GetUtcNow();

            var protector = dataProtection.CreateProtector(ProtectorPurpose);
            var configured = ConfiguredKey();
            await using var scope = scopes.CreateAsyncScope();
            var rows = await scope.ServiceProvider.GetRequiredService<AuthDbContext>().AuditKeys.AsNoTracking()
                .Where(k => k.Purpose == AuditKeyPurposes.Integrity).ToListAsync(cancellationToken);
            var keys = new Dictionary<Guid, AuditIntegrityKey?>(loaded.Keys);
            foreach (var row in rows.Where(r => !keys.ContainsKey(r.Id)))
                keys[row.Id] = Read(row, protector, configured);
            _loaded = loaded with { Keys = keys };
            return _loaded;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Loads the ring, generating the first key if there is none. Startup calls it before anything is written.</summary>
    public async Task<AuditIntegrityKey> EnsureLoadedAsync(CancellationToken cancellationToken = default) =>
        (await LoadAsync(cancellationToken)).Current;

    private async Task<Loaded> LoadAsync(CancellationToken cancellationToken)
    {
        if (_loaded is { } done)
            return done;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_loaded is { } raced)
                return raced;

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    _loaded = await LoadOnceAsync(cancellationToken);
                    _refreshedAt = time.GetUtcNow();
                    return _loaded;
                }
                catch (DbUpdateException) when (attempt == 1)
                {
                    // Another process stored its key between our read and our insert: read theirs.
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<Loaded> LoadOnceAsync(CancellationToken cancellationToken)
    {
        var protector = dataProtection.CreateProtector(ProtectorPurpose);
        var configured = ConfiguredKey();
        var now = time.GetUtcNow().UtcDateTime;

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var rows = await db.AuditKeys.Where(k => k.Purpose == AuditKeyPurposes.Integrity).ToListAsync(cancellationToken);

        var keys = new Dictionary<Guid, AuditIntegrityKey?>();
        foreach (var row in rows)
            keys[row.Id] = Read(row, protector, configured);

        var current = rows.SingleOrDefault(r => r.RetiredUtc is null);
        AuditIntegrityKey? currentKey = current is null ? null : keys[current.Id];

        if (configured is not null && (current?.Source != AuditKeySources.Configured || currentKey is null))
        {
            // A configured key that is not the current one becomes current; the earlier key is kept, retired, so its
            // rows still verify. Configuring a key used before adds a row of its own, so each period keeps its history.
            // A current key this host cannot read (another configured key, or a generated one whose Data Protection key
            // is gone) leaves the epoch, the heads and the verifier's progress it MAC'd unverifiable: startup begins a new
            // epoch, as when a generated key is replaced.
            var replacesUnreadable = current is not null && currentKey is null;
            var row = AuditKey.Configured(AuditKeyPurposes.Integrity, KeyCheck(configured), now);
            currentKey = new AuditIntegrityKey(row.Id, configured);
            await ReplaceCurrentAsync(db, current, row, now, cancellationToken);
            ReplacedUnavailableKey |= replacesUnreadable;
            keys[row.Id] = currentKey;
            logger.LogInformation("The audit integrity key is the one configured in {Setting} (key {KeyId}).", IntegrityKeySetting, row.Id);
        }
        else if (currentKey is null)
        {
            if (current is not null)
            {
                // The current key is there but cannot be read: its Data Protection key is gone, or it was configured and
                // is not now. Never reuse it: retire it, start a new one, and let startup begin a new epoch. Its rows are
                // reported as key unavailable.
                logger.LogCritical(
                    "The audit integrity key {KeyId} cannot be read (its Data Protection key is missing, or it was " +
                    "configured and is not now). A new key is generated; rows MAC'd with the old one can no longer be " +
                    "verified.", current.Id);
            }

            var secret = RandomNumberGenerator.GetBytes(MinimumKeyBytes);
            var row = AuditKey.Generated(AuditKeyPurposes.Integrity, protector.Protect(Convert.ToBase64String(secret)), now);
            currentKey = new AuditIntegrityKey(row.Id, secret);
            await ReplaceCurrentAsync(db, current, row, now, cancellationToken);
            ReplacedUnavailableKey |= current is not null;
            keys[row.Id] = currentKey;
            logger.LogInformation("Generated audit integrity key {KeyId}.", row.Id);
        }

        return new Loaded(currentKey, keys);
    }

    /// <summary>
    /// Retires the current key, then stores the new one, in one transaction: the unique index on the current key refuses a
    /// second current key, so the retirement is saved first.
    /// </summary>
    private static async Task ReplaceCurrentAsync(
        AuthDbContext db, AuditKey? current, AuditKey replacement, DateTime now, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (current is not null)
        {
            current.Retire(now);
            await db.SaveChangesAsync(cancellationToken);
        }
        db.AuditKeys.Add(replacement);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>A key's secret, or null when it cannot be read here.</summary>
    private AuditIntegrityKey? Read(AuditKey row, IDataProtector protector, byte[]? configured)
    {
        if (row.Source == AuditKeySources.Configured)
            return configured is not null && row.KeyCheck == KeyCheck(configured) ? new AuditIntegrityKey(row.Id, configured) : null;
        if (row.ProtectedKey is null)
            return null;
        try
        {
            var secret = Convert.FromBase64String(protector.Unprotect(row.ProtectedKey));
            return secret.Length >= MinimumKeyBytes ? new AuditIntegrityKey(row.Id, secret) : null;
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            // Never the exception's message: it can quote what it failed to read. The id is enough to find the row.
            logger.LogWarning("Audit key {KeyId} cannot be read with this host's Data Protection keys.", row.Id);
            return null;
        }
    }

    private byte[]? ConfiguredKey()
    {
        var value = configuration[IntegrityKeySetting];
        if (string.IsNullOrWhiteSpace(value))
            return null;

        byte[] key;
        try
        {
            key = Convert.FromBase64String(value.Trim());
        }
        catch (FormatException)
        {
            // The setting's value is never quoted.
            throw new InvalidOperationException($"{IntegrityKeySetting} is not base64.");
        }

        return key.Length >= MinimumKeyBytes
            ? key
            : throw new InvalidOperationException($"{IntegrityKeySetting} must hold at least {MinimumKeyBytes} bytes, as base64.");
    }

    /// <summary>A configured key's check value: 16 hex characters of an HMAC of a fixed label. It reveals nothing of the key.</summary>
    internal static string KeyCheck(byte[] key) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(AuditCanonical.KeyCheckLabel)))[..16];
}
