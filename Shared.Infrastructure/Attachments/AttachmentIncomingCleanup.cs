using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Shared.Infrastructure.Attachments;

/// <summary>
/// At start-up, deletes from the upload buffer whatever is older than a day (roadmap 1.8, A6), and every output that was being
/// put together (<see cref="LocalOutputBuffer"/>, D26) whatever its age: every request deletes its own file, so what is left is
/// from a process that stopped mid-request. An upload never accepted is not a record, and an output is a copy of files the
/// store holds, so the rule that no automatic step destroys a file (D31) reaches neither. An output does not wait a day: it can
/// hold every file of a case, those a court order takes among them. One another process is still sending is not lost by it,
/// since an open file is read to its end. A failure is logged, never fatal to start-up.
/// </summary>
public sealed class AttachmentIncomingCleanup(
    RecordFileStorePaths paths,
    ILogger<AttachmentIncomingCleanup> logger,
    TimeProvider? time = null) : IHostedService
{
    /// <summary>How old a buffered upload must be before start-up deletes it.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            var deleted = DeleteOldFiles();
            if (deleted > 0)
                logger.LogInformation("Deleted {Count} files a stopped process left in the upload buffer {Directory}.", deleted, paths.Incoming);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Could not clear old files from the upload buffer {Directory}.", paths.Incoming);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    internal int DeleteOldFiles()
    {
        if (!Directory.Exists(paths.Incoming))
            return 0;
        var cutoff = _time.GetUtcNow().UtcDateTime - MaxAge;
        var deleted = 0;
        // Only the buffer's own files, never a subdirectory's: the buffer writes none.
        foreach (var file in new DirectoryInfo(paths.Incoming).EnumerateFiles("*", new EnumerationOptions
                 {
                     RecurseSubdirectories = false,
                     AttributesToSkip = FileAttributes.ReparsePoint,
                 }))
        {
            if (file.LastWriteTimeUtc > cutoff && !file.Name.StartsWith(LocalOutputBuffer.FilePrefix, StringComparison.Ordinal))
                continue;
            try
            {
                file.Delete();
                deleted++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(exception, "Could not delete the leftover upload buffer file {File}.", file.Name);
            }
        }

        return deleted;
    }
}
