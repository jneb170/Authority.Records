using System.Runtime.CompilerServices;
using Modules.Records.Application.Abstractions;

namespace Shared.Infrastructure.Attachments;

/// <summary>
/// The record file store on the local disk (roadmap 1.8, D14), under <see cref="RecordFileStorePaths.Root"/>: a key's
/// segments are directories and its last segment the file, with no extension. A put writes to a temporary name in the
/// key's directory and renames it into place, so a key never holds part of a file; an upload buffered in
/// <see cref="RecordFileStorePaths.Incoming"/> on the same volume is renamed rather than copied (A6). Files are created
/// readable by their owner only, and the directories it makes are its owner's alone (0700). Encryption at rest is the
/// platform's (open question 13), so files are written plain.
/// </summary>
public sealed class LocalRecordFileStore(RecordFileStorePaths paths, TimeProvider? time = null) : IRecordFileStore
{
    private const int CopyBufferBytes = 81920;
    private const string TemporaryPrefix = ".put-";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task PutAsync(string key, Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var target = Resolve(key);
        if (File.Exists(target))
            throw new IOException($"The key '{key}' already holds a file.");

        var directory = Path.GetDirectoryName(target)!;
        CreateOwnerOnlyDirectory(directory);
        var temporary = Path.Combine(directory, TemporaryPrefix + Guid.NewGuid().ToString("N"));
        try
        {
            if (!TryTakeBufferedUpload(content, temporary))
                await CopyAsync(content, temporary, cancellationToken);
            File.Move(temporary, target, overwrite: false);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken)
    {
        var path = Resolve(key);
        if (!File.Exists(path))
            return Task.FromResult<Stream?>(null);
        try
        {
            Stream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferBytes, useAsync: true);
            return Task.FromResult<Stream?>(stream);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return Task.FromResult<Stream?>(null);
        }
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        var path = Resolve(key);
        try
        {
            File.Delete(path);
        }
        catch (DirectoryNotFoundException)
        {
            // No directory, so no file: nothing to delete.
        }

        return Task.CompletedTask;
    }

    public Task<bool> MoveAsync(string key, string toKey, CancellationToken cancellationToken)
    {
        var source = Resolve(key);
        var target = Resolve(toKey);
        if (!File.Exists(source))
            return Task.FromResult(false);
        CreateOwnerOnlyDirectory(Path.GetDirectoryName(target)!);
        try
        {
            File.Move(source, target, overwrite: false);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return Task.FromResult(false);
        }

        return Task.FromResult(true);
    }

    public async IAsyncEnumerable<string> ListOlderThanAsync(
        string prefix,
        TimeSpan age,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        if (prefix.Length > 0 && !RecordFileKeys.IsWellFormedPrefix(prefix))
            throw new ArgumentException($"'{prefix}' is not a key prefix.", nameof(prefix));

        // The directory every key with this prefix is under: the prefix up to its last '/'.
        var lastSlash = prefix.LastIndexOf('/');
        var directory = lastSlash < 0 ? paths.Root : Path.Combine(paths.Root, prefix[..lastSlash].Replace('/', Path.DirectorySeparatorChar));
        if (!Directory.Exists(directory))
            yield break;

        var cutoff = _time.GetUtcNow().UtcDateTime - age;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false,
        };
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = Path.GetRelativePath(paths.Root, file.FullName).Replace(Path.DirectorySeparatorChar, '/');
            // A file gone since the folder was read, such as a put's temporary one, answers a date in 1601: it is not an old file.
            if (key.StartsWith(prefix, StringComparison.Ordinal) && file.LastWriteTimeUtc <= cutoff && file.Exists)
                yield return key;
        }

        await Task.CompletedTask;
    }

    /// <summary>
    /// An upload buffered by <see cref="LocalAttachmentUploadBuffer"/> is a read-only file stream, at its start, on a file
    /// in the buffer directory: that file is renamed to the temporary name instead of copied. Answers false (and the
    /// stream is copied) for anything else, or when the file is no longer there.
    /// </summary>
    private bool TryTakeBufferedUpload(Stream content, string temporary)
    {
        if (content is not FileStream { CanWrite: false } file || file.Position != 0)
            return false;
        var source = Path.GetFullPath(file.Name);
        if (!string.Equals(Path.GetDirectoryName(source), paths.Incoming, StringComparison.Ordinal) || !File.Exists(source))
            return false;
        try
        {
            File.Move(source, temporary, overwrite: false);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    private static async Task CopyAsync(Stream content, string temporary, CancellationToken cancellationToken)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Options = FileOptions.Asynchronous,
            BufferSize = CopyBufferBytes,
        };
        // Readable by the app's user only (0600), as the upload buffer's files are.
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        await using var file = new FileStream(temporary, options);
        await content.CopyToAsync(file, CopyBufferBytes, cancellationToken);
        await file.FlushAsync(cancellationToken);
        file.Flush(flushToDisk: true);
    }

    /// <summary>
    /// Creates a directory, and each missing parent, that the app's user alone can list and enter (0700): the mode given
    /// to <see cref="Directory.CreateDirectory(string, UnixFileMode)"/> reaches only the last directory it makes.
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

    /// <summary>The path of a key's file, refusing a malformed key or one that would leave the root.</summary>
    private string Resolve(string key)
    {
        if (!RecordFileKeys.IsWellFormed(key))
            throw new ArgumentException($"'{key}' is not a record file key.", nameof(key));
        var path = Path.GetFullPath(Path.Combine(paths.Root, key.Replace('/', Path.DirectorySeparatorChar)));
        var rootWithSeparator = paths.Root + Path.DirectorySeparatorChar;
        if (!path.StartsWith(rootWithSeparator, StringComparison.Ordinal))
            throw new ArgumentException($"The key '{key}' leaves the store.", nameof(key));
        return path;
    }
}

/// <summary>The shape of a record file key (<see cref="IRecordFileStore"/>).</summary>
internal static class RecordFileKeys
{
    /// <summary>'/'-separated segments of letters, digits, '.', '_' and '-', none of them "." or "..".</summary>
    public static bool IsWellFormed(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 400)
            return false;
        foreach (var segment in key.Split('/'))
        {
            if (!IsSegment(segment))
                return false;
        }

        return true;
    }

    /// <summary>A key's beginning: whole segments, the last of which may be cut short or empty (after a '/').</summary>
    public static bool IsWellFormedPrefix(string prefix)
    {
        if (prefix.Length > 400)
            return false;
        var segments = prefix.Split('/');
        for (var i = 0; i < segments.Length; i++)
        {
            var last = i == segments.Length - 1;
            if (last && segments[i].Length == 0)
                continue;
            if (!IsSegment(segments[i]))
                return false;
        }

        return true;
    }

    private static bool IsSegment(string segment) =>
        segment.Length is > 0 and <= 128
        && segment is not "." and not ".."
        && segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');
}
