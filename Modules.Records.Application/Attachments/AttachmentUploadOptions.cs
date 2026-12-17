namespace Modules.Records.Application.Attachments;

/// <summary>
/// The host's bounds on uploads (roadmap 1.8, A6): host configuration, <c>Attachments:MaxUploadMegabytes</c> and
/// <c>Attachments:MaxConcurrentUploads</c>, read from options and never from the database. The upload route refuses a body
/// past the first before any request runs, and an upload past the second at once; an agency's own limit
/// (<c>AttachmentMaxFileMegabytes</c>) and the demo's 2 MB are the validator's, within it.
/// </summary>
public sealed class AttachmentUploadOptions
{
    public const string SectionName = "Attachments";

    /// <summary>The most the host may be set to, which is also the most an agency's setting may be.</summary>
    public const int MaxUploadMegabytesCeiling = 100;

    /// <summary>The largest file the host accepts, in megabytes (1 to <see cref="MaxUploadMegabytesCeiling"/>).</summary>
    public int MaxUploadMegabytes { get; set; } = MaxUploadMegabytesCeiling;

    public long MaxUploadBytes => MaxUploadMegabytes * 1024L * 1024L;

    /// <summary>The most uploads that may be read at once, by every user together, while each user has at most two (A6).</summary>
    public const int MaxConcurrentUploadsCeiling = 64;

    /// <summary>
    /// How many uploads the host reads at once (1 to <see cref="MaxConcurrentUploadsCeiling"/>, 8 by default): every demo visitor
    /// has an account of their own, so the per-user bound alone does not bound the disk and the processor (A6).
    /// </summary>
    public int MaxConcurrentUploads { get; set; } = 8;

    public static bool IsValid(AttachmentUploadOptions options) =>
        options.MaxUploadMegabytes is >= 1 and <= MaxUploadMegabytesCeiling
        && options.MaxConcurrentUploads is >= 1 and <= MaxConcurrentUploadsCeiling;
}
