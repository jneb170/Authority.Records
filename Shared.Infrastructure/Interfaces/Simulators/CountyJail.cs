using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Sending;
using Shared.Infrastructure.Interfaces.Https;

namespace Shared.Infrastructure.Interfaces.Simulators;

/// <summary>One arrest as the invented jail has it: what it was last sent, by the record it is about.</summary>
/// <param name="Reference">What the jail calls the message.</param>
/// <param name="BookingNumber">The number the jail has the person under: the same for each message of an arrest, also after a restart.</param>
/// <param name="IsCancelled">The last message of it said that the arrest was voided: nobody is expected under it.</param>
/// <param name="TakenAt">When the arrest first came.</param>
public sealed record CountyJailArrest(
    string Record, long Sequence, Guid MessageId, string Reference, byte[] Content, string BookingNumber, bool IsCancelled, DateTimeOffset TakenAt);

/// <summary>
/// The other side of <see cref="CountyJailConnector"/> (roadmap 1G.0 PR 13): it does what the contract asks of a jail's system
/// (<c>Documents/interface-contracts/signed-https.md</c>), written from the contract and not from the code that signs, so that each checks the other. It refuses a signature that is not right or is
/// more than five minutes old, keeps a message once however often it comes, and the newest of an arrest's whichever order they come in. It gives each arrest a booking number, and refuses to cancel
/// one whose person it has booked (PR 13b). It can be told to answer something else, or nothing: by a test, or by whoever stores a secret that starts with
/// <see cref="SilentSecret"/> for the connection (PR 15), so that a jail that is down can be shown and tried from the screens.
/// </summary>
/// <remarks>
/// What it holds is in memory only, for the last <see cref="KeptPerConnection"/> arrests of each connection, and is gone on a restart; nothing of it is logged or shown. The secret it checks with
/// is the connection's own: a real jail holds its copy of the same.
/// </remarks>
public sealed class CountyJail(TimeProvider clock)
{
    public const int KeptPerConnection = 200;

    /// <summary>While the connection's secret starts with this, the jail answers nothing on it. Storing another brings it back.</summary>
    public const string SilentSecret = "no-answer-";

    /// <summary>Whether <paramref name="secret"/> asks the jail to be down.</summary>
    public static bool IsSilent(InterfaceSecretText? secret) => secret?.Bytes.StartsWith(Encoding.ASCII.GetBytes(SilentSecret)) == true;

    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(5);

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, List<CountyJailArrest>> _arrests = [];
    private readonly Dictionary<Guid, Queue<Guid>> _taken = [];
    private readonly Dictionary<Guid, Queue<(Func<HttpResponseMessage> Answer, bool Takes)>> _next = [];
    private readonly HashSet<Guid> _silent = [];
    private readonly HashSet<(Guid ConnectionId, string Record)> _booked = [];
    private int _references;

    /// <summary>What it holds from <paramref name="connectionId"/>, in the order each arrest first came.</summary>
    public IReadOnlyList<CountyJailArrest> Arrests(Guid connectionId)
    {
        lock (_gate)
            return _arrests.TryGetValue(connectionId, out var held) ? held.ToList() : [];
    }

    /// <summary>The messages it took from <paramref name="connectionId"/>, by our id, in the order they came: each once.</summary>
    public IReadOnlyList<Guid> Taken(Guid connectionId)
    {
        lock (_gate)
            return _taken.TryGetValue(connectionId, out var ids) ? ids.ToList() : [];
    }

    /// <summary>Whether it answers <paramref name="connectionId"/> at all: one told not to is as good as switched off.</summary>
    public void Answers(Guid connectionId, bool answers)
    {
        lock (_gate)
        {
            if (answers)
                _silent.Remove(connectionId);
            else
                _silent.Add(connectionId);
        }
    }

    /// <summary>It has booked the person of an arrest it holds: it takes no cancelling of it any more.</summary>
    /// <param name="record">The arrest as our messages name it (<c>Interface-Record</c>).</param>
    public void Book(Guid connectionId, string record)
    {
        lock (_gate)
            _booked.Add((connectionId, record));
    }

    /// <summary>The arrests it holds from <paramref name="connectionId"/> whose person it has yet to book; none while it is told not to answer.</summary>
    public IReadOnlyList<CountyJailArrest> ToBook(Guid connectionId)
    {
        lock (_gate)
            return _silent.Contains(connectionId) || !_arrests.TryGetValue(connectionId, out var held)
                ? []
                : held.Where(a => !a.IsCancelled && !_booked.Contains((connectionId, a.Record))).ToList();
    }

    /// <summary>
    /// What it answers the next call of <paramref name="connectionId"/> with, whatever it is sent; then it is itself again. It does not take the message, unless
    /// <paramref name="takes"/>: a jail whose answer went astray.
    /// </summary>
    public void AnswerNext(Guid connectionId, Func<HttpResponseMessage> answer, bool takes = false)
    {
        lock (_gate)
        {
            if (!_next.TryGetValue(connectionId, out var queue))
                _next[connectionId] = queue = new Queue<(Func<HttpResponseMessage>, bool)>();
            queue.Enqueue((answer, takes));
        }
    }

    /// <summary>The line to it for one message, in the place of a network's.</summary>
    public HttpMessageHandler Line(InterfaceSendContext context) => new JailLine(this, context);

    private sealed class JailLine(CountyJail jail, InterfaceSendContext context) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            jail.Take(request, await request.Content!.ReadAsByteArrayAsync(cancellationToken), context);
    }

    private HttpResponseMessage Take(HttpRequestMessage request, byte[] content, InterfaceSendContext context)
    {
        lock (_gate)
        {
            if (_silent.Contains(context.ConnectionId) || IsSilent(context.Secret))
                throw new HttpRequestException(HttpRequestError.ConnectionError);
            if (!_next.TryGetValue(context.ConnectionId, out var queue) || !queue.TryDequeue(out var next))
                return Answer(request, content, context);
            if (next.Takes)
                Answer(request, content, context).Dispose();
            return next.Answer();
        }
    }

    private HttpResponseMessage Answer(HttpRequestMessage request, byte[] content, InterfaceSendContext context)
    {
        if (!IsSigned(request, content, context))
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        var type = Header(request, "Interface-Message-Type");
        if (type == "connection-check")
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        return Header(request, "Interface-Message-Version") != "1"
            ? Refused("message-type-not-known")
            : type switch
            {
                "arrest-for-booking" => Keep(request, content, context.ConnectionId, cancels: false),
                "arrest-cancelled" => Keep(request, content, context.ConnectionId, cancels: true),
                _ => Refused("message-type-not-known"),
            };
    }

    private HttpResponseMessage Keep(HttpRequestMessage request, byte[] content, Guid connectionId, bool cancels)
    {
        var record = Header(request, "Interface-Record");
        if (!Guid.TryParse(Header(request, "Idempotency-Key"), out var id) || record.Length == 0
            || !long.TryParse(Header(request, "Interface-Sequence"), NumberStyles.None, CultureInfo.InvariantCulture, out var sequence))
            return Refused("message-not-readable");

        var held = _arrests.TryGetValue(connectionId, out var list) ? list : _arrests[connectionId] = [];
        var taken = _taken.TryGetValue(connectionId, out var ids) ? ids : _taken[connectionId] = new Queue<Guid>();
        var at = held.FindIndex(a => a.Record == record);
        if (taken.Contains(id) || (at >= 0 && held[at].Sequence >= sequence))
            return Json(HttpStatusCode.AlreadyReported, at >= 0 ? Says(held[at]) : []);
        if (cancels && _booked.Contains((connectionId, record)))
            return Refused("already-booked");

        taken.Enqueue(id);
        if (taken.Count > KeptPerConnection)
            taken.Dequeue();
        var arrest = new CountyJailArrest(record, sequence, id, $"CJ-{++_references:D6}", content, BookingNumberOf(connectionId, record), cancels,
            at >= 0 ? held[at].TakenAt : clock.GetUtcNow());
        if (at >= 0)
            held[at] = arrest;
        else
            held.Add(arrest);
        if (held.Count > KeptPerConnection)
            held.RemoveAt(0);
        return Json(HttpStatusCode.Accepted, Says(arrest));
    }

    /// <summary>
    /// Made from the arrest, not counted: the jail forgets on a restart, and a count begun again would give an arrest it had before another number, and
    /// that number to two people.
    /// </summary>
    private static string BookingNumberOf(Guid connectionId, string record) =>
        $"BK-{BinaryPrimitives.ReadUInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"{connectionId:N}/{record}"))) % 100_000_000:D8}";

    /// <summary>What it answers of an arrest: its own name for the message, and its booking number unless the arrest is cancelled.</summary>
    private static Dictionary<string, string> Says(CountyJailArrest arrest) =>
        arrest.IsCancelled
            ? new() { ["reference"] = arrest.Reference }
            : new() { ["reference"] = arrest.Reference, ["booking-number"] = arrest.BookingNumber };

    /// <summary>As the contract says it, step by step.</summary>
    private bool IsSigned(HttpRequestMessage request, byte[] content, InterfaceSendContext context)
    {
        var timestamp = Header(request, "Interface-Timestamp");
        if (!long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            || (clock.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(seconds)).Duration() > Fresh)
            return false;
        var record = Header(request, "Interface-Record");
        var signed = "v1\n"
            + request.RequestUri + "\n"
            + Header(request, "Interface-Connection") + "\n"
            + Header(request, "Idempotency-Key") + "\n"
            + Header(request, "Interface-Message-Type") + "\n"
            + Header(request, "Interface-Message-Version") + "\n"
            + record + "\n"
            + (record.Length == 0 ? "0" : Header(request, "Interface-Sequence")) + "\n"
            + timestamp + "\n"
            + Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
        using var mac = new HMACSHA256(context.Secret?.Bytes.ToArray() ?? []);
        var expected = "v1=" + Convert.ToHexString(mac.ComputeHash(Encoding.UTF8.GetBytes(signed))).ToLowerInvariant();
        return context.Secret is not null
            && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(Header(request, "Interface-Signature")));
    }

    private static string Header(HttpRequestMessage request, string name) =>
        request.Headers.TryGetValues(name, out var values) ? string.Join(',', values) : string.Empty;

    private static HttpResponseMessage Refused(string code) => Json(HttpStatusCode.UnprocessableEntity, new { code });

    private static HttpResponseMessage Json(HttpStatusCode status, object value) => new(status) { Content = JsonContent.Create(value) };
}
