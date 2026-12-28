using System.Security.Cryptography;
using System.Text;
using Modules.Records.Application.Abstractions;

namespace Shared.Infrastructure.Security;

/// <summary>
/// The field protector (roadmap 1.6, D13 (a); built by 1G.0 PR 2, D30) over <see cref="FieldKeyRing"/>: AES-256-GCM with a
/// fresh 96-bit nonce per value and a 128-bit tag. The stored form is
/// <c>format (1 byte) | key id (16) | nonce (12) | tag (16) | cipher text</c>; the format byte, the key id and the caller's
/// context are the associated data, so neither the key id nor the place the value belongs to can be changed without the
/// check failing. Random nonces stay well inside AES-GCM's limit for one key at the volumes the engine stores. The field key
/// rotates through <see cref="FieldKeyRing.RotateAsync"/>, which nothing calls yet but the tests: roadmap 1.6 PR 3 decides
/// when it rotates and who does it.
/// </summary>
public sealed class FieldProtector(FieldKeyRing ring) : IFieldProtector
{
    /// <summary>The stored form's first byte. A later format gets a new value, and this one still opens.</summary>
    public const byte FormatV1 = 1;

    private const int KeyIdBytes = 16;
    private const int NonceBytes = 12;
    private const int HeaderBytes = 1 + KeyIdBytes;
    private const int Overhead = HeaderBytes + NonceBytes + FieldKeyRing.TagBytes;

    public async Task<byte[]> ProtectAsync(ReadOnlyMemory<byte> value, string context, CancellationToken cancellationToken = default)
    {
        RequireContext(context);
        var key = await ring.CurrentAsync(FieldKeyPurposes.Field, cancellationToken);

        var stored = new byte[Overhead + value.Length];
        stored[0] = FormatV1;
        if (!key.Id.TryWriteBytes(stored.AsSpan(1, KeyIdBytes)))
            throw new InvalidOperationException("The key id did not fit.");
        var nonce = stored.AsSpan(HeaderBytes, NonceBytes);
        RandomNumberGenerator.Fill(nonce);
        var tag = stored.AsSpan(HeaderBytes + NonceBytes, FieldKeyRing.TagBytes);
        var cipher = stored.AsSpan(Overhead);
        key.Encrypt(nonce, value.Span, cipher, tag, AssociatedData(stored.AsSpan(0, HeaderBytes), context));
        return stored;
    }

    public async Task<byte[]> RevealAsync(ReadOnlyMemory<byte> protectedValue, string context, CancellationToken cancellationToken = default)
    {
        RequireContext(context);
        var keyId = KeyIdOf(protectedValue.Span);

        var (state, key) = await ring.FindAsync(FieldKeyPurposes.Field, keyId, cancellationToken);
        if (state == FieldKeyState.Unknown)
            throw new FieldProtectionException(FieldProtectionFailure.KeyUnknown, keyId);
        if (state == FieldKeyState.Unreadable || key is null)
            throw new FieldProtectionException(FieldProtectionFailure.KeyUnreadable, keyId);

        var stored = protectedValue.Span;
        var plain = new byte[stored.Length - Overhead];
        try
        {
            key.Decrypt(
                stored.Slice(HeaderBytes, NonceBytes),
                stored[Overhead..],
                stored.Slice(HeaderBytes + NonceBytes, FieldKeyRing.TagBytes),
                plain,
                AssociatedData(stored[..HeaderBytes], context));
        }
        catch (CryptographicException)
        {
            // AesGcm clears the output when the tag does not match; nothing of the value is kept or quoted.
            throw new FieldProtectionException(FieldProtectionFailure.NotAuthentic, keyId);
        }
        return plain;
    }

    public async Task<string> DigestAsync(ReadOnlyMemory<byte> value, string context, CancellationToken cancellationToken = default)
    {
        RequireContext(context);
        var key = await ring.CurrentAsync(FieldKeyPurposes.Digest, cancellationToken);
        // The context's length first, so no context and value pair can be read as another (domain separation).
        return key.Digest(Encoding.UTF8.GetBytes(context), value.Span);
    }

    public async Task<bool> NeedsNewKeyAsync(ReadOnlyMemory<byte> protectedValue, CancellationToken cancellationToken = default)
    {
        var keyId = KeyIdOf(protectedValue.Span);
        return keyId != (await ring.CurrentAsync(FieldKeyPurposes.Field, cancellationToken)).Id;
    }

    /// <summary>
    /// The key id a stored value names. A format byte this server does not know is <see cref="FieldProtectionFailure.FormatUnknown"/>
    /// (a later version may have written it, and the previous image must still run beside it), not a forgery; a value too
    /// short for its format is <see cref="FieldProtectionFailure.Malformed"/>.
    /// </summary>
    private static Guid KeyIdOf(ReadOnlySpan<byte> stored)
    {
        if (stored.IsEmpty)
            throw new FieldProtectionException(FieldProtectionFailure.Malformed, null);
        if (stored[0] != FormatV1)
            throw new FieldProtectionException(FieldProtectionFailure.FormatUnknown, null);
        if (stored.Length < Overhead)
            throw new FieldProtectionException(FieldProtectionFailure.Malformed, null);
        return new Guid(stored.Slice(1, KeyIdBytes));
    }

    private static byte[] AssociatedData(ReadOnlySpan<byte> header, string context)
    {
        var contextBytes = Encoding.UTF8.GetBytes(context);
        var data = new byte[header.Length + contextBytes.Length];
        header.CopyTo(data);
        contextBytes.CopyTo(data, header.Length);
        return data;
    }

    private static void RequireContext(string context)
    {
        if (string.IsNullOrWhiteSpace(context))
            throw new ArgumentException("A protected value is bound to its place: give its context.", nameof(context));
    }
}
