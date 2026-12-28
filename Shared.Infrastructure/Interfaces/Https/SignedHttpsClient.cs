using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.References;
using Modules.Records.Application.Interfaces.Sending;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.Interfaces.Https;

/// <summary>
/// Posts a signed message to another system and says in plain words what came of it (roadmap 1G.0 PR 13, D27): what every connector that calls out over
/// HTTPS shares. The contract the other side builds to is <c>Documents/interface-contracts/signed-https.md</c>.
/// </summary>
/// <remarks>
/// <para>
/// What the other system writes is read for three things only: what it calls the message, the number it has the person under (PR 13b), and which of the contract's reasons it refused a
/// record for. Its own words are never shown, kept or logged, since they can repeat what the message said of a person.
/// </para>
/// <para>
/// A refusal of the address (404, 405, 410) or an answer that sends us elsewhere is the connection's trouble and is tried again, not the record's (it departs from D27's "another 4xx"): a
/// jail that moved its system would else fail every arrest one by one, each for a person to send again.
/// </para>
/// </remarks>
public static class SignedHttpsClient
{
    /// <summary>The message that asks only whether the other side is there and takes our signature.</summary>
    public const string CheckMessageType = "connection-check";

    /// <summary>The most of an answer that is read.</summary>
    private const int MaxAnswerBytes = 64 * 1024;

    /// <summary>How long an answer's content may take once its status has come: the status is what counts.</summary>
    private static readonly TimeSpan ReadTime = TimeSpan.FromSeconds(5);

    /// <summary>What reading leaves of the whole call's time, for the caller to be told the status before it gives up on the call.</summary>
    private static readonly TimeSpan Spare = TimeSpan.FromSeconds(1);

    private static readonly byte[] CheckContent = """{"message-type":"connection-check","message-version":1}"""u8.ToArray();

    /// <summary>Why a record was refused, by the contract's codes. Any other is not repeated: "it answered 422" stands.</summary>
    private static readonly Dictionary<string, string> Refusals = new(StringComparer.Ordinal)
    {
        ["person-incomplete"] = "The other system needs more about the person than the record has.",
        ["charge-not-known"] = "The other system does not know one of the charges.",
        ["not-for-this-system"] = "The other system says that the record is not for it.",
        ["record-closed"] = "The other system has closed its own record and takes no change to it.",
        ["already-booked"] = "The jail has booked the person already, so it did not cancel the arrest. Tell the jail yourself.",
        ["message-not-readable"] = "The other system could not read the message.",
        ["message-type-not-known"] = "The other system does not take this kind of message.",
    };

    public static Task<InterfaceDeliveryOutcome> SendAsync(
        HttpMessageHandler line, Uri url, InterfaceDelivery delivery, InterfaceSendContext context, DateTimeOffset now, CancellationToken cancellationToken) =>
        PostAsync(line, url,
            new InterfaceRequestHead(context.ConnectionId, delivery.MessageId, delivery.MessageType.Key, delivery.MessageType.Version, delivery.RecordKey, delivery.Sequence, now),
            delivery.Content, context, cancellationToken);

    /// <summary>As a send: any 2xx says that the other side is there and took our signature.</summary>
    public static Task<InterfaceDeliveryOutcome> CheckAsync(
        HttpMessageHandler line, Uri url, InterfaceSendContext context, DateTimeOffset now, CancellationToken cancellationToken) =>
        PostAsync(line, url, new InterfaceRequestHead(context.ConnectionId, Guid.NewGuid(), CheckMessageType, 1, string.Empty, 0, now), CheckContent, context, cancellationToken);

    private static async Task<InterfaceDeliveryOutcome> PostAsync(
        HttpMessageHandler line, Uri url, InterfaceRequestHead head, ReadOnlyMemory<byte> content, InterfaceSendContext context, CancellationToken cancellationToken)
    {
        // The engine asks for both before it hands a message over (InterfaceSending.ReadAsync); nothing goes unsigned, whoever calls.
        var secret = context.Secret ?? throw new InvalidOperationException("A connection with no signing secret sends nothing.");
        if (url.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Only an https address is called.");
        cancellationToken.ThrowIfCancellationRequested();

        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Version = HttpVersion.Version11, Content = new ReadOnlyMemoryContent(content) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json", "utf-8");
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Authority.Records", null));
        foreach (var (name, value) in InterfaceRequestSignature.Headers(url, head, content.Span, secret.Bytes))
            request.Headers.Add(name, value);

        using var invoker = new HttpMessageInvoker(line, disposeHandler: false);
        var started = Stopwatch.GetTimestamp();
        try
        {
            using var response = await invoker.SendAsync(request, cancellationToken);
            var left = context.Timeout - Stopwatch.GetElapsedTime(started) - Spare;
            return await OutcomeAsync(response, head, left < ReadTime ? left : ReadTime, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            return InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.NoAnswer, ReasonOf(ex));
        }
        catch (IOException)
        {
            return InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.NoAnswer, NoAnswerReason);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.NoAnswer, NotReachedReason); // The line's own time to connect ran out.
        }
    }

    public const string NoAnswerReason = "The other system did not answer.";
    public const string NotReachedReason = "The other system could not be reached.";
    public const string NotApprovedReason = "The address leads to a place the platform operator has not approved, so it was not called.";
    public const string NotTrustedReason = "The other system could not be trusted: its certificate or its encryption was refused, and nothing was sent.";

    /// <summary>Never the exception's own text: it names hosts and addresses.</summary>
    private static string ReasonOf(HttpRequestException ex)
    {
        for (Exception? inner = ex; inner is not null; inner = inner.InnerException)
            if (inner is AddressNotApprovedException)
                return NotApprovedReason;
        return ex.HttpRequestError switch
        {
            HttpRequestError.SecureConnectionError => NotTrustedReason,
            HttpRequestError.NameResolutionError => "The other system's name was not found.",
            HttpRequestError.ConnectionError => NotReachedReason,
            _ => NoAnswerReason,
        };
    }

    private static async Task<InterfaceDeliveryOutcome> OutcomeAsync(HttpResponseMessage response, InterfaceRequestHead head, TimeSpan readFor, CancellationToken cancellationToken)
    {
        var status = (int)response.StatusCode;
        switch (status)
        {
            case >= 200 and < 300:
                var said = await TextsOfAsync(response, readFor, cancellationToken, "reference", CustodyStatusMessage.BookingNumber);
                return InterfaceDeliveryOutcome.Delivered(Number(said[0]), alreadyHad: status == 208) with { BookingNumber = Number(said[1]) };
            case 401 or 403:
                return InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.CredentialRefused, $"The other system refused our signature (it answered {status}).");
            case 429:
                return InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.SlowDown, "The other system asked us to slow down (it answered 429).") with { RetryAfter = RetryAfter(response, head.SentAt) };
            case 408:
                return InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.TimedOut, "The other system gave up waiting for the message (it answered 408).");
            case 404 or 405 or 410:
                return InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.ServerError, $"The other system takes no messages at the approved address (it answered {status}).");
            case >= 400 and < 500:
                return InterfaceDeliveryOutcome.Person(
                    (await TextsOfAsync(response, readFor, cancellationToken, "code"))[0] is { } code && Refusals.TryGetValue(code, out var known)
                        ? known
                        : $"The other system refused the {(head.Record.Length > 0 ? "record" : "message")} (it answered {status}).");
            case >= 300 and < 400:
                return InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.ServerError,
                    $"The other system answered with another address (it answered {status}), which is not followed: the platform operator approves the address.");
            default:
                return InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.ServerError, $"The other system failed (it answered {status}).") with { RetryAfter = RetryAfter(response, head.SentAt) };
        }
    }

    private static TimeSpan? RetryAfter(HttpResponseMessage response, DateTimeOffset now)
    {
        var said = response.Headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - now,
            _ => (TimeSpan?)null,
        };
        return said > TimeSpan.Zero ? said : null;
    }

    /// <summary>A number of the other system's own, not words. Anything else could say something of a person, and is not kept.</summary>
    private static string? Number(string? text) => InterfaceOutsideReference.IsNumber(text) ? text : null;

    /// <summary>
    /// The text values of the answer's JSON object by <paramref name="names"/>, each null where there is none, or the answer is anything else. An answer that cannot be read changes
    /// nothing of what its status says.
    /// </summary>
    private static async Task<string?[]> TextsOfAsync(HttpResponseMessage response, TimeSpan readFor, CancellationToken cancellationToken, params string[] names)
    {
        var none = new string?[names.Length];
        if (response.Content.Headers.ContentLength is > MaxAnswerBytes || readFor <= TimeSpan.Zero)
            return none;
        using var enough = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        enough.CancelAfter(readFor);
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(enough.Token);
            var buffer = new byte[MaxAnswerBytes + 1];
            var read = await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, enough.Token);
            if (read is 0 or > MaxAnswerBytes)
                return none;
            using var json = JsonDocument.Parse(buffer.AsMemory(0, read));
            return json.RootElement.ValueKind == JsonValueKind.Object
                ? Array.ConvertAll(names, name => json.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null)
                : none;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or HttpRequestException or IOException or OperationCanceledException)
        {
            return none;
        }
    }
}
