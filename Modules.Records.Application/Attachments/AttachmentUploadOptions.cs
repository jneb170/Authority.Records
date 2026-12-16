namespace Modules.Records.Application.Attachments;

/// <summary>
/// The host's bound on an uploaded file (roadmap 1.8, A6): host configuration, <c>Attachments:MaxUploadMegabytes</c>,
/// read from options and never from the database. The upload route refuses a body past it before any request runs; an
/// agency's own limit (<c>AttachmentMaxFileMegabytes</c>) and the demo's 2 MB are the validator's, within it.
/// </summary>
public sealed class AttachmentUploadOptions
{
    public const string SectionName = "Attachments";

    /// <summary>The most the host may be set to, which is also the most an agency's setting may be.</summary>
    public const int MaxUploadMegabytesCeiling = 100;

    /// <summary>The largest file the host accepts, in megabytes (1 to <see cref="MaxUploadMegabytesCeiling"/>).</summary>
    public int MaxUploadMegabytes { get; set; } = MaxUploadMegabytesCeiling;

    public long MaxUploadBytes => MaxUploadMegabytes * 1024L * 1024L;

    public static bool IsValid(AttachmentUploadOptions options) =>
        options.MaxUploadMegabytes is >= 1 and <= MaxUploadMegabytesCeiling;
}
