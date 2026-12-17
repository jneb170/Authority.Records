using System.Security.Cryptography;
using Modules.Records.Application.Attachments;

namespace Modules.Records.Application.Tests.Attachments;

/// <summary>
/// The upload buffer and the read-side hash (roadmap 1.8, D16, D20, A6, A7): a file is hashed while it is buffered, a
/// source is read no further than one byte past the limit, nothing is left behind, and a stored file that no longer
/// matches its hash fails at the end of the read.
/// </summary>
public sealed class AttachmentUploadTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("attachment-upload-tests-").FullName;

    [Fact]
    public async Task Buffering_HashesTheFile_AndKeepsItReadable()
    {
        var bytes = Bytes(200_000);

        await using var upload = await BufferAsync(new MemoryStream(bytes), maxBytes: 1_000_000);

        Assert.NotNull(upload);
        Assert.Equal(bytes.Length, upload.Length);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), upload.Sha256);
        Assert.Equal("statement.pdf", upload.DeclaredFileName);
        var content = upload.OpenContent();
        Assert.True(content.CanSeek);
        Assert.False(content.CanWrite);
        Assert.Equal(bytes, await ReadAllAsync(content));
        // Each reader starts at the beginning.
        Assert.Equal(bytes, await ReadAllAsync(upload.OpenContent()));
    }

    [Fact]
    public async Task AFileOfExactlyTheLimit_IsTaken_AndOneByteMore_IsNot()
    {
        await using var atLimit = await BufferAsync(new MemoryStream(Bytes(1000)), maxBytes: 1000);
        var overLimit = await BufferAsync(new MemoryStream(Bytes(1001)), maxBytes: 1000);

        Assert.NotNull(atLimit);
        Assert.Null(overLimit);
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task AnEndlessSource_IsReadOnlyToOneBytePastTheLimit()
    {
        var source = new EndlessStream();

        var upload = await BufferAsync(source, maxBytes: 300_000);

        Assert.Null(upload);
        Assert.Equal(300_001, source.BytesRead);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task TheLargestLimit_DoesNotOverflow()
    {
        await using var upload = await BufferAsync(new MemoryStream(Bytes(10)), maxBytes: long.MaxValue);

        Assert.Equal(10, upload!.Length);
    }

    [Fact]
    public async Task AnEmptySource_IsAnEmptyUpload()
    {
        await using var upload = await BufferAsync(new MemoryStream(), maxBytes: 10);

        Assert.Equal(0, upload!.Length);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData([])), upload.Sha256);
    }

    [Fact]
    public async Task ASourceThatFails_LeavesNoFile()
    {
        var source = new FailingStream(failAfter: 100_000);

        await Assert.ThrowsAsync<IOException>(() => BufferAsync(source, maxBytes: 1_000_000));

        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task ACancelledUpload_LeavesNoFile()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AttachmentUpload.TryBufferAsync(new MemoryStream(Bytes(10)), "a.pdf", 100, _directory, cancelled.Token));

        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task Disposing_DeletesTheBufferedFile()
    {
        var upload = await BufferAsync(new MemoryStream(Bytes(10)), maxBytes: 100);
        Assert.Single(Directory.GetFiles(_directory));

        await upload!.DisposeAsync();

        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task TheBufferedFile_HasNoExtension_AndOnlyItsOwnerMayReadIt()
    {
        await using var upload = await BufferAsync(new MemoryStream(Bytes(10)), maxBytes: 100);

        var file = Assert.Single(Directory.GetFiles(_directory));
        Assert.Equal("", Path.GetExtension(file));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
    }

    [Fact]
    public async Task TheBuffersDirectory_AndEachParentItMakes_AreOnlyItsOwners()
    {
        var incoming = Path.Combine(_directory, "uploads", "incoming");

        await using var upload = await AttachmentUpload.TryBufferAsync(
            new MemoryStream(Bytes(10)), "a.pdf", 100, incoming, CancellationToken.None);

        Assert.NotNull(upload);
        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Assert.Equal(ownerOnly, File.GetUnixFileMode(incoming));
            Assert.Equal(ownerOnly, File.GetUnixFileMode(Path.GetDirectoryName(incoming)!));
        }
    }

    [Fact]
    public async Task TheHashStream_PassesAMatchingFileThrough()
    {
        var bytes = Bytes(100_000);
        await using var stream = new Sha256Stream(new MemoryStream(bytes), Convert.ToHexString(SHA256.HashData(bytes)));

        Assert.Equal(bytes, await ReadAllAsync(stream));
        // Reading again at the end answers nothing, and the file still matches.
        Assert.Equal(0, await stream.ReadAsync(new byte[10]));
    }

    [Fact]
    public async Task TheHashStream_FailsOnTheReadThatReachesTheEnd_OfAFileThatChanged()
    {
        var bytes = Bytes(100_000);
        var expected = Convert.ToHexStringLower(SHA256.HashData(bytes));
        bytes[50_000] ^= 0xFF;
        await using var stream = new Sha256Stream(new MemoryStream(bytes), expected);

        var buffer = new byte[4096];
        var read = 0;
        var failure = await Assert.ThrowsAsync<RecordFileIntegrityException>(async () =>
        {
            int count;
            while ((count = await stream.ReadAsync(buffer)) > 0)
                read += count;
        });

        // The file's end is known, so its last bytes are never handed over: the caller aborts the response there (D16).
        Assert.Equal(bytes.Length - (bytes.Length % buffer.Length), read);
        Assert.Equal(expected, failure.ExpectedSha256);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), failure.ActualSha256);
    }

    [Fact]
    public async Task TheHashStream_ChecksACallerThatReadsExactlyTheLength_AndNeverAsksAgain()
    {
        // A response with a Content-Length copies exactly that many bytes and stops.
        var bytes = Bytes(1000);
        await using var stream = new Sha256Stream(new MemoryStream(bytes), new string('0', 64));

        await Assert.ThrowsAsync<RecordFileIntegrityException>(async () => await stream.ReadAsync(new byte[stream.Length]));
    }

    [Fact]
    public async Task TheHashStream_OverAStreamThatCannotSeek_FailsAtItsEnd()
    {
        var bytes = Bytes(100_000);
        var expected = Convert.ToHexStringLower(SHA256.HashData(bytes));
        bytes[50_000] ^= 0xFF;
        await using var stream = new Sha256Stream(new NonSeekableStream(bytes), expected);

        var buffer = new byte[4096];
        var read = 0;
        await Assert.ThrowsAsync<RecordFileIntegrityException>(async () =>
        {
            int count;
            while ((count = await stream.ReadAsync(buffer)) > 0)
                read += count;
        });

        // Every byte went through before the end of the stream told.
        Assert.Equal(bytes.Length, read);
    }

    [Fact]
    public void TheHashStream_ChecksOnSynchronousReadsToo()
    {
        var bytes = Bytes(1000);
        using var stream = new Sha256Stream(new MemoryStream(bytes), new string('0', 64));

        Assert.Throws<RecordFileIntegrityException>(() => stream.CopyTo(Stream.Null));
    }

    [Fact]
    public async Task TheHashStream_DoesNotCheckAPartialRead_OrAnEmptyBuffer()
    {
        var bytes = Bytes(1000);
        await using var stream = new Sha256Stream(new MemoryStream(bytes), new string('0', 64));

        Assert.Equal(0, await stream.ReadAsync(Memory<byte>.Empty));
        Assert.Equal(100, await stream.ReadAsync(new byte[100]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1000)]
    [InlineData(81_920)]
    [InlineData(200_000)]
    public async Task TheVerifiedCopy_SendsAMatchingFileWhole(int length)
    {
        var bytes = Bytes(length);
        await using var stream = new Sha256Stream(new MemoryStream(bytes), Convert.ToHexStringLower(SHA256.HashData(bytes)));
        var sent = new MemoryStream();

        await stream.CopyVerifiedAsync(sent, bytes.Length, CancellationToken.None);

        Assert.Equal(bytes, sent.ToArray());
    }

    [Fact]
    public async Task TheVerifiedCopy_WritesNothingOfTheLastChunk_OfAFileThatChanged()
    {
        // The response was told the length, so with its last chunk held back the client never holds a complete file (D16).
        var bytes = Bytes(200_000);
        var expected = Convert.ToHexStringLower(SHA256.HashData(bytes));
        bytes[^1] ^= 0xFF;
        await using var stream = new Sha256Stream(new MemoryStream(bytes), expected);
        var sent = new MemoryStream();

        var failure = await Assert.ThrowsAsync<RecordFileIntegrityException>(() =>
            stream.CopyVerifiedAsync(sent, bytes.Length, CancellationToken.None));

        Assert.True(sent.Length < bytes.Length);
        Assert.Equal(bytes.AsSpan(0, (int)sent.Length).ToArray(), sent.ToArray());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), failure.ActualSha256);
    }

    [Fact]
    public async Task TheVerifiedCopy_OfASmallFileThatChanged_WritesNothing()
    {
        var bytes = Bytes(1000);
        var expected = Convert.ToHexStringLower(SHA256.HashData(bytes));
        bytes[0] ^= 0xFF;
        await using var stream = new Sha256Stream(new MemoryStream(bytes), expected);
        var sent = new MemoryStream();

        await Assert.ThrowsAsync<RecordFileIntegrityException>(() => stream.CopyVerifiedAsync(sent, bytes.Length, CancellationToken.None));

        Assert.Equal(0, sent.Length);
    }

    [Fact]
    public async Task TheVerifiedCopy_OfAFileThatGrew_SendsTheRecordedLength_WhenThoseBytesAreTheFile()
    {
        // Bytes appended after the check are not sent, and the recorded file is: the end of the stream alone would refuse it.
        var bytes = Bytes(100_000);
        var expected = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await using var stream = new Sha256Stream(new MemoryStream([.. bytes, .. Bytes(5000)]), expected);
        var sent = new MemoryStream();

        await stream.CopyVerifiedAsync(sent, bytes.Length, CancellationToken.None);

        Assert.Equal(bytes, sent.ToArray());
    }

    [Fact]
    public async Task TheVerifiedCopy_OfAFileThatShrank_Fails()
    {
        var bytes = Bytes(100_000);
        var expected = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await using var stream = new Sha256Stream(new MemoryStream(bytes[..90_000]), expected);
        var sent = new MemoryStream();

        await Assert.ThrowsAsync<RecordFileIntegrityException>(() => stream.CopyVerifiedAsync(sent, bytes.Length, CancellationToken.None));

        Assert.True(sent.Length < 90_000);
    }

    [Fact]
    public async Task TheVerifiedCopy_OverAStreamThatCannotSeek_HoldsBackTheLastChunk_OfAFileThatChanged()
    {
        var bytes = Bytes(200_000);
        var expected = Convert.ToHexStringLower(SHA256.HashData(bytes));
        bytes[^1] ^= 0xFF;
        await using var stream = new Sha256Stream(new NonSeekableStream(bytes), expected);
        var sent = new MemoryStream();

        await Assert.ThrowsAsync<RecordFileIntegrityException>(() => stream.CopyVerifiedAsync(sent, bytes.Length, CancellationToken.None));

        Assert.True(sent.Length < bytes.Length);
    }

    [Fact]
    public void TheHashStream_TakesOnlyAWellFormedHash()
    {
        Assert.Throws<ArgumentException>(() => new Sha256Stream(new MemoryStream(), "not a hash"));
        Assert.Throws<ArgumentException>(() => new Sha256Stream(new MemoryStream(), new string('g', 64)));
    }

    [Fact]
    public async Task RecordFileHashes_HashFromThePosition_AndCompareIgnoringCase()
    {
        var bytes = Bytes(5000);
        var hash = await RecordFileHashes.ComputeAsync(new MemoryStream(bytes), CancellationToken.None);

        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), hash);
        Assert.True(RecordFileHashes.AreEqual(hash, hash.ToUpperInvariant()));
        Assert.False(RecordFileHashes.AreEqual(hash, new string('0', 64)));
        Assert.False(RecordFileHashes.AreEqual(null, null));
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private Task<AttachmentUpload?> BufferAsync(Stream source, long maxBytes) =>
        AttachmentUpload.TryBufferAsync(source, "statement.pdf", maxBytes, _directory, CancellationToken.None);

    private static byte[] Bytes(int length)
    {
        var bytes = new byte[length];
        for (var i = 0; i < length; i++)
            bytes[i] = (byte)(i * 31 % 251);
        return bytes;
    }

    private static async Task<byte[]> ReadAllAsync(Stream stream)
    {
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        return copy.ToArray();
    }

    /// <summary>A stream whose end is known only when a read answers nothing (a network source).</summary>
    private sealed class NonSeekableStream(byte[] content) : MemoryStream(content)
    {
        public override bool CanSeek => false;
    }

    /// <summary>A source with no end, counting what was read from it.</summary>
    private sealed class EndlessStream : Stream
    {
        public long BytesRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            buffer.AsSpan(offset, count).Fill(0x41);
            BytesRead += count;
            return count;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A source whose connection drops part way.</summary>
    private sealed class FailingStream(int failAfter) : Stream
    {
        private int _read;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_read >= failAfter)
                throw new IOException("The client went away.");
            var take = Math.Min(count, failAfter - _read);
            buffer.AsSpan(offset, take).Fill(0x42);
            _read += take;
            return take;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
