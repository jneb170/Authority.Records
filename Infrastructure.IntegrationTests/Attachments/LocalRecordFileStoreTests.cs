using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Shared.Infrastructure.Attachments;

namespace Infrastructure.IntegrationTests.Attachments;

/// <summary>
/// The record file store on disk (roadmap 1.8, D14, A6): files under keys with no extension, a key that never holds part
/// of a file, an upload renamed into place from the buffer beside the store, keys that leave the store refused, listing by
/// prefix and age, the start-up clean-up of the buffer, and the scanner hook's default.
/// </summary>
public sealed class LocalRecordFileStoreTests : IDisposable
{
    private const string Key = "att/0123456789abcdef0123456789abcdef/fedcba9876543210fedcba9876543210/2026/12/00112233445566778899aabbccddeeff";

    private readonly string _contentRoot = Directory.CreateTempSubdirectory("record-file-store-tests-").FullName;
    private readonly RecordFileStorePaths _paths;
    private readonly LocalRecordFileStore _store;

    public LocalRecordFileStoreTests()
    {
        _paths = new RecordFileStorePaths(_contentRoot, Path.Combine("uploads", "attachments"));
        _store = new LocalRecordFileStore(_paths);
    }

    [Fact]
    public async Task APutFile_IsReadBack_UnderItsKey_WithNoExtension()
    {
        var bytes = Bytes(5000);

        await _store.PutAsync(Key, new MemoryStream(bytes), CancellationToken.None);

        var path = Path.Combine(_paths.Root, Key.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path));
        Assert.Equal("", Path.GetExtension(path));
        Assert.Equal(bytes, await ReadAllAsync(Key));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            // Every directory the put made is its owner's alone.
            for (var directory = Path.GetDirectoryName(path)!; directory != _paths.Root; directory = Path.GetDirectoryName(directory)!)
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(directory));
        }
    }

    [Fact]
    public async Task TheDefaultRoot_IsAppData_AndTheBufferIsBesideIt()
    {
        var paths = new RecordFileStorePaths(_contentRoot, configuredPath: null);

        Assert.Equal(Path.Combine(_contentRoot, "App_Data", "attachments"), paths.Root);
        Assert.Equal(Path.Combine(_contentRoot, "App_Data", "incoming"), paths.Incoming);
        Assert.Equal(Path.Combine(_contentRoot, "uploads", "incoming"), _paths.Incoming);
    }

    [Fact]
    public void TheStore_CannotBeTheBuffer()
    {
        Assert.Throws<InvalidOperationException>(() => new RecordFileStorePaths(_contentRoot, "incoming"));
    }

    [Fact]
    public async Task APutToAKeyThatHoldsAFile_IsRefused_AndTheFileIsKept()
    {
        await _store.PutAsync(Key, new MemoryStream(Bytes(10)), CancellationToken.None);

        await Assert.ThrowsAsync<IOException>(() => _store.PutAsync(Key, new MemoryStream(Bytes(20)), CancellationToken.None));

        Assert.Equal(Bytes(10), await ReadAllAsync(Key));
        AssertNoTemporaryFiles();
    }

    [Fact]
    public async Task APutThatFails_LeavesNothingUnderTheKey()
    {
        await Assert.ThrowsAsync<IOException>(() => _store.PutAsync(Key, new FailingStream(failAfter: 100_000), CancellationToken.None));

        Assert.Null(await _store.OpenReadAsync(Key, CancellationToken.None));
        AssertNoTemporaryFiles();
    }

    [Fact]
    public async Task ABufferedUpload_IsRenamedIntoPlace_NotCopied()
    {
        var bytes = Bytes(300_000);
        var buffer = new LocalAttachmentUploadBuffer(_paths);
        await using var upload = await buffer.TryBufferAsync(new MemoryStream(bytes), "photo.jpg", 1_000_000, CancellationToken.None);
        var buffered = Assert.Single(Directory.GetFiles(_paths.Incoming));
        // A rename keeps a file's last-write time; a copy is a new file written now.
        var marked = new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(buffered, marked);

        await _store.PutAsync(Key, upload!.OpenContent(), CancellationToken.None);

        var stored = Path.Combine(_paths.Root, Key.Replace('/', Path.DirectorySeparatorChar));
        Assert.Empty(Directory.GetFiles(_paths.Incoming));
        Assert.Equal(marked, File.GetLastWriteTimeUtc(stored));
        Assert.Equal(bytes, await ReadAllAsync(Key));
        // The upload can still be read, and disposing it leaves the stored file alone.
        Assert.Equal(bytes, await ReadAllAsync(upload.OpenContent()));
        await upload.DisposeAsync();
        Assert.Equal(bytes, await ReadAllAsync(Key));
    }

    [Fact]
    public async Task AFileStreamOutsideTheBuffer_IsCopied_AndLeftWhereItWas()
    {
        var source = Path.Combine(_contentRoot, "legacy-export.pdf");
        await File.WriteAllBytesAsync(source, Bytes(1000));

        await using (var stream = new FileStream(source, FileMode.Open, FileAccess.Read))
            await _store.PutAsync(Key, stream, CancellationToken.None);

        Assert.True(File.Exists(source));
        Assert.Equal(Bytes(1000), await ReadAllAsync(Key));
    }

    [Fact]
    public async Task ABufferedUploadPutTwice_IsCopiedTheSecondTime()
    {
        var buffer = new LocalAttachmentUploadBuffer(_paths);
        await using var upload = await buffer.TryBufferAsync(new MemoryStream(Bytes(1000)), "photo.jpg", 10_000, CancellationToken.None);

        await _store.PutAsync(Key, upload!.OpenContent(), CancellationToken.None);
        await _store.PutAsync(Key + "0", upload.OpenContent(), CancellationToken.None);

        Assert.Equal(Bytes(1000), await ReadAllAsync(Key + "0"));
    }

    [Fact]
    public async Task Delete_RemovesTheFile_AndAMissingOneIsNothing()
    {
        await _store.PutAsync(Key, new MemoryStream(Bytes(10)), CancellationToken.None);

        await _store.DeleteAsync(Key, CancellationToken.None);
        await _store.DeleteAsync(Key, CancellationToken.None);

        Assert.Null(await _store.OpenReadAsync(Key, CancellationToken.None));
    }

    [Fact]
    public async Task AKeyWhoseDirectoryWasNeverMade_HoldsNothing_ToOpenDeleteOrMove()
    {
        const string never = "att/never/made/00112233445566778899aabbccddeeff";

        Assert.Null(await _store.OpenReadAsync(never, CancellationToken.None));
        await _store.DeleteAsync(never, CancellationToken.None);
        Assert.False(await _store.MoveAsync(never, Key, CancellationToken.None));
    }

    [Fact]
    public async Task Move_TakesAFileToAnotherKey()
    {
        await _store.PutAsync(Key, new MemoryStream(Bytes(10)), CancellationToken.None);

        Assert.True(await _store.MoveAsync(Key, "quarantine/" + Key, CancellationToken.None));
        Assert.False(await _store.MoveAsync(Key, "quarantine/other", CancellationToken.None));

        Assert.Null(await _store.OpenReadAsync(Key, CancellationToken.None));
        Assert.Equal(Bytes(10), await ReadAllAsync("quarantine/" + Key));
    }

    [Fact]
    public async Task Move_ToAKeyThatHoldsAFile_IsRefused()
    {
        await _store.PutAsync(Key, new MemoryStream(Bytes(10)), CancellationToken.None);
        await _store.PutAsync("quarantine/x", new MemoryStream(Bytes(20)), CancellationToken.None);

        await Assert.ThrowsAsync<IOException>(() => _store.MoveAsync(Key, "quarantine/x", CancellationToken.None));

        Assert.Equal(Bytes(10), await ReadAllAsync(Key));
        Assert.Equal(Bytes(20), await ReadAllAsync("quarantine/x"));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("att/../../outside")]
    [InlineData("att/./x")]
    [InlineData("/etc/passwd")]
    [InlineData("att//x")]
    [InlineData("att/x/")]
    [InlineData("att\\..\\..\\outside")]
    [InlineData("att/x.pdf ")]
    [InlineData("att/%2e%2e/x")]
    [InlineData("")]
    public async Task AKeyThatIsMalformedOrLeavesTheStore_IsRefused(string key)
    {
        var outside = Path.Combine(_contentRoot, "outside");
        await File.WriteAllBytesAsync(outside, Bytes(10));

        await Assert.ThrowsAsync<ArgumentException>(() => _store.PutAsync(key, new MemoryStream(Bytes(10)), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => _store.OpenReadAsync(key, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => _store.DeleteAsync(key, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => _store.MoveAsync(Key, key, CancellationToken.None));
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public async Task List_AnswersTheKeysOfAPrefix_OlderThanTheAge()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
        var store = new LocalRecordFileStore(_paths, clock);
        await store.PutAsync("att/j/a/2026/12/old", new MemoryStream(Bytes(1)), CancellationToken.None);
        await store.PutAsync("att/j/a/2026/12/new", new MemoryStream(Bytes(1)), CancellationToken.None);
        await store.PutAsync("att/j/b/2026/11/older", new MemoryStream(Bytes(1)), CancellationToken.None);
        await store.PutAsync("quarantine/att/j/a/2026/12/gone", new MemoryStream(Bytes(1)), CancellationToken.None);
        SetWritten("att/j/a/2026/12/old", clock.Now.AddHours(-25));
        SetWritten("att/j/a/2026/12/new", clock.Now.AddHours(-23));
        SetWritten("att/j/b/2026/11/older", clock.Now.AddDays(-30));
        SetWritten("quarantine/att/j/a/2026/12/gone", clock.Now.AddDays(-30));

        var att = await ListAsync(store, "att/", TimeSpan.FromHours(24));
        var agencyA = await ListAsync(store, "att/j/a", TimeSpan.FromHours(24));

        Assert.Equal(["att/j/a/2026/12/old", "att/j/b/2026/11/older"], att.Order(StringComparer.Ordinal));
        Assert.Equal(["att/j/a/2026/12/old"], agencyA);
        Assert.Empty(await ListAsync(store, "nothing/", TimeSpan.Zero));
        await Assert.ThrowsAsync<ArgumentException>(() => ListAsync(store, "../", TimeSpan.Zero));
    }

    [Fact]
    public async Task List_LeavesOutAFileGoneSinceTheFolderWasRead()
    {
        // As a put's temporary file is, once it has its name.
        for (var i = 0; i < 20; i++)
            await _store.PutAsync($"att/j/a/2026/12/file-{i}", new MemoryStream(Bytes(1)), CancellationToken.None);
        var listed = new List<string>();

        await foreach (var key in _store.ListOlderThanAsync("att/", TimeSpan.Zero, CancellationToken.None))
        {
            listed.Add(key);
            for (var i = 0; i < 20; i++)
                await _store.DeleteAsync($"att/j/a/2026/12/file-{i}", CancellationToken.None);
        }

        Assert.Single(listed);
    }

    [Fact]
    public async Task StartUp_DeletesBufferedFilesOlderThanADay_AndNothingElse()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
        Directory.CreateDirectory(_paths.Incoming);
        var stale = Path.Combine(_paths.Incoming, "upload-stale");
        var current = Path.Combine(_paths.Incoming, "upload-current");
        await File.WriteAllBytesAsync(stale, Bytes(10));
        await File.WriteAllBytesAsync(current, Bytes(10));
        File.SetLastWriteTimeUtc(stale, clock.Now.UtcDateTime.AddHours(-25));
        File.SetLastWriteTimeUtc(current, clock.Now.UtcDateTime.AddHours(-23));
        await _store.PutAsync(Key, new MemoryStream(Bytes(10)), CancellationToken.None);
        SetWritten(Key, clock.Now.AddDays(-400));

        await new AttachmentIncomingCleanup(_paths, NullLogger<AttachmentIncomingCleanup>.Instance, clock).StartAsync(CancellationToken.None);

        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(current));
        Assert.NotNull(await _store.OpenReadAsync(Key, CancellationToken.None));
    }

    [Fact]
    public async Task StartUp_DeletesAnOutputLeftHalfMade_HoweverNew()
    {
        // A filing packet's ZIP (D26) holds a copy of a case's files, which must not outlive the process that made it.
        Directory.CreateDirectory(_paths.Incoming);
        var output = Path.Combine(_paths.Incoming, "output-left");
        var upload = Path.Combine(_paths.Incoming, "upload-current");
        await File.WriteAllBytesAsync(output, Bytes(10));
        await File.WriteAllBytesAsync(upload, Bytes(10));

        await new AttachmentIncomingCleanup(_paths, NullLogger<AttachmentIncomingCleanup>.Instance).StartAsync(CancellationToken.None);

        Assert.False(File.Exists(output));
        Assert.True(File.Exists(upload));
    }

    [Fact]
    public async Task StartUp_WithNoBufferYet_DoesNothing()
    {
        await new AttachmentIncomingCleanup(_paths, NullLogger<AttachmentIncomingCleanup>.Instance).StartAsync(CancellationToken.None);

        Assert.False(Directory.Exists(_paths.Incoming));
    }

    [Fact]
    public async Task TheDefaultScanner_ScansNothing_AndSaysSo()
    {
        Assert.Equal(AttachmentScanVerdict.NotScanned, await new NoAttachmentScanner().ScanAsync(new MemoryStream(Bytes(10)), CancellationToken.None));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("None", true)]
    [InlineData(" none ", true)]
    [InlineData("ClamAV", false)]
    public void OnlyNoScanner_IsAKnownScanner_UntilOneIsBuilt(string? scanner, bool known)
    {
        Assert.Equal(known, RecordFileStoreOptions.HasKnownScanner(new RecordFileStoreOptions { Scanner = scanner }));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(100, true)]
    [InlineData(0, false)]
    [InlineData(101, false)]
    public void TheHostUploadLimit_IsOneTo100Megabytes(int megabytes, bool valid)
    {
        Assert.Equal(valid, AttachmentUploadOptions.IsValid(new AttachmentUploadOptions { MaxUploadMegabytes = megabytes }));
        Assert.Equal(100L * 1024 * 1024, new AttachmentUploadOptions().MaxUploadBytes);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(64, true)]
    [InlineData(0, false)]
    [InlineData(65, false)]
    public void TheHostsUploadsAtOnce_AreOneTo64(int uploads, bool valid)
    {
        Assert.Equal(valid, AttachmentUploadOptions.IsValid(new AttachmentUploadOptions { MaxConcurrentUploads = uploads }));
        Assert.Equal(8, new AttachmentUploadOptions().MaxConcurrentUploads);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(7200, true)]
    [InlineData(0, false)]
    [InlineData(7201, false)]
    public void TheHostsUploadTimeout_IsOneSecondToTwoHours(int seconds, bool valid)
    {
        Assert.Equal(valid, AttachmentUploadOptions.IsValid(new AttachmentUploadOptions { UploadTimeoutSeconds = seconds }));
        Assert.Equal(TimeSpan.FromMinutes(15), new AttachmentUploadOptions().UploadTimeout);
    }

    public void Dispose() => Directory.Delete(_contentRoot, recursive: true);

    private void SetWritten(string key, DateTimeOffset when) =>
        File.SetLastWriteTimeUtc(Path.Combine(_paths.Root, key.Replace('/', Path.DirectorySeparatorChar)), when.UtcDateTime);

    private void AssertNoTemporaryFiles() =>
        Assert.Empty(Directory.Exists(_paths.Root)
            ? Directory.GetFiles(_paths.Root, ".put-*", SearchOption.AllDirectories)
            : []);

    private static async Task<List<string>> ListAsync(IRecordFileStore store, string prefix, TimeSpan age)
    {
        var keys = new List<string>();
        await foreach (var key in store.ListOlderThanAsync(prefix, age, CancellationToken.None))
            keys.Add(key);
        return keys;
    }

    private async Task<byte[]?> ReadAllAsync(string key)
    {
        await using var stream = await _store.OpenReadAsync(key, CancellationToken.None);
        return stream is null ? null : await ReadAllAsync(stream);
    }

    private static async Task<byte[]> ReadAllAsync(Stream stream)
    {
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        return copy.ToArray();
    }

    private static byte[] Bytes(int length)
    {
        var bytes = new byte[length];
        for (var i = 0; i < length; i++)
            bytes[i] = (byte)(i * 7 % 253);
        return bytes;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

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
                throw new IOException("The source went away.");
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
