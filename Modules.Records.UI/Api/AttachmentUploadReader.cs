using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Attachments.Commands.AddAttachment;

namespace Modules.Records.UI.Api;

/// <summary>
/// Reads an attachment upload's <c>multipart/form-data</c> body as it arrives (roadmap 1.8, D19, D20 with A6): the
/// <c>file</c> part streamed into the upload buffer (<see cref="IAttachmentUploadBuffer"/>, hashed on the way, never held
/// in memory and never bound as an <see cref="IFormFile"/>, which buffers the whole body first), and the text parts
/// <c>typeCode</c>, <c>title</c>, <c>description</c> and <c>takenAt</c>, in any order. It judges nothing about the file, the
/// record or the user, which are the command's and audited: it refuses only what is not the form (400
/// <c>invalid-upload</c>), a <c>takenAt</c> without its offset (400 <c>validation</c> on <c>TakenAtUtc</c>) and a file
/// past the host's limit (413 <c>too-large</c>), before any request runs, so with no audit row.
/// </summary>
internal static partial class AttachmentUploadReader
{
    /// <summary>The part the file travels in.</summary>
    public const string FilePart = "file";

    /// <summary>The text parts the form may carry, each at most once; any other part is refused.</summary>
    public static readonly IReadOnlyList<string> TextParts = ["typeCode", "title", "description", "takenAt"];

    /// <summary>
    /// The most bytes a text part may hold: more than any value the validator accepts (a description of 2,000 characters is
    /// at most 6,000 bytes of UTF-8), so the transport never refuses what the command would take. A6 named 4 KB, which a
    /// description of 2,000 characters in a script outside Latin would pass.
    /// </summary>
    public const int TextPartMaxBytes = 8 * 1024;

    /// <summary>A part's headers: a Content-Disposition naming a file of 255 characters percent-encoded fits with room.</summary>
    private const int PartHeadersMaxBytes = 4 * 1024;

    private const int PartHeadersMaxCount = 8;

    /// <summary>RFC 2046's longest boundary.</summary>
    private const int BoundaryMaxLength = 70;

    /// <summary>
    /// What the form's parts and headers may add to the file, for the route's <c>RequestSizeLimit</c>: four text parts at
    /// their limit and five parts' headers and boundaries come to about 53 KB.
    /// </summary>
    public const long FormOverheadBytes = 64 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The form as read: the buffered file and its fields, or the answer for a body that is not the form.</summary>
    public sealed record Form(AttachmentUpload Upload, string? TypeCode, string Title, string? Description, DateTime? TakenAtUtc);

    /// <summary>
    /// Reads the body. Answers the form, whose upload the caller disposes (which deletes its buffered file), or the refusal
    /// to send; a refused body leaves no file behind. An error reading the request (it ended early, a part's headers
    /// cannot be read) is the body's, a 400; one writing the buffer (the disk) is the server's and is thrown.
    /// </summary>
    public static async Task<(Form? Form, IResult? Refusal)> ReadAsync(
        HttpRequest request, IAttachmentUploadBuffer buffer, long maxFileBytes, int maxFileMegabytes, CancellationToken cancellationToken)
    {
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType)
            || !mediaType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
            return (null, Invalid("Send the file and its details as multipart/form-data."));
        var boundary = HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value;
        if (string.IsNullOrEmpty(boundary) || boundary.Length > BoundaryMaxLength)
            return (null, Invalid($"The multipart body needs a boundary of 1 to {BoundaryMaxLength} characters."));

        var reader = new MultipartReader(boundary, request.Body)
        {
            HeadersCountLimit = PartHeadersMaxCount,
            HeadersLengthLimit = PartHeadersMaxBytes,
        };
        AttachmentUpload? upload = null;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var read = false;
        try
        {
            while (await NextSectionAsync(reader, cancellationToken) is { } section)
            {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                    || !disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase))
                    return (null, Invalid("Every part needs a Content-Disposition of form-data with a name."));
                var name = HeaderUtilities.RemoveQuotes(disposition.Name).Value ?? string.Empty;

                if (name.Equals(FilePart, StringComparison.OrdinalIgnoreCase))
                {
                    if (upload is not null)
                        return (null, Invalid("Send one file at a time: the form has a second file part."));
                    var declaredName = HeaderUtilities.RemoveQuotes(disposition.FileNameStar).Value
                                       ?? HeaderUtilities.RemoveQuotes(disposition.FileName).Value
                                       ?? string.Empty;
                    upload = await buffer.TryBufferAsync(new RequestReadStream(section.Body), declaredName, maxFileBytes, cancellationToken);
                    if (upload is null)
                        return (null, TooLarge(maxFileMegabytes));
                }
                else if (TextParts.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    var value = await ReadTextAsync(section.Body, cancellationToken);
                    if (value is null)
                        return (null, Invalid($"Each text part may hold at most {TextPartMaxBytes / 1024} KB of UTF-8."));
                    if (!fields.TryAdd(name, value))
                        return (null, Invalid("The form sends a part twice."));
                }
                else
                {
                    // The name is the client's text: not echoed.
                    return (null, Invalid($"The form has a part this route does not take. Send {FilePart} and, as text, {string.Join(", ", TextParts)}."));
                }
            }

            if (upload is null)
                return (null, Invalid($"Send the file in a part named {FilePart}."));

            DateTime? takenAtUtc = null;
            if (fields.TryGetValue("takenAt", out var takenAt) && takenAt.Length > 0)
            {
                if (!TryParseInstant(takenAt, out var instant))
                    return (null, ApiProblems.Invalid(nameof(AddAttachmentCommand.TakenAtUtc),
                        "Send takenAt as a date and time with its offset, such as 2026-12-01T14:30:00-06:00."));
                takenAtUtc = instant.UtcDateTime;
            }

            read = true;
            return (new Form(upload, Field(fields, "typeCode"), fields.GetValueOrDefault("title") ?? string.Empty,
                Field(fields, "description"), takenAtUtc), null);
        }
        catch (BadHttpRequestException tooLarge) when (tooLarge.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            // The server's own limit on the route (RequestSizeLimit), met before the reader's: at the first read when the
            // body's Content-Length is past it. The same answer as the reader's, so a client reads both alike.
            return (null, TooLarge(maxFileMegabytes));
        }
        catch (InvalidDataException)
        {
            // MultipartReader's own refusals: a part's headers over their limits or not headers at all.
            return (null, Invalid("The multipart body could not be read: a part's headers are malformed or too long."));
        }
        catch (UnreadableBodyException)
        {
            return (null, Invalid("The multipart body could not be read: it ended before its closing boundary."));
        }
        finally
        {
            if (!read && upload is not null)
                await upload.DisposeAsync();
        }
    }

    private static string? Field(Dictionary<string, string> fields, string name) =>
        fields.TryGetValue(name, out var value) && value.Length > 0 ? value : null;

    private static async Task<MultipartSection?> NextSectionAsync(MultipartReader reader, CancellationToken cancellationToken)
    {
        try
        {
            return await reader.ReadNextSectionAsync(cancellationToken);
        }
        catch (IOException error) when (RequestReadStream.IsTheBodys(error))
        {
            throw new UnreadableBodyException(error);
        }
    }

    /// <summary>A text part as UTF-8, or null when it holds more than <see cref="TextPartMaxBytes"/> or is not UTF-8.</summary>
    private static async Task<string?> ReadTextAsync(Stream part, CancellationToken cancellationToken)
    {
        var bytes = new byte[TextPartMaxBytes + 1];
        var length = 0;
        var source = new RequestReadStream(part);
        int read;
        while (length < bytes.Length && (read = await source.ReadAsync(bytes.AsMemory(length), cancellationToken)) > 0)
            length += read;
        if (length > TextPartMaxBytes)
            return null;
        try
        {
            return StrictUtf8.GetString(bytes, 0, length);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>An instant with its offset or <c>Z</c>: never a time on no clock, which the server would read in its own zone.</summary>
    private static bool TryParseInstant(string value, out DateTimeOffset instant)
    {
        instant = default;
        return InstantWithOffset().IsMatch(value)
               && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out instant);
    }

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?(Z|z|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex InstantWithOffset();

    private static IResult Invalid(string detail) => ApiProblems.InvalidUpload(detail);

    /// <summary>The host's limit, in the shape of the validator's own size refusal, so a client reads both alike.</summary>
    private static IResult TooLarge(int megabytes) => ApiProblems.FileRefused(StatusCodes.Status413PayloadTooLarge,
        ApiProblems.TooLargeCode, "Too large", $"The file is larger than this server accepts ({megabytes} MB).");

    /// <summary>The request's body could not be read to its end as multipart: the client's, a 400.</summary>
    private sealed class UnreadableBodyException(Exception inner) : Exception("The upload's body could not be read.", inner);

    /// <summary>
    /// The request's bytes, with a failure to read them told apart from a failure to write the buffer: a read that fails
    /// (the body ended before its boundary, the connection dropped) is <see cref="UnreadableBodyException"/>, so the copy's
    /// own disk errors stay the server's. The server's own refusals of the body (Kestrel's size limit, which the reader answers
    /// as its own 413, or its data rate) and a cancellation pass as they are.
    /// </summary>
    private sealed class RequestReadStream(Stream inner) : Stream
    {
        public static bool IsTheBodys(IOException error) => error is not BadHttpRequestException;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Read the upload asynchronously.");

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try
            {
                return await inner.ReadAsync(buffer, cancellationToken);
            }
            catch (IOException error) when (IsTheBodys(error))
            {
                throw new UnreadableBodyException(error);
            }
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
