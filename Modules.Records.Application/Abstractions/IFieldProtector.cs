namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Field protection (roadmap 1.6, D13 (a) and (c); built by 1G.0 PR 2, D30): a value stored in the records database is
/// encrypted with AES-256-GCM under a <em>field key</em> from a ring kept in the accounts database, each key wrapped by
/// ASP.NET Data Protection, so a copy of the records database alone holds nothing it protects. The stored form carries the
/// id of the key it was made with, so keys rotate and every older value still opens; no key is ever configured by the host.
/// Interface message content (1G.0, D32) and stored secrets (D30) use it; 1.6 PR 3a's Social Security numbers will too.
/// </summary>
/// <remarks>
/// <para>
/// <paramref name="context"/> on every call is the value's place (the table, the column and the row's id, say): it is
/// bound into the cipher text, so a protected value copied to another row or column does not open there. Neither the
/// value nor the context is ever written to a log line or put in an exception's message.
/// </para>
/// <para>
/// A value that cannot be opened is never answered with a guess: <see cref="RevealAsync"/> throws a
/// <see cref="FieldProtectionException"/> that says why (its key is not in the ring, its key cannot be read on this server,
/// or it was changed or moved), by key id only.
/// </para>
/// </remarks>
public interface IFieldProtector
{
    /// <summary>
    /// <paramref name="value"/> encrypted under the ring's current field key, bound to <paramref name="context"/>: a format
    /// byte, the key's id, a fresh nonce, the tag and the cipher text.
    /// </summary>
    Task<byte[]> ProtectAsync(ReadOnlyMemory<byte> value, string context, CancellationToken cancellationToken = default);

    /// <summary>The value <see cref="ProtectAsync"/> protected for <paramref name="context"/>, under whichever key of the ring it names.</summary>
    /// <exception cref="FieldProtectionException">It cannot be opened; the message says why and quotes nothing of it.</exception>
    Task<byte[]> RevealAsync(ReadOnlyMemory<byte> protectedValue, string context, CancellationToken cancellationToken = default);

    /// <summary>
    /// A keyed digest of <paramref name="value"/> for <paramref name="context"/>: HMAC-SHA-256 under the ring's digest key, as
    /// 64 lower-case hex characters. The same value and context always give the same digest, so two copies can be told to be
    /// the same without either being readable; unlike a plain hash it cannot be checked against a guess without the key.
    /// The digest key does not rotate with the field key: replacing it is a data step that recomputes every digest kept.
    /// </summary>
    Task<string> DigestAsync(ReadOnlyMemory<byte> value, string context, CancellationToken cancellationToken = default);

    /// <summary>True when <paramref name="protectedValue"/> was made with a key other than the current field key: a caller that rewrites it lazily re-protects it.</summary>
    Task<bool> NeedsNewKeyAsync(ReadOnlyMemory<byte> protectedValue, CancellationToken cancellationToken = default);
}

/// <summary>Why a protected value could not be opened (<see cref="FieldProtectionException.Reason"/>).</summary>
public enum FieldProtectionFailure
{
    /// <summary>Not a value this protector made: empty, or too short for its format.</summary>
    Malformed,

    /// <summary>It names a key the ring does not hold.</summary>
    KeyUnknown,

    /// <summary>It names a key the ring holds but this server cannot read (its Data Protection key is missing).</summary>
    KeyUnreadable,

    /// <summary>The key opened it and the check failed: the value was changed, or was moved from another place.</summary>
    NotAuthentic,

    /// <summary>
    /// Its first byte names a format this server does not know: a later version may have stored it (the server was rolled
    /// back), so it may open again once that version is back.
    /// </summary>
    FormatUnknown,
}

/// <summary>
/// A protected value that could not be opened (<see cref="IFieldProtector.RevealAsync"/>): fails closed and says why, naming
/// the key by id only. Nothing of the value or its context is in the message.
/// </summary>
public sealed class FieldProtectionException : Exception
{
    public FieldProtectionException(FieldProtectionFailure reason, Guid? keyId)
        : base(Describe(reason, keyId))
    {
        Reason = reason;
        KeyId = keyId;
    }

    public FieldProtectionFailure Reason { get; }

    /// <summary>The key the value names, when it could be read from it.</summary>
    public Guid? KeyId { get; }

    private static string Describe(FieldProtectionFailure reason, Guid? keyId) => reason switch
    {
        FieldProtectionFailure.Malformed => "The protected value is not one this server made: it cannot be opened.",
        FieldProtectionFailure.KeyUnknown =>
            $"The protected value names field key {keyId}, which is not in this installation's key ring: it cannot be opened.",
        FieldProtectionFailure.KeyUnreadable =>
            $"The protected value was made with field key {keyId}, which this server cannot read (its Data Protection key is missing): it cannot be opened until that key is back.",
        FieldProtectionFailure.NotAuthentic =>
            $"The protected value made with field key {keyId} failed its check: it was changed, or moved from where it was stored. It is not opened.",
        FieldProtectionFailure.FormatUnknown =>
            "The protected value is in a format this server does not know (a later version may have stored it): it cannot be opened here.",
        _ => "The protected value cannot be opened.",
    };
}
