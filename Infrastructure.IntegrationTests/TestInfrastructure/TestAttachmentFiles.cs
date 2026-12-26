using System.Runtime.CompilerServices;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// A record file store in memory (roadmap 1.8), for the request tests: what was stored under which key, a hook run before
/// each put so a test can make another upload win the record's next sequence first, and every stream handed out, so a test
/// can say a file was never opened, or was closed.
/// </summary>
public sealed class MemoryRecordFileStore : IRecordFileStore
{
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
    private readonly List<Stream> _opened = [];
    private readonly Lock _gate = new();

    /// <summary>Run before a put stores its file (with its key); a test's way to race the upload.</summary>
    public Func<string, Task>? BeforePut { get; set; }

    /// <summary>Run before a file is opened (with its key); a test's way to change something while files are being read.</summary>
    public Func<string, Task>? BeforeOpen { get; set; }

    /// <summary>Run before a move (with the key it moves to); a test's way to race the upload's second try.</summary>
    public Func<string, Task>? BeforeMove { get; set; }

    public IReadOnlyDictionary<string, byte[]> Files
    {
        get
        {
            lock (_gate)
                return new Dictionary<string, byte[]>(_files, StringComparer.Ordinal);
        }
    }

    /// <summary>When set and it returns an exception for a key, opening that file throws it (a file there but unreadable).</summary>
    public Func<string, Exception?>? FailOpen { get; set; }

    /// <summary>When set and it returns an exception for a key, deleting that file throws it (a file in use, a disk gone read-only).</summary>
    public Func<string, Exception?>? FailDelete { get; set; }

    /// <summary>Hand out streams that cannot seek, as an object store's download stream cannot.</summary>
    public bool ForwardOnly { get; set; }

    /// <summary>Hand out streams that open but fail on their first read, as a disk returning a read error does.</summary>
    public bool FailReads { get; set; }

    /// <summary>Every stream <see cref="OpenReadAsync"/> handed out, in order (a disposed one can no longer be read).</summary>
    public IReadOnlyList<Stream> Opened
    {
        get
        {
            lock (_gate)
                return [.. _opened];
        }
    }

    public async Task PutAsync(string key, Stream content, CancellationToken cancellationToken)
    {
        if (BeforePut is { } hook)
            await hook(key);
        using var copy = new MemoryStream();
        await content.CopyToAsync(copy, cancellationToken);
        lock (_gate)
            _files[key] = copy.ToArray();
    }

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken)
    {
        if (BeforeOpen is { } hook)
            await hook(key);
        if (FailOpen?.Invoke(key) is { } exception)
            throw exception;
        lock (_gate)
        {
            if (!_files.TryGetValue(key, out var bytes))
                return null;
            Stream stream = FailReads ? new FailingReadStream(bytes)
                : ForwardOnly ? new ForwardOnlyStream(bytes)
                : new MemoryStream(bytes, writable: false);
            _opened.Add(stream);
            return stream;
        }
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        if (FailDelete?.Invoke(key) is { } exception)
            throw exception;
        lock (_gate)
            _files.Remove(key);
        return Task.CompletedTask;
    }

    public async Task<bool> MoveAsync(string key, string toKey, CancellationToken cancellationToken)
    {
        if (BeforeMove is { } hook)
            await hook(toKey);
        lock (_gate)
        {
            if (_files.ContainsKey(key) && _files.ContainsKey(toKey))
                throw new IOException($"The key '{toKey}' already holds a file.");
            if (!_files.Remove(key, out var bytes))
                return false;
            _files[toKey] = bytes;
            return true;
        }
    }

    /// <summary>How long ago a file was written, by its key; every file is new until a test says otherwise.</summary>
    public Func<string, TimeSpan> AgeOf { get; set; } = _ => TimeSpan.Zero;

    public async IAsyncEnumerable<string> ListOlderThanAsync(
        string prefix, TimeSpan age, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask;
        foreach (var key in Files.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && AgeOf(k) >= age))
            yield return key;
    }
}

/// <summary>A seekable stream whose every read fails with an I/O error, closed once disposed.</summary>
public sealed class FailingReadStream(byte[] bytes) : MemoryStream(bytes, writable: false)
{
    public override int Read(byte[] buffer, int offset, int count) => throw new IOException("The device is not ready.");

    public override int Read(Span<byte> buffer) => throw new IOException("The device is not ready.");

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        Task.FromException<int>(new IOException("The device is not ready."));

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        ValueTask.FromException<int>(new IOException("The device is not ready."));
}

/// <summary>A stream that reads forward only and cannot seek, closed once disposed.</summary>
public sealed class ForwardOnlyStream(byte[] bytes) : Stream
{
    private readonly MemoryStream _inner = new(bytes, writable: false);

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _inner.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Uploads for the request tests: small files of each kind, buffered as the endpoint buffers them.</summary>
public sealed class TestUploads : IAsyncDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "attachment-tests-" + Guid.NewGuid().ToString("N"));
    private readonly List<AttachmentUpload> _uploads = [];

    /// <summary>A JPEG's signature and enough bytes after it: what the type check takes for an image.</summary>
    public static byte[] Jpeg(int length = 4_096)
    {
        var bytes = new byte[length];
        byte[] head = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00];
        head.CopyTo(bytes, 0);
        for (var i = head.Length; i < length; i++)
            bytes[i] = (byte)(i * 7 % 251);
        return bytes;
    }

    /// <summary>The smallest PDF the type check takes.</summary>
    public static byte[] Pdf() => "%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n"u8.ToArray();

    public async Task<AttachmentUpload> BufferAsync(byte[] content, string fileName = "photo.jpg")
    {
        var upload = await AttachmentUpload.TryBufferAsync(new MemoryStream(content), fileName, content.Length + 1L, _directory, CancellationToken.None)
                     ?? throw new InvalidOperationException("The test upload was refused by the buffer.");
        _uploads.Add(upload);
        return upload;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var upload in _uploads)
            await upload.DisposeAsync();
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }
}
