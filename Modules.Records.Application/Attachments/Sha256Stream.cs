using System.Security.Cryptography;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// The read-side check of roadmap 1.8's D16: a read-only pass-through stream that hashes every byte read through it and,
/// at the end of the stream, compares the SHA-256 with the one recorded when the file was stored, throwing
/// <see cref="RecordFileIntegrityException"/> on a mismatch (the response is aborted, so the client never holds a complete
/// wrong file as a good one). Where the inner stream can seek, its end is known, so the read that reaches it is checked
/// before its bytes are handed over: a caller copying exactly the file's length (a response with a Content-Length) never
/// asks for more. A file that grows after that check fails at its new end. It is the second guard: the handler hashes the whole stored file before the first byte is
/// sent (A7, <see cref="RecordFileHashes.ComputeAsync"/>), and this catches a file that changed between the two reads.
/// </summary>
public sealed class Sha256Stream : Stream
{
    private readonly Stream _inner;
    private readonly string _expectedSha256;
    private readonly bool _leaveOpen;
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

    /// <param name="inner">The stored file, read from its start.</param>
    /// <param name="expectedSha256">The SHA-256 recorded when the file was stored, in hexadecimal.</param>
    /// <param name="leaveOpen">True to leave <paramref name="inner"/> open when this stream is disposed.</param>
    public Sha256Stream(Stream inner, string expectedSha256, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(inner);
        if (!RecordFileHashes.IsWellFormed(expectedSha256))
            throw new ArgumentException("The expected SHA-256 must be 64 hexadecimal digits.", nameof(expectedSha256));
        if (!inner.CanRead)
            throw new ArgumentException("The stream must be readable.", nameof(inner));
        _inner = inner;
        _expectedSha256 = expectedSha256;
        _leaveOpen = leaveOpen;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;

    /// <summary>The inner stream's length, where it knows one (a response's Content-Length).</summary>
    public override long Length => _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty)
            return 0;
        var read = _inner.Read(buffer);
        return Account(buffer[..read]);
    }

    public override int ReadByte()
    {
        Span<byte> one = stackalloc byte[1];
        return Read(one) == 0 ? -1 : one[0];
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.IsEmpty)
            return 0;
        var read = await _inner.ReadAsync(buffer, cancellationToken);
        return Account(buffer.Span[..read]);
    }

    private int Account(ReadOnlySpan<byte> read)
    {
        if (read.Length > 0)
        {
            _hash.AppendData(read);
            if (_inner.CanSeek && _inner.Position >= _inner.Length)
                Verify();
            return read.Length;
        }

        // A read that returns nothing into a buffer with room is the end of the stream.
        Verify();
        return 0;
    }

    private void Verify()
    {
        var actual = Convert.ToHexStringLower(_hash.GetCurrentHash());
        if (!RecordFileHashes.AreEqual(actual, _expectedSha256))
            throw new RecordFileIntegrityException(_expectedSha256, actual);
    }

    private const int CopyBufferBytes = 81920;

    /// <summary>
    /// Copies exactly <paramref name="length"/> bytes, the length recorded with the hash, to <paramref name="destination"/>,
    /// and checks the bytes read against the expected SHA-256 before the last of them is written (roadmap 1.8, D16, PR 5): a
    /// destination that was told the length (a response with a Content-Length) never receives a complete wrong file. A
    /// mismatch, or a file that ends before <paramref name="length"/>, throws <see cref="RecordFileIntegrityException"/> with
    /// the last chunk unwritten. A file that grew after it was checked is served as its first <paramref name="length"/> bytes
    /// only when those are the file recorded, which the end-of-stream check alone would miss.
    /// </summary>
    public async Task CopyVerifiedAsync(Stream destination, long length, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        var buffer = new byte[(int)Math.Min(CopyBufferBytes, Math.Max(length, 1))];
        var remaining = length;
        if (remaining == 0)
            Verify();
        while (remaining > 0)
        {
            var read = await ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), cancellationToken);
            if (read == 0)
                throw new RecordFileIntegrityException(_expectedSha256, Convert.ToHexStringLower(_hash.GetCurrentHash()));
            remaining -= read;
            if (remaining == 0)
                Verify();
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hash.Dispose();
            if (!_leaveOpen)
                _inner.Dispose();
        }

        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        _hash.Dispose();
        if (!_leaveOpen)
            await _inner.DisposeAsync();
        await base.DisposeAsync();
    }
}

/// <summary>A stored file's bytes did not hash to the SHA-256 recorded when it was stored (roadmap 1.8, D16).</summary>
public sealed class RecordFileIntegrityException(string expectedSha256, string actualSha256)
    : IOException($"The stored file does not match its recorded SHA-256 (expected {expectedSha256}, read {actualSha256}).")
{
    public string ExpectedSha256 { get; } = expectedSha256;
    public string ActualSha256 { get; } = actualSha256;
}

/// <summary>SHA-256 of a stored file, as roadmap 1.8 records and checks it (D16, A7): 64 lower-case hexadecimal digits.</summary>
public static class RecordFileHashes
{
    /// <summary>Hashes the stream from its current position to its end.</summary>
    public static async Task<string> ComputeAsync(Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(content, cancellationToken));
    }

    /// <summary>64 hexadecimal digits, either case.</summary>
    public static bool IsWellFormed(string? sha256) =>
        sha256 is { Length: 64 } && sha256.All(char.IsAsciiHexDigit);

    /// <summary>Whether two hashes are the same, ignoring the case of the digits.</summary>
    public static bool AreEqual(string? a, string? b) =>
        IsWellFormed(a) && IsWellFormed(b) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
