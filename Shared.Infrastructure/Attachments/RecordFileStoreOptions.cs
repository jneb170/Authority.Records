using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Shared.Infrastructure.Attachments;

/// <summary>Host configuration of the record file store (roadmap 1.8, D14, D18): the <c>Attachments</c> section.</summary>
public sealed class RecordFileStoreOptions
{
    public const string SectionName = "Attachments";

    /// <summary>
    /// Directory the files are stored in, outside the web root (files are served only through the authorized routes).
    /// Relative paths are resolved against the content root. Defaults to <c>App_Data/attachments</c>; in the container,
    /// <c>/data/uploads/attachments</c> on the uploads volume (the <c>Dockerfile</c>). Uploads are buffered in
    /// <c>incoming</c> beside it, on the same volume (A6).
    /// </summary>
    public string? StoragePath { get; set; }

    /// <summary>
    /// The malware scanner (D18). Empty or <c>None</c>: no scanner, and every file is recorded as not scanned. No other
    /// value is known until 1.6I brings one, and the host refuses to start with one it does not know rather than
    /// pretend to scan.
    /// </summary>
    public string? Scanner { get; set; }

    public static bool HasKnownScanner(RecordFileStoreOptions options) =>
        string.IsNullOrWhiteSpace(options.Scanner) || string.Equals(options.Scanner.Trim(), "None", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Where the store and its upload buffer are, from <see cref="RecordFileStoreOptions.StoragePath"/>.</summary>
public sealed class RecordFileStorePaths
{
    public RecordFileStorePaths(IHostEnvironment environment, IOptions<RecordFileStoreOptions> options)
        : this(environment.ContentRootPath, options.Value.StoragePath)
    {
    }

    internal RecordFileStorePaths(string contentRoot, string? configuredPath)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(string.IsNullOrWhiteSpace(configuredPath)
            ? Path.Combine(contentRoot, "App_Data", "attachments")
            : Path.Combine(contentRoot, configuredPath)));
        var parent = Path.GetDirectoryName(Root)
            ?? throw new InvalidOperationException($"{RecordFileStoreOptions.SectionName}:StoragePath cannot be a file system's root.");
        Incoming = Path.Combine(parent, "incoming");
        // The buffer is emptied of day-old files at start-up: it must never be the store itself.
        if (string.Equals(Root, Incoming, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{RecordFileStoreOptions.SectionName}:StoragePath cannot be a directory named 'incoming'.");
    }

    /// <summary>The store's root directory.</summary>
    public string Root { get; }

    /// <summary>The upload buffer: <c>incoming</c> beside the root, so a stored upload is renamed, not copied (A6).</summary>
    public string Incoming { get; }
}
