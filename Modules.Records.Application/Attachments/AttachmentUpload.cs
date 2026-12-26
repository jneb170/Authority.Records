using System.Security.Cryptography;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// An uploaded file, buffered to a temporary file of its own (roadmap 1.8, D20 and A6): its length and SHA-256, taken while
/// it was buffered, the name the client declared, and the bytes as a seekable, read-only stream. A command carries this,
/// never a <c>byte[]</c>, so a 100 MB upload is never held in memory. Disposing it deletes the temporary file.
/// </summary>
/// <remarks>
/// The bytes are reached through <see cref="OpenContent"/>, a method rather than a property, so nothing that walks a
/// request's properties (the audit criteria, the demo's size check) ever touches or reads them.
/// </remarks>
public sealed class AttachmentUpload : IDisposable, IAsyncDisposable
{
    private const int CopyBufferBytes = 81920;

    private readonly FileStream _content;
    private readonly string _path;

    private AttachmentUpload(FileStream content, string path, long length, string sha256, string declaredFileName)
    {
        _content = content;
        _path = path;
        Length = length;
        Sha256 = sha256;
        DeclaredFileName = declaredFileName;
    }

    /// <summary>The file's length in bytes.</summary>
    public long Length { get; }

    /// <summary>The file's SHA-256, 64 lower-case hexadecimal digits (D16).</summary>
    public string Sha256 { get; }

    /// <summary>The file name the client declared, as given: the client's word, used for nothing but a label (D4, D17).</summary>
    public string DeclaredFileName { get; }

    /// <summary>
    /// The buffered bytes, positioned at the start: a seekable, read-only stream that stays open until this upload is
    /// disposed. Each call rewinds the same stream, so callers read it one after another and never dispose it.
    /// </summary>
    public Stream OpenContent()
    {
        _content.Position = 0;
        return _content;
    }

    private RecordFileCheck? _check;

    /// <summary>
    /// What the file's bytes are (<see cref="RecordFileTypes.CheckAsync"/>, D9), read once: the validator asks first and the
    /// handler takes the kind and content type it stores from the same answer, so a large PDF is read in full once. The
    /// buffered file never changes, so the answer holds for the life of the upload, unless it was only that the agency did
    /// not take the kind and its setting has changed since.
    /// </summary>
    /// <param name="kinds">The kinds the agency takes: a PDF or an office document is not read in full where its kind is not one.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    internal async Task<RecordFileCheck> CheckAsync(IReadOnlyCollection<string> kinds, CancellationToken cancellationToken)
    {
        if (_check is null || _check.Refusal == RecordFileRefusal.KindNotTaken && kinds.Contains(_check.Kind!))
            _check = await RecordFileTypes.CheckAsync(OpenContent(), kinds, cancellationToken);
        return _check;
    }

    /// <summary>
    /// Copies <paramref name="source"/>, from its current position, to a new file in <paramref name="directory"/>, hashing it
    /// on the way, and answers the upload, or null when the source holds more than <paramref name="maxBytes"/>. At most
    /// <paramref name="maxBytes"/> + 1 bytes are read from the source, and a refused or failed copy leaves no file behind.
    /// </summary>
    public static async Task<AttachmentUpload?> TryBufferAsync(
        Stream source,
        string declaredFileName,
        long maxBytes,
        string directory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(declaredFileName);
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        CreateOwnerOnlyDirectory(Path.GetFullPath(directory));
        var path = Path.Combine(Path.GetFullPath(directory), $"upload-{Guid.NewGuid():N}");
        var completed = false;
        try
        {
            long length = 0;
            string sha256;
            await using (var file = new FileStream(path, NewOwnerOnlyFile()))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[CopyBufferBytes];
                while (true)
                {
                    // Never ask for more than one byte past the limit, so an endless source is read no further than that.
                    var remaining = maxBytes - length;
                    var want = remaining >= buffer.Length ? buffer.Length : (int)remaining + 1;
                    var read = await source.ReadAsync(buffer.AsMemory(0, want), cancellationToken);
                    if (read == 0)
                        break;
                    length += read;
                    if (length > maxBytes)
                        return null;
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }

                await file.FlushAsync(cancellationToken);
                // On the disk before anything records the file as stored.
                file.Flush(flushToDisk: true);
                sha256 = Convert.ToHexStringLower(hash.GetHashAndReset());
            }

            var content = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                // Delete: the store may rename the file into place while this stream is open (A6).
                Share = FileShare.Read | FileShare.Delete,
                Options = FileOptions.Asynchronous,
                BufferSize = CopyBufferBytes,
            });
            completed = true;
            return new AttachmentUpload(content, path, length, sha256, declaredFileName);
        }
        finally
        {
            if (!completed)
                TryDelete(path);
        }
    }

    public void Dispose()
    {
        _content.Dispose();
        TryDelete(_path);
    }

    public async ValueTask DisposeAsync()
    {
        await _content.DisposeAsync();
        TryDelete(_path);
    }

    /// <summary>
    /// Creates the buffer's directory, and each missing parent, that the app's user alone can list and enter (0700): the
    /// mode given to <see cref="Directory.CreateDirectory(string, UnixFileMode)"/> reaches only the last directory it makes.
    /// </summary>
    private static void CreateOwnerOnlyDirectory(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
            return;
        }

        if (Directory.Exists(directory))
            return;
        if (Path.GetDirectoryName(directory) is { } parent)
            CreateOwnerOnlyDirectory(parent);
        Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>
    /// Options for a new file only its owner may read (0600 outside Windows): an upload is criminal justice information
    /// before anything has checked it.
    /// </summary>
    private static FileStreamOptions NewOwnerOnlyFile()
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous,
            BufferSize = CopyBufferBytes,
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return options;
    }

    private static void TryDelete(string path)
    {
        try
        {
            // Nothing there once the store renamed the file into place (A6).
            File.Delete(path);
        }
        catch (IOException)
        {
            // Left for the start-up clean-up of the buffer directory (A6).
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
