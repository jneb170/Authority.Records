namespace Modules.Records.UI.Api;

/// <summary>
/// A text file sent as a request's whole body (roadmap 1G.0: a mapping's sample, an imported file): checked from its headers
/// before it is read (length, type, no encoding), then read into memory up to the limit, so one byte more is a 413 whatever
/// the headers said. What the text holds is the connector's to check.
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
    /// <param name="allowed">
    /// How long the body has to arrive (<see cref="AttachmentUploadOptions.UploadTimeout"/>), then 408: a client sending slowly,
    /// by chance or to hold the host's upload places, gives its place back.
    /// </param>
    public static async Task<(byte[]? Content, IResult? Refused)> ReadAsync(
        HttpRequest http, int max, string noun, string tooLarge, TimeSpan allowed, CancellationToken ct)
    {
        IResult TooLarge() => ApiProblems.FileRefused(StatusCodes.Status413PayloadTooLarge, ApiProblems.TooLargeCode, "Too large", tooLarge);

        if (http.ContentLength > max)
            return (null, TooLarge());
        if (!string.IsNullOrEmpty(http.Headers.ContentEncoding))
            return (null, ApiProblems.FileRefused(StatusCodes.Status415UnsupportedMediaType, ApiProblems.UnsupportedMediaTypeCode,
                "Unsupported media type", $"Send the {noun} as it is, not compressed."));
        var mediaType = http.ContentType?.Split(';', 2)[0].Trim();
        if (mediaType is null || !ContentTypes.Contains(mediaType, StringComparer.OrdinalIgnoreCase))
            return (null, ApiProblems.FileRefused(StatusCodes.Status415UnsupportedMediaType, ApiProblems.UnsupportedMediaTypeCode,
                "Unsupported media type", $"Send the {noun} as CSV, JSON or XML text (text/csv, application/json, application/xml)."));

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
                    return (null, TooLarge());
                buffer.Write(chunk, 0, read);
            }
            return (buffer.ToArray(), null);
        }
        catch (BadHttpRequestException refused) when (refused.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return (null, TooLarge());
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return (null, ApiProblems.UploadTimedOut(allowed));
        }
    }
}
