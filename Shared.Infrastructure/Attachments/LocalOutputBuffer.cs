using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;

namespace Shared.Infrastructure.Attachments;

/// <summary>
/// Puts an output together in <see cref="RecordFileStorePaths.Incoming"/>, beside the uploads being buffered (roadmap 1.8, D26): a file
/// whose process stopped before it was deleted is cleared at the next start (<see cref="AttachmentIncomingCleanup"/>). One for the
/// host, since each output counts the room the others were promised and have not used yet.
/// </summary>
public sealed class LocalOutputBuffer : IOutputBuffer
{
    /// <summary>What an output's file is named with, so the start-up clean-up tells one from an upload.</summary>
    internal const string FilePrefix = "output-";

    /// <summary>What stays free whatever is put together: uploads, and on the demo's host the database, write to the same disk.</summary>
    internal const long ReservedBytes = 1024L * 1024 * 1024;

    private readonly RecordFileStorePaths _paths;
    private readonly Func<string, long> _freeBytes;

    /// <summary>The outputs not yet let go of, by path, each with the size it was promised.</summary>
    private readonly Dictionary<string, long> _open = [];

    public LocalOutputBuffer(RecordFileStorePaths paths)
        : this(paths, directory => new DriveInfo(directory).AvailableFreeSpace)
    {
    }

    internal LocalOutputBuffer(RecordFileStorePaths paths, Func<string, long> freeBytes)
    {
        _paths = paths;
        _freeBytes = freeBytes;
    }

    public Stream? TryCreate(long expectedBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(expectedBytes);
        OwnerOnlyFiles.CreateDirectory(_paths.Incoming);
        var path = Path.Combine(_paths.Incoming, $"{FilePrefix}{Guid.NewGuid():N}");
        lock (_open)
        {
            // What the others have written is off the free space already; what they have still to write is not.
            var promised = _open.Sum(o => Math.Max(0, o.Value - Written(o.Key)));
            if (_freeBytes(_paths.Incoming) - promised - expectedBytes < ReservedBytes)
                return null;
            _open.Add(path, expectedBytes);
        }

        try
        {
            return new OutputFile(path, LetGo);
        }
        catch
        {
            LetGo(path);
            throw;
        }
    }

    private static long Written(string path) => new FileInfo(path) is { Exists: true } file ? file.Length : 0;

    private void LetGo(string path)
    {
        lock (_open)
            _open.Remove(path);
    }

    /// <summary>The file behind an output, deleted as it is closed, which gives its room back.</summary>
    private sealed class OutputFile(string path, Action<string> closed)
        : FileStream(path, OwnerOnlyFiles.New(FileAccess.ReadWrite, deleteOnClose: true))
    {
        private readonly string _path = path;

        // Its room is given back even when the last write fails: the file is gone either way.
        protected override void Dispose(bool disposing)
        {
            try
            {
                base.Dispose(disposing);
            }
            finally
            {
                closed(_path);
            }
        }

        public override async ValueTask DisposeAsync()
        {
            try
            {
                await base.DisposeAsync();
            }
            finally
            {
                closed(_path);
            }
        }
    }
}
