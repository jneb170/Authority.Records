namespace Modules.Records.UI.Api;

/// <summary>What a text body was refused for (<see cref="InterfaceFileBody.ReadTextAsync"/>).</summary>
internal enum TextBodyRefusal
{
    None = 0,
    TooLarge,
    Compressed,
    WrongType,
    TookTooLong,
}

/// <summary>
/// A text file sent as a request's whole body (roadmap 1G.0: a mapping's sample, an imported file, a message an outside system
/// hands in): checked from its headers before it is read (length, type, no encoding), then read into memory up to the limit, so
/// one byte more is a 413 whatever the headers said. What the text holds is the connector's to check.
/// </summary>
/// <remarks>
/// In memory, not in the attachment uploads' temporary files (roadmap 1.8), which are kept in clear until the upload ends: such
/// a file can hold a caller or criminal justice information, and what is stored of it is encrypted.
/// </remarks>
internal static class InterfaceFileBody
{
    /// <summary>The content types a file may be sent as.</summary>
    public static readonly IReadOnlyList<string> ContentTypes = ["text/csv", "text/plain", "application/json", "application/xml", "text/xml"];

    /// <summary>The file, or the refusal to answer with.</summary>
    /// <param name="noun">What the file is, in a refusal ("sample", "file").</param>
    /// <param name="tooLarge">The refusal of one over <paramref name="max"/> bytes.</param>
    /// <param name="allowed">How long the body has to arrive (<see cref="AttachmentUploadOptions.UploadTimeout"/>).</param>
    public static async Task<(byte[]? Content, IResult? Refused)> ReadAsync(
        HttpRequest http, int max, string noun, string tooLarge, TimeSpan allowed, CancellationToken ct)
    {
        var (content, refusal) = await ReadTextAsync(http, max, ContentTypes, allowed, ct);
        return (content, refusal switch
        {
            TextBodyRefusal.None => null,
            TextBodyRefusal.TooLarge =>
                ApiProblems.FileRefused(StatusCodes.Status413PayloadTooLarge, ApiProblems.TooLargeCode, "Too large", tooLarge),
            TextBodyRefusal.Compressed => ApiProblems.FileRefused(StatusCodes.Status415UnsupportedMediaType, ApiProblems.UnsupportedMediaTypeCode,
                "Unsupported media type", $"Send the {noun} as it is, not compressed."),
            TextBodyRefusal.TookTooLong => ApiProblems.UploadTimedOut(allowed),
            _ => ApiProblems.FileRefused(StatusCodes.Status415UnsupportedMediaType, ApiProblems.UnsupportedMediaTypeCode,
                "Unsupported media type", $"Send the {noun} as CSV, JSON or XML text (text/csv, application/json, application/xml)."),
        });
    }

    /// <summary>The body, or why it is refused.</summary>
    /// <param name="types">The media types taken, whatever parameters follow them.</param>
    /// <param name="allowed">
    /// How long the body has to arrive: a client sending slowly, by chance or to hold the host's places, gives its place back.
    /// </param>
    public static async Task<(byte[]? Content, TextBodyRefusal Refusal)> ReadTextAsync(
        HttpRequest http, int max, IReadOnlyList<string> types, TimeSpan allowed, CancellationToken ct)
    {
        if (http.ContentLength > max)
            return (null, TextBodyRefusal.TooLarge);
        if (!string.IsNullOrEmpty(http.Headers.ContentEncoding))
            return (null, TextBodyRefusal.Compressed);
        var mediaType = http.ContentType?.Split(';', 2)[0].Trim();
        if (mediaType is null || !types.Contains(mediaType, StringComparer.OrdinalIgnoreCase))
            return (null, TextBodyRefusal.WrongType);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(allowed);
        try
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[64 * 1024];
            int read;
            while ((read = await http.Body.ReadAsync(chunk, deadline.Token)) > 0)
            {
                if (buffer.Length + read > max)
                    return (null, TextBodyRefusal.TooLarge);
                buffer.Write(chunk, 0, read);
            }
            return (buffer.ToArray(), TextBodyRefusal.None);
        }
        catch (BadHttpRequestException refused) when (refused.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return (null, TextBodyRefusal.TooLarge);
        }
        // The server's own least rate for a body, which ends one that stalls before its time is over.
        catch (BadHttpRequestException refused) when (refused.StatusCode == StatusCodes.Status408RequestTimeout)
        {
            return (null, TextBodyRefusal.TookTooLong);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return (null, TextBodyRefusal.TookTooLong);
        }
    }
}
