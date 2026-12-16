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

    private static readonly IReadOnlyDictionary<string, (string Kind, string Extension)> ByContentType =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["image/jpeg"] = (Image, "jpg"),
            ["image/png"] = (Image, "png"),
            ["image/webp"] = (Image, "webp"),
            ["image/gif"] = (Image, "gif"),
            ["image/tiff"] = (Image, "tif"),
            ["image/heic"] = (Image, "heic"),
            ["image/heif"] = (Image, "heif"),
            ["application/pdf"] = (Pdf, "pdf"),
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
}
