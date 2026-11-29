namespace Modules.Records.Application.Mugshots;

/// <summary>
/// What a mugshot upload may be (1.25 PR 12b): a JPEG, PNG or WebP image of at most <see cref="MaxBytes"/>, whose bytes
/// begin as its declared type's do. The page's file input and the HTTP API's upload both hold to it, and the API refuses
/// a larger body before reading it.
/// </summary>
public static class MugshotImages
{
    /// <summary>The largest photo accepted: 5 MB.</summary>
    public const int MaxBytes = 5 * 1024 * 1024;

    public static readonly IReadOnlyList<string> ContentTypes = ["image/jpeg", "image/png", "image/webp"];

    /// <summary>
    /// The image type the bytes begin with (JPEG <c>FF D8 FF</c>, PNG's eight-byte signature, WebP's <c>RIFF....WEBP</c>), or
    /// null for anything else. A declared content type is the client's word; this is the file's.
    /// </summary>
    public static string? DetectContentType(ReadOnlySpan<byte> content)
    {
        if (content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
            return "image/jpeg";
        if (content.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
            return "image/png";
        if (content.Length >= 12 && content[..4].SequenceEqual("RIFF"u8) && content.Slice(8, 4).SequenceEqual("WEBP"u8))
            return "image/webp";
        return null;
    }
}
