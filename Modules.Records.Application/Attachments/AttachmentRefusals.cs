namespace Modules.Records.Application.Attachments;

/// <summary>
/// The file may name or show a protected victim, and the caller may not see it (roadmap 1.8, D12): its details, content,
/// download, edit, removal and restore are refused. The audit row is <c>Denied</c> with this type as its reason; the HTTP API
/// answers 404 (<see cref="Code"/>), as for a file that is not there, since the list already shows the file as withheld.
/// </summary>
public sealed class AttachmentWithheldException()
    : UnauthorizedAccessException("This file may name or show a protected victim, so it is withheld from you.")
{
    public const string Code = "attachment-withheld";
}

/// <summary>
/// The file is not served (roadmap 1.8, "Reads"): its scan has not said it is clean (D18: <c>Pending</c>, or any status not
/// known to be safe), or it is not a kind the browser may show inline (D17: the content route serves JPEG, PNG, WebP and GIF
/// only; every other kind is downloaded). "Not found" to the caller, as an id that does not exist; the audit row keeps
/// <see cref="Reason"/>.
/// </summary>
public sealed class AttachmentUnavailableException(string reason) : InvalidOperationException(AttachmentReads.NotFound)
{
    public const string Code = "attachment-unavailable";

    /// <summary>The scan has not said the file is clean.</summary>
    public const string NotScannedClean = "scan-not-clean";

    /// <summary>The content route was asked for a kind that is only downloaded.</summary>
    public const string NotInline = "not-inline";

    /// <summary>Why the file was not served: <see cref="NotScannedClean"/> or <see cref="NotInline"/>, a fixed code.</summary>
    public string Reason { get; } = reason;
}

/// <summary>
/// The stored file did not hash to the SHA-256 recorded when it was stored, was missing or could not be read (roadmap 1.8, D16
/// with A7): nothing of it was served, its <c>Integrity</c> row (seen by those who manage the audit log) and a critical log were
/// written (<see cref="AttachmentIntegrityAlarm"/>), and the request fails (500, <see cref="Code"/>).
/// </summary>
public sealed class AttachmentIntegrityException()
    : Exception("This file failed its integrity check, so it was not served. The failure was recorded in the audit log.")
{
    public const string Code = "attachment-integrity";
}

/// <summary>
/// The codes of an upload's or a restore's refusals that a client acts on (roadmap 1.8, "HTTP API"); the HTTP API answers each
/// with a status of its own, as <c>AddAttachmentValidator.TooLargeCode</c> (413).
/// </summary>
public static class AttachmentRefusalCodes
{
    /// <summary>
    /// The file's bytes are not a kind the agency takes: a kind its <c>AttachmentFileKinds</c> leaves out, or no kind a record
    /// file can be (D9), whatever its name or declared type. A validation failure with this error code (415 over HTTP).
    /// </summary>
    public const string KindNotAllowed = "attachment-kind-not-allowed";

    /// <summary>The record already holds the agency's <c>AttachmentMaxPerRecord</c> files (D6): a domain refusal (422 over HTTP).</summary>
    public const string LimitReached = "attachment-limit-reached";
}
