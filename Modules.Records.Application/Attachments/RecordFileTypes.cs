using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// What a file a record may hold is, read from its own bytes (roadmap 1.8, D9): the declared content type and the file
/// name's extension are the client's word and are never read. The first half of 1.8 knows two kinds (amendment A1):
/// <list type="bullet">
/// <item><see cref="RecordFileKinds.Image"/>: JPEG (<c>FF D8 FF</c>), PNG (its eight-byte signature), WebP
/// (<c>RIFF....WEBP</c>), GIF (<c>GIF87a</c>, <c>GIF89a</c>), TIFF (<c>II*\0</c>, <c>MM\0*</c>) and HEIC (an ISO box
/// <c>ftyp</c> whose brand is <c>heic</c>, <c>heix</c> or <c>mif1</c>), by their signatures alone: the server never
/// decodes an image (D17). An image with <c>%PDF-</c> in its first 1,024 bytes is refused: a PDF reader would open it
/// as a PDF;</item>
/// <item><see cref="RecordFileKinds.Pdf"/>: <c>%PDF-</c> at the start, and read in full for active content and encryption
/// (A8, <see cref="PdfActiveContentCheck"/>).</item>
/// </list>
/// Anything else is refused, whatever it is called: SVG, HTML, XML, scripts, executables, archives, office documents
/// (until PR 2b adds their kind), video. Whether a kind is enabled is the agency's setting, which the caller checks.
/// </summary>
public static class RecordFileTypes
{
    private const int SignatureBytes = 16;

    /// <summary>
    /// How far into a file a PDF reader looks for <c>%PDF-</c>: Acrobat, pdf.js and others open a file as a PDF when the
    /// header is anywhere in its first 1,024 bytes. An image holding it there is a polyglot that a browser or a download
    /// could open as a PDF the PDF check never read, so it is refused (security review of PR 2).
    /// </summary>
    private const int PdfHeaderWindow = 1024;

    /// <summary>
    /// Reads the file from its start (the stream must be seekable; it is left at an unspecified position) and answers its
    /// kind and content type, or why it is refused.
    /// </summary>
    public static async Task<RecordFileCheck> CheckAsync(Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!content.CanSeek || !content.CanRead)
            throw new ArgumentException("The file must be a readable, seekable stream.", nameof(content));

        content.Position = 0;
        var head = new byte[PdfHeaderWindow];
        var headLength = await content.ReadAtLeastAsync(head, PdfHeaderWindow, throwOnEndOfStream: false, cancellationToken);
        if (headLength == 0)
            return RecordFileCheck.Refused(RecordFileRefusal.Empty);

        var signature = head.AsSpan(0, Math.Min(headLength, SignatureBytes));
        if (ImageContentType(signature) is { } imageType)
        {
            return head.AsSpan(0, headLength).IndexOf("%PDF-"u8) >= 0
                ? RecordFileCheck.Refused(RecordFileRefusal.NotARecordFile)
                : RecordFileCheck.Accepted(RecordFileKinds.Image, imageType);
        }

        if (signature.StartsWith("%PDF-"u8))
        {
            return await PdfActiveContentCheck.CheckAsync(content, cancellationToken) switch
            {
                PdfActiveContentCheck.Outcome.Clean => RecordFileCheck.Accepted(RecordFileKinds.Pdf, PdfContentType),
                PdfActiveContentCheck.Outcome.Encrypted => RecordFileCheck.Refused(RecordFileRefusal.PdfEncrypted, RecordFileKinds.Pdf),
                PdfActiveContentCheck.Outcome.ActiveContent => RecordFileCheck.Refused(RecordFileRefusal.PdfActiveContent, RecordFileKinds.Pdf),
                _ => RecordFileCheck.Refused(RecordFileRefusal.PdfUnreadable, RecordFileKinds.Pdf),
            };
        }

        return RecordFileCheck.Refused(RecordFileRefusal.NotARecordFile);
    }

    /// <summary>The message a person is shown for a refusal: what is wrong and what to do.</summary>
    public static string RefusalMessage(RecordFileRefusal refusal) => refusal switch
    {
        RecordFileRefusal.Empty => "The file is empty.",
        RecordFileRefusal.NotARecordFile =>
            "This kind of file can't be attached. Attach a photo (JPEG, PNG, WebP, GIF, TIFF or HEIC) or a PDF.",
        RecordFileRefusal.PdfActiveContent =>
            "This PDF holds scripts, embedded files or other active content, so it can't be attached. Print it to a new PDF and upload that.",
        RecordFileRefusal.PdfEncrypted =>
            "This PDF is password-protected or encrypted, so it can't be checked. Remove the protection and upload it again.",
        RecordFileRefusal.PdfUnreadable =>
            "This PDF can't be checked, so it can't be attached. Print it to a new PDF and upload that.",
        _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, null),
    };

    private const string PdfContentType = "application/pdf";

    /// <summary>The image type a file's first bytes are the signature of, or null.</summary>
    internal static string? ImageContentType(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
            return "image/jpeg";
        if (head.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
            return "image/png";
        if (head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head.Slice(8, 4).SequenceEqual("WEBP"u8))
            return "image/webp";
        if (head.StartsWith("GIF87a"u8) || head.StartsWith("GIF89a"u8))
            return "image/gif";
        if (head.StartsWith("II*\0"u8) || head.StartsWith("MM\0*"u8))
            return "image/tiff";
        if (head.Length >= 12 && head.Slice(4, 4).SequenceEqual("ftyp"u8))
        {
            var brand = head.Slice(8, 4);
            if (brand.SequenceEqual("heic"u8) || brand.SequenceEqual("heix"u8))
                return "image/heic";
            if (brand.SequenceEqual("mif1"u8))
                return "image/heif";
        }

        return null;
    }
}

/// <summary>
/// What <see cref="RecordFileTypes.CheckAsync"/> answered: the kind and the content type read from the bytes, or why the
/// file is refused (with its kind, where the bytes said what it is, so a caller can say "PDFs are not enabled" first).
/// </summary>
public sealed record RecordFileCheck(string? Kind, string? ContentType, RecordFileRefusal Refusal)
{
    public bool IsAccepted => Refusal == RecordFileRefusal.None;

    internal static RecordFileCheck Accepted(string kind, string contentType) => new(kind, contentType, RecordFileRefusal.None);

    internal static RecordFileCheck Refused(RecordFileRefusal refusal, string? kind = null) => new(kind, null, refusal);
}

/// <summary>Why a file is refused (<see cref="RecordFileTypes.RefusalMessage"/> says it to a person).</summary>
public enum RecordFileRefusal
{
    None,

    /// <summary>No bytes at all.</summary>
    Empty,

    /// <summary>Not a kind a record may hold, whatever its name or declared type.</summary>
    NotARecordFile,

    /// <summary>A PDF that names a script, a launch action, an embedded file or rich media (D9, A8).</summary>
    PdfActiveContent,

    /// <summary>An encrypted or password-protected PDF, which hides what it holds (A8, the ruling of 16 December).</summary>
    PdfEncrypted,

    /// <summary>A PDF whose object streams this check cannot read (an unknown filter, or past the inflation limits).</summary>
    PdfUnreadable,
}
