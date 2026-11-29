namespace Modules.Records.Application.Import;

/// <summary>
/// Operational limits of the legacy import (roadmap 3.2), bound from the <c>Import</c> configuration section. They
/// protect the host, so they are installation options, not agency settings.
/// </summary>
public sealed class ImportOptions
{
    public const string SectionName = "Import";

    /// <summary>The largest extract file accepted, in bytes. A larger table is sent as several files.</summary>
    public long MaxFileBytes { get; set; } = 1L * 1024 * 1024 * 1024;

    /// <summary>The most rows one file may hold.</summary>
    public long MaxRowsPerFile { get; set; } = 5_000_000;

    /// <summary>The most columns a file may have.</summary>
    public int MaxColumns { get; set; } = 512;

    /// <summary>The longest single field, in characters.</summary>
    public int MaxFieldLength { get; set; } = 1_048_576;

    /// <summary>How many staged rows are written per save.</summary>
    public int StagingBatchSize { get; set; } = 500;

    /// <summary>
    /// How long a file may sit in <c>Staging</c> with no progress before it counts as abandoned (the process stopped
    /// while staging it) and can be removed.
    /// </summary>
    public TimeSpan StagingAbandonedAfter { get; set; } = TimeSpan.FromMinutes(10);
}
