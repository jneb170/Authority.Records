using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Security;

/// <summary>
/// What a field key is for. At most 16 characters (<see cref="FieldKey.Purpose"/>). Each purpose has one current key; a
/// key of one purpose is never used for another, and each is wrapped under a Data Protection purpose of its own.
/// </summary>
public static class FieldKeyPurposes
{
    /// <summary>Encrypts values (AES-256-GCM, 1.6 D13 (a)). Rotates: the newest writes, every older one still opens what it made.</summary>
    public const string Field = "field";

    /// <summary>
    /// Makes keyed digests (HMAC-SHA-256) that must stay comparable, such as an interface message's content digest (1G.0,
    /// D8). Never rotates by itself: a new digest key would make every digest kept differ from a new one of the same value.
    /// </summary>
    public const string Digest = "digest";

    public static readonly IReadOnlyList<string> All = [Field, Digest];
}

/// <summary>
/// One key of the installation's field key ring (table <c>FieldKeys</c>, in the accounts database; roadmap 1.6, D13 (c)):
/// generated here, stored wrapped by ASP.NET Data Protection, never configured by the host. A key is never deleted: a
/// retired key still opens what it made while its Data Protection key can be read.
/// </summary>
public sealed class FieldKey
{
    public const int PurposeMaxLength = 16;

    public Guid Id { get; private set; }
    public string Purpose { get; private set; } = string.Empty;

    /// <summary>The 256-bit key, wrapped by Data Protection under <c>Authority.Records.FieldKeys</c> and the purpose.</summary>
    public string ProtectedKey { get; private set; } = string.Empty;

    public DateTime CreatedUtc { get; private set; }

    /// <summary>When a newer key of the purpose took over; null for the current key.</summary>
    public DateTime? RetiredUtc { get; private set; }

    private FieldKey() { }

    internal static FieldKey Generated(string purpose, string protectedKey, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(),
        Purpose = purpose,
        ProtectedKey = protectedKey,
        CreatedUtc = nowUtc,
    };

    internal void Retire(DateTime nowUtc) => RetiredUtc ??= nowUtc;
}

/// <summary>
/// One readable field key. The secret never leaves this object: it encrypts, decrypts and digests, and its
/// <see cref="ToString"/> names only its id, so a key logged or thrown by mistake shows nothing of it.
/// </summary>
public sealed class FieldKeyMaterial
{
    private readonly byte[] _secret;

    internal FieldKeyMaterial(Guid id, string purpose, byte[] secret)
    {
        Id = id;
        Purpose = purpose;
        _secret = secret;
    }

    public Guid Id { get; }
    public string Purpose { get; }

    internal void Encrypt(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> plaintext, Span<byte> ciphertext, Span<byte> tag, ReadOnlySpan<byte> associatedData)
    {
        RequirePurpose(FieldKeyPurposes.Field);
        using var aes = new AesGcm(_secret, FieldKeyRing.TagBytes);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, associatedData);
    }

    /// <exception cref="AuthenticationTagMismatchException">The value was changed, or its associated data differs.</exception>
    internal void Decrypt(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> tag, Span<byte> plaintext, ReadOnlySpan<byte> associatedData)
    {
        RequirePurpose(FieldKeyPurposes.Field);
        using var aes = new AesGcm(_secret, FieldKeyRing.TagBytes);
        aes.Decrypt(nonce, ciphertext, tag, plaintext, associatedData);
    }

    /// <summary>
    /// HMAC-SHA-256 over the context's length (four bytes, big-endian), the context and the value, fed in parts so no copy of
    /// the value is made.
    /// </summary>
    internal string Digest(ReadOnlySpan<byte> context, ReadOnlySpan<byte> value)
    {
        RequirePurpose(FieldKeyPurposes.Digest);
        Span<byte> length = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(length, context.Length);
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, _secret);
        hmac.AppendData(length);
        hmac.AppendData(context);
        hmac.AppendData(value);
        return Convert.ToHexStringLower(hmac.GetHashAndReset());
    }

    private void RequirePurpose(string purpose)
    {
        if (Purpose != purpose)
            throw new InvalidOperationException($"Field key {Id} is a {Purpose} key, not a {purpose} key.");
    }

    public override string ToString() => $"Field key {Id} ({Purpose})";
}

/// <summary>What the ring knows about a key id a stored value names.</summary>
public enum FieldKeyState
{
    /// <summary>In the ring and readable here.</summary>
    Available,

    /// <summary>In the ring, but its Data Protection key is missing on this server.</summary>
    Unreadable,

    /// <summary>No key of this installation, of this purpose, has this id.</summary>
    Unknown,
}

/// <summary>
/// The installation's field key ring (roadmap 1.6, D13 (c); built by 1G.0 PR 2, D30): table <c>FieldKeys</c> in the accounts
/// database, every key kept, each 256-bit key generated here (<see cref="RandomNumberGenerator"/>) and wrapped by ASP.NET
/// Data Protection under a purpose of its own. A copy of the records database therefore holds nothing it protects, and
/// neither does a copy of the accounts database without the Data Protection keys.
/// </summary>
/// <remarks>
/// <para>
/// <b>No host-configured key</b>, unlike the audit rings (<c>AuditKeyRingBase</c>): a configured key is never stored, which
/// is right for a MAC and would lose every value encrypted under a key that was later changed.
/// </para>
/// <para>
/// On first use each purpose's key is generated and stored. <see cref="RotateAsync"/> makes a new field key current and
/// keeps the old one, retired, so what it made still opens. A current key that cannot be read here (the Data Protection keys
/// were lost) is retired and a new one is generated, with a critical log line: new values are protected again at once, and
/// the values made with the lost key fail closed, saying why, until its Data Protection key is back. Two processes that
/// make a first key at once: the unique index on a purpose's current key refuses the second, which reads the first's.
/// </para>
/// </remarks>
public sealed class FieldKeyRing(
    IServiceScopeFactory scopes,
    IDataProtectionProvider dataProtection,
    TimeProvider time,
    ILogger<FieldKeyRing> logger)
{
    /// <summary>The Data Protection purpose every field key is wrapped under; each key's own purpose is beneath it.</summary>
    public const string ProtectorPurpose = "Authority.Records.FieldKeys";

    public const int KeyBytes = 32;
    public const int TagBytes = 16;

    /// <summary>How soon a key id this process has not seen is looked for again in the accounts database.</summary>
    private static readonly TimeSpan UnknownKeyRefresh = TimeSpan.FromSeconds(1);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, Loaded> _loaded = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, bool> _warnedUnreadable = new();

    private sealed record Loaded(FieldKeyMaterial Current, IReadOnlyDictionary<Guid, FieldKeyMaterial?> Keys, DateTimeOffset RefreshedAt);

    /// <summary>The key new values of <paramref name="purpose"/> are made with, generated on first use.</summary>
    public async ValueTask<FieldKeyMaterial> CurrentAsync(string purpose, CancellationToken cancellationToken = default) =>
        (await LoadAsync(purpose, cancellationToken)).Current;

    /// <summary>
    /// The key of <paramref name="purpose"/> a stored value names, if this ring can read it. A key id this process has not
    /// seen (another process may have made it), or one it could not read (its Data Protection key may be back), is looked
    /// for again in the accounts database, at most once a second.
    /// </summary>
    public async ValueTask<(FieldKeyState State, FieldKeyMaterial? Key)> FindAsync(string purpose, Guid id, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadAsync(purpose, cancellationToken);
        if ((!loaded.Keys.TryGetValue(id, out var known) || known is null) && time.GetUtcNow() - loaded.RefreshedAt >= UnknownKeyRefresh)
            loaded = await RefreshAsync(purpose, cancellationToken);
        if (!loaded.Keys.TryGetValue(id, out var key))
            return (FieldKeyState.Unknown, null);
        return key is null ? (FieldKeyState.Unreadable, null) : (FieldKeyState.Available, key);
    }

    /// <summary>Loads every purpose's keys, generating any first key. Startup calls it before the host serves anything.</summary>
    public async Task EnsureLoadedAsync(CancellationToken cancellationToken = default)
    {
        foreach (var purpose in FieldKeyPurposes.All)
            await LoadAsync(purpose, cancellationToken);
    }

    /// <summary>
    /// Makes a new field key current and retires the one before, which is kept and still opens what it made (1.6 D13 (a):
    /// keys rotate and old values still read). Only the field key rotates: a digest key never does by itself.
    /// </summary>
    public async Task<Guid> RotateAsync(CancellationToken cancellationToken = default)
    {
        const string purpose = FieldKeyPurposes.Field;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            var current = await db.FieldKeys.SingleOrDefaultAsync(k => k.Purpose == purpose && k.RetiredUtc == null, cancellationToken);
            var (row, _) = Generate(purpose);
            await ReplaceCurrentAsync(db, current, row, cancellationToken);
            logger.LogInformation("Rotated the field key: key {KeyId} is current, key {RetiredKeyId} is retired and kept.", row.Id, current?.Id);
            // Read again at the next use, the new key current and every earlier one kept.
            _loaded.TryRemove(purpose, out _);
            return row.Id;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async ValueTask<Loaded> LoadAsync(string purpose, CancellationToken cancellationToken)
    {
        RequireKnown(purpose);
        if (_loaded.TryGetValue(purpose, out var done))
            return done;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_loaded.TryGetValue(purpose, out var raced))
                return raced;

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    var loaded = await LoadOnceAsync(purpose, cancellationToken);
                    _loaded[purpose] = loaded;
                    return loaded;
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

    private async Task<Loaded> RefreshAsync(string purpose, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!_loaded.TryGetValue(purpose, out var loaded))
            {
                // Rotated since the caller loaded it: load it afresh (the gate is held, so not through LoadAsync).
                loaded = await LoadOnceAsync(purpose, cancellationToken);
                _loaded[purpose] = loaded;
                return loaded;
            }
            if (time.GetUtcNow() - loaded.RefreshedAt < UnknownKeyRefresh)
                return loaded;

            var protector = Protector(purpose);
            await using var scope = scopes.CreateAsyncScope();
            var rows = await scope.ServiceProvider.GetRequiredService<AuthDbContext>().FieldKeys.AsNoTracking()
                .Where(k => k.Purpose == purpose).ToListAsync(cancellationToken);
            var keys = new Dictionary<Guid, FieldKeyMaterial?>(loaded.Keys);
            foreach (var row in rows.Where(r => !keys.TryGetValue(r.Id, out var had) || had is null))
                keys[row.Id] = Read(row, protector);
            // A key another process made current since is current here too, once readable.
            var current = rows.SingleOrDefault(r => r.RetiredUtc is null) is { } currentRow && keys[currentRow.Id] is { } readable ? readable : loaded.Current;
            var refreshed = new Loaded(current, keys, time.GetUtcNow());
            _loaded[purpose] = refreshed;
            return refreshed;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<Loaded> LoadOnceAsync(string purpose, CancellationToken cancellationToken)
    {
        var protector = Protector(purpose);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var rows = await db.FieldKeys.Where(k => k.Purpose == purpose).ToListAsync(cancellationToken);

        var keys = new Dictionary<Guid, FieldKeyMaterial?>();
        foreach (var row in rows)
            keys[row.Id] = Read(row, protector);

        var current = rows.SingleOrDefault(r => r.RetiredUtc is null);
        var currentKey = current is null ? null : keys[current.Id];
        if (currentKey is null)
        {
            if (current is not null)
            {
                // Never reuse it and never delete it: what it made opens again if its Data Protection key comes back.
                logger.LogCritical(
                    "The {Purpose} key {KeyId} of the field key ring cannot be read (its Data Protection key is missing). It is " +
                    "retired, kept, and a new key is generated; values protected with it cannot be opened until that Data " +
                    "Protection key is back.", purpose, current.Id);
            }

            var (row, material) = Generate(purpose);
            await ReplaceCurrentAsync(db, current, row, cancellationToken);
            keys[row.Id] = material;
            currentKey = material;
            logger.LogInformation("Generated the {Purpose} key {KeyId} of the field key ring.", purpose, row.Id);
        }

        return new Loaded(currentKey, keys, time.GetUtcNow());
    }

    private (FieldKey Row, FieldKeyMaterial Material) Generate(string purpose)
    {
        var secret = RandomNumberGenerator.GetBytes(KeyBytes);
        var row = FieldKey.Generated(purpose, Protector(purpose).Protect(Convert.ToBase64String(secret)), time.GetUtcNow().UtcDateTime);
        return (row, new FieldKeyMaterial(row.Id, purpose, secret));
    }

    /// <summary>
    /// Retires the current key, then stores the new one, in one transaction: the unique index on a purpose's current key
    /// refuses a second current key, so the retirement is saved first.
    /// </summary>
    private async Task ReplaceCurrentAsync(AuthDbContext db, FieldKey? current, FieldKey replacement, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (current is not null)
        {
            current.Retire(time.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync(cancellationToken);
        }
        db.FieldKeys.Add(replacement);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>A key's secret, or null when it cannot be read here.</summary>
    private FieldKeyMaterial? Read(FieldKey row, IDataProtector protector)
    {
        try
        {
            var secret = Convert.FromBase64String(protector.Unprotect(row.ProtectedKey));
            return secret.Length == KeyBytes ? new FieldKeyMaterial(row.Id, row.Purpose, secret) : null;
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            // Never the exception's message: it can quote what it failed to read. The id is enough to find the row. Once per
            // key and process as a warning: a refresh reads it again (at most once a second) while it stays unreadable.
            logger.Log(_warnedUnreadable.TryAdd(row.Id, true) ? LogLevel.Warning : LogLevel.Debug,
                "The {Purpose} key {KeyId} of the field key ring cannot be read with this server's Data Protection keys.", row.Purpose, row.Id);
            return null;
        }
    }

    private IDataProtector Protector(string purpose) => dataProtection.CreateProtector(ProtectorPurpose, purpose);

    private static void RequireKnown(string purpose)
    {
        if (!FieldKeyPurposes.All.Contains(purpose, StringComparer.Ordinal))
            throw new ArgumentException($"{purpose} is not a field key purpose.", nameof(purpose));
    }
}
