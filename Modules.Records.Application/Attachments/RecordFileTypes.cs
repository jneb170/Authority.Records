using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// What a file a record may hold is, read from its own bytes (roadmap 1.8, D9): the declared content type and the file
/// name's extension are the client's word and are never read. Five kinds:
/// <list type="bullet">
/// <item><see cref="RecordFileKinds.Image"/>: JPEG (<c>FF D8 FF</c>), PNG (its eight-byte signature), WebP
/// (<c>RIFF....WEBP</c>), GIF (<c>GIF87a</c>, <c>GIF89a</c>), TIFF (<c>II*\0</c>, <c>MM\0*</c>) and HEIC (an ISO box
/// <c>ftyp</c> whose brand is <c>heic</c>, <c>heix</c> or <c>mif1</c>), by their signatures alone: the server never
/// decodes an image (D17);</item>
/// <item><see cref="RecordFileKinds.Pdf"/>: <c>%PDF-</c> at the start, and read in full for active content and encryption
/// (A8, <see cref="PdfActiveContentCheck"/>);</item>
/// <item><see cref="RecordFileKinds.OfficeDocument"/>: a ZIP that is a Word document or an Excel workbook, and read in full for
/// macros, embedded files and anything it takes from outside itself (<see cref="OfficeDocumentCheck"/>);</item>
/// <item><see cref="RecordFileKinds.Audio"/>: MP3, WAV, or an MP4 container with sound alone (<see cref="AudioFileCheck"/>);</item>
/// <item><see cref="RecordFileKinds.Text"/>: whatever has no signature and is plain UTF-8 text from start to end
/// (<see cref="TextFileCheck"/>).</item>
/// </list>
/// Any of them but a PDF with <c>%PDF-</c> in its first 1,024 bytes is refused: a PDF reader would open it as a PDF. Anything
/// else is refused, whatever it is called: SVG, HTML, XML, scripts, executables, archives, presentations, templates, older
/// Office files, video.
/// </summary>
public static class RecordFileTypes
{
    private const int SignatureBytes = 16;

    /// <summary>
    /// How far into a file a PDF reader looks for <c>%PDF-</c>: Acrobat, pdf.js and others open a file as a PDF when the
    /// header is anywhere in its first 1,024 bytes. A file of another kind holding it there is a polyglot that a browser or a
    /// download could open as a PDF the PDF check never read, so it is refused (security review of PR 2).
    /// </summary>
    private const int PdfHeaderWindow = 1024;

    /// <summary>The start of an OLE compound file: an older Office file, a newer one with a password, or an e-mail Outlook saved.</summary>
    internal static ReadOnlySpan<byte> OleSignature => [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    /// <summary>The start of a ZIP's first entry.</summary>
    internal static ReadOnlySpan<byte> ZipSignature => "PK\x03\x04"u8;

    /// <summary>
    /// Reads the file from its start (the stream must be seekable; it is left at an unspecified position) and answers its
    /// kind and content type, or why it is refused. Whether a kind is taken is the agency's setting: a PDF or an office
    /// document it does not take is not read any further, since reading one in full is the costly part.
    /// </summary>
    /// <param name="content">The file.</param>
    /// <param name="kinds">The <see cref="RecordFileKinds"/> codes the agency takes.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    public static async Task<RecordFileCheck> CheckAsync(Stream content, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(kinds);
        if (!content.CanSeek || !content.CanRead)
            throw new ArgumentException("The file must be a readable, seekable stream.", nameof(content));

        content.Position = 0;
        var buffer = new byte[PdfHeaderWindow];
        var headLength = await content.ReadAtLeastAsync(buffer, PdfHeaderWindow, throwOnEndOfStream: false, cancellationToken);
        if (headLength == 0)
            return RecordFileCheck.Refused(RecordFileRefusal.Empty);

        ReadOnlyMemory<byte> head = buffer.AsMemory(0, headLength);
        if (head.Span.StartsWith("%PDF-"u8))
            return kinds.Contains(RecordFileKinds.Pdf) ? await CheckPdfAsync(content, cancellationToken) : NotTaken(RecordFileKinds.Pdf);

        var check = await CheckOtherAsync(content, head, kinds, cancellationToken);
        if (check.IsAccepted && head.Span.IndexOf("%PDF-"u8) >= 0)
            return RecordFileCheck.Refused(RecordFileRefusal.NotARecordFile);
        return check.Kind is { } kind && !kinds.Contains(kind) ? NotTaken(kind) : check;

        static RecordFileCheck NotTaken(string kind) => RecordFileCheck.Refused(RecordFileRefusal.KindNotTaken, kind);
    }

    private static async Task<RecordFileCheck> CheckPdfAsync(Stream content, CancellationToken cancellationToken) =>
        await PdfActiveContentCheck.CheckAsync(content, cancellationToken) switch
        {
            PdfActiveContentCheck.Outcome.Clean => RecordFileCheck.Accepted(RecordFileKinds.Pdf, PdfContentType),
            PdfActiveContentCheck.Outcome.Encrypted => RecordFileCheck.Refused(RecordFileRefusal.PdfEncrypted, RecordFileKinds.Pdf),
            PdfActiveContentCheck.Outcome.ActiveContent => RecordFileCheck.Refused(RecordFileRefusal.PdfActiveContent, RecordFileKinds.Pdf),
            _ => RecordFileCheck.Refused(RecordFileRefusal.PdfUnreadable, RecordFileKinds.Pdf),
        };

    private static async Task<RecordFileCheck> CheckOtherAsync(
        Stream content, ReadOnlyMemory<byte> head, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken)
    {
        if (ImageContentType(head.Span[..Math.Min(head.Length, SignatureBytes)]) is { } imageType)
            return RecordFileCheck.Accepted(RecordFileKinds.Image, imageType);
        if (head.Span.StartsWith(OleSignature))
            return RecordFileCheck.Refused(RecordFileRefusal.OfficeOldFormat, RecordFileKinds.OfficeDocument);
        if (head.Span.StartsWith(ZipSignature))
            return CheckZip(content, head.Span, kinds, cancellationToken);
        if (await AudioFileCheck.ContentTypeAsync(content, head, cancellationToken) is { } audioType)
            return RecordFileCheck.Accepted(RecordFileKinds.Audio, audioType);
        return await TextFileCheck.CheckAsync(content, cancellationToken) switch
        {
            TextFileCheck.Outcome.Text => RecordFileCheck.Accepted(RecordFileKinds.Text, TextContentType),
            TextFileCheck.Outcome.OtherEncoding => RecordFileCheck.Refused(RecordFileRefusal.TextOtherEncoding, RecordFileKinds.Text),
            _ => RecordFileCheck.Refused(RecordFileRefusal.NotARecordFile),
        };
    }

    private static RecordFileCheck CheckZip(
        Stream content, ReadOnlySpan<byte> head, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken)
    {
        // An archive is no record file; an office document that can't be read is told so, and what to do about it.
        if (!LooksLikeOffice(head))
            return RecordFileCheck.Refused(RecordFileRefusal.NotARecordFile);
        if (!kinds.Contains(RecordFileKinds.OfficeDocument))
            return RecordFileCheck.Refused(RecordFileRefusal.KindNotTaken, RecordFileKinds.OfficeDocument);
        var outcome = OfficeDocumentCheck.Check(content, cancellationToken);
        return outcome.ContentType is { } type
            ? RecordFileCheck.Accepted(RecordFileKinds.OfficeDocument, type)
            : RecordFileCheck.Refused(outcome.Refusal, outcome.IsNotOffice ? null : RecordFileKinds.OfficeDocument);
    }

    /// <summary>
    /// Whether a ZIP's first kilobyte names a file or folder every office document has: the first entries' names stand there
    /// in plain bytes. An office document whose first entry is a large part of another name is taken for an archive.
    /// </summary>
    private static bool LooksLikeOffice(ReadOnlySpan<byte> head) =>
        head.IndexOf("[Content_Types].xml"u8) >= 0 || head.IndexOf("_rels/"u8) >= 0 || head.IndexOf("docProps/"u8) >= 0
        || head.IndexOf("word/"u8) >= 0 || head.IndexOf("xl/"u8) >= 0 || head.IndexOf("customXml/"u8) >= 0;

    /// <summary>The message a person is shown for a refusal: what is wrong and what to do.</summary>
    /// <param name="refusal">Why the file is refused.</param>
    /// <param name="kinds">The kinds the agency takes, for a file that is none of them.</param>
    public static string RefusalMessage(RecordFileRefusal refusal, IReadOnlyCollection<string> kinds) => refusal switch
    {
        RecordFileRefusal.Empty => EmptyMessage,
        RecordFileRefusal.NotARecordFile or RecordFileRefusal.KindNotTaken =>
            $"This kind of file can't be attached. This agency takes {InWords(kinds)}.",
        RecordFileRefusal.PdfActiveContent =>
            "This PDF holds scripts, embedded files or other active content, so it can't be attached. Print it to a new PDF and upload that.",
        RecordFileRefusal.PdfEncrypted =>
            "This PDF is password-protected or encrypted, so it can't be checked. Remove the protection and upload it again.",
        RecordFileRefusal.PdfUnreadable =>
            "This PDF can't be checked, so it can't be attached. Print it to a new PDF and upload that.",
        RecordFileRefusal.OfficeActiveContent =>
            "This document holds macros, embedded files (a chart's data is one) or other active content, so it can't be attached. Save it as a PDF and upload that.",
        RecordFileRefusal.OfficeOutsideContent =>
            "This document takes content from outside itself, such as a linked file or picture, a data connection or a template on a server, so it can't be attached. Save it as a PDF and upload that.",
        RecordFileRefusal.OfficeUnreadable =>
            "This document can't be checked, so it can't be attached. Open it, save it as a new document or a PDF, and upload that.",
        RecordFileRefusal.OfficeOldFormat =>
            "This is an older Office file, or one with a password, so it can't be checked. Open it, remove any password, save it as a .docx or .xlsx file or a PDF, and upload that.",
        RecordFileRefusal.TextOtherEncoding =>
            "This text file is not in UTF-8, so it can't be attached. Open it in Notepad, choose Save as with the encoding UTF-8, and upload that.",
        _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, null),
    };

    public const string EmptyMessage = "The file is empty.";

    private static string InWords(IReadOnlyCollection<string> kinds)
    {
        var words = RecordFileKinds.All.Where(kinds.Contains).Select(k => k switch
        {
            RecordFileKinds.Image => "photos (JPEG, PNG, WebP, GIF, TIFF or HEIC)",
            RecordFileKinds.Pdf => "PDFs",
            RecordFileKinds.OfficeDocument => "Word and Excel documents (.docx or .xlsx)",
            RecordFileKinds.Text => "plain text files",
            RecordFileKinds.Audio => "sound recordings (MP3, WAV or M4A)",
            _ => throw new ArgumentOutOfRangeException(nameof(kinds), k, null),
        }).ToList();
        return words.Count < 2 ? string.Concat(words) : $"{string.Join(", ", words.SkipLast(1))} and {words[^1]}";
    }

    private const string PdfContentType = "application/pdf";
    private const string TextContentType = "text/plain";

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

    /// <summary>A kind a record may hold that the agency does not take; the file was not read any further.</summary>
    KindNotTaken,

    /// <summary>A PDF that names a script, a launch action, an embedded file or rich media (D9, A8).</summary>
    PdfActiveContent,

    /// <summary>An encrypted or password-protected PDF, which hides what it holds (A8, the ruling of 16 December).</summary>
    PdfEncrypted,

    /// <summary>A PDF whose object streams this check cannot read (an unknown filter, or past the inflation limits).</summary>
    PdfUnreadable,

    /// <summary>A Word or Excel file with macros, controls, add-ins, embedded files or a field or formula that runs a program (D9).</summary>
    OfficeActiveContent,

    /// <summary>A Word or Excel file that takes something from outside itself when it is opened, or links to a file (D9).</summary>
    OfficeOutsideContent,

    /// <summary>A Word or Excel file whose package or XML can't be read, can be read two ways, or is past D9's limits.</summary>
    OfficeUnreadable,

    /// <summary>An OLE file: Office's formats before 2007, and any Office file with a password, which hides what it holds.</summary>
    OfficeOldFormat,

    /// <summary>Text in another encoding than UTF-8, which another program could read as something else.</summary>
    TextOtherEncoding,
}
