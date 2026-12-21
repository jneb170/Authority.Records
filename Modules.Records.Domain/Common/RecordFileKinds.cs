namespace Modules.Records.Domain.Common;

/// <summary>
/// The kinds of file a record may hold (roadmap 1.8, D9) and the content types each is known by. The kind and the content
/// type are always the ones read from the file's own bytes (<c>RecordFileTypes</c>), never the client's word, so the
/// download extension here is the only one a file is ever served with: the original file name's is never used (D17).
/// </summary>
/// <remarks>
/// The first half of 1.8 (amendment A1) has the <see cref="Image"/> and <see cref="Pdf"/> kinds only; PR 2b adds
/// <c>OfficeDocument</c>, <c>Text</c> and <c>Audio</c> as further entries here and in <c>RecordFileTypes</c>.
/// </remarks>
public static class RecordFileKinds
{
    /// <summary>A photo or scan: JPEG, PNG, WebP, GIF, TIFF or HEIC.</summary>
    public const string Image = "Image";

    /// <summary>A PDF without active content (D9, A8).</summary>
    public const string Pdf = "Pdf";

    /// <summary>Every kind, in the order a list of them is shown.</summary>
    public static readonly IReadOnlyList<string> All = [Image, Pdf];

    private static readonly IReadOnlyDictionary<string, (string Kind, string Extension, string Words)> ByContentType =
        new Dictionary<string, (string, string, string)>(StringComparer.Ordinal)
        {
            ["image/jpeg"] = (Image, "jpg", "JPEG image"),
            ["image/png"] = (Image, "png", "PNG image"),
            ["image/webp"] = (Image, "webp", "WebP image"),
            ["image/gif"] = (Image, "gif", "GIF image"),
            ["image/tiff"] = (Image, "tif", "TIFF image"),
            ["image/heic"] = (Image, "heic", "HEIC image"),
            ["image/heif"] = (Image, "heif", "HEIF image"),
            ["application/pdf"] = (Pdf, "pdf", "PDF"),
        };

    /// <summary>Every content type a file of some kind may have.</summary>
    public static IEnumerable<string> ContentTypes => ByContentType.Keys;

    public static bool IsSupported(string? kind) => kind is Image or Pdf;

    /// <summary>The kind a sniffed content type belongs to, or null for one no kind has.</summary>
    public static string? KindOf(string? contentType) =>
        contentType is not null && ByContentType.TryGetValue(contentType, out var entry) ? entry.Kind : null;

    /// <summary>
    /// The extension (without the dot) a file of this sniffed content type is downloaded with, or null for one no kind
    /// has: "jpg", "png", "webp", "gif", "tif", "heic", "heif" or "pdf".
    /// </summary>
    public static string? DownloadExtension(string? contentType) =>
        contentType is not null && ByContentType.TryGetValue(contentType, out var entry) ? entry.Extension : null;

    /// <summary>
    /// What a file is, in words, from its sniffed content type ("JPEG image", "PDF"), as the attachments section says it and
    /// the prints' attachment index prints it (roadmap 1.8, D25); its kind in words for a content type no kind has
    /// ("Image", "PDF"), and "File" for a kind with no words here, so a print never shows a code.
    /// </summary>
    public static string Describe(string? contentType, string? kind) =>
        contentType is not null && ByContentType.TryGetValue(contentType, out var entry) ? entry.Words
        : kind switch
        {
            Image => "Image",
            Pdf => "PDF",
            _ => "File",
        };
}
