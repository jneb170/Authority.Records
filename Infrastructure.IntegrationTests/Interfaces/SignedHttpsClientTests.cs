using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Sending;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Https;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// What is posted to another system, and what each of its answers means (roadmap 1G.0 PR 13, D27). The signature is held to the example that
/// <c>Documents/interface-contracts/signed-https.md</c> works through, since the other party builds from it.
/// </summary>
public sealed class SignedHttpsClientTests
{
    private static readonly Uri Url = new("https://jail.example.test/rms/arrests");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
    private static readonly InterfaceDelivery Message = new(
        Guid.Parse("0b7d2f3c-5a64-4e0f-8c1b-6d1f1f0e9a21"), InterfaceMessageTypes.ArrestForBooking, "Arrest:5d2c9a1077f44a0e9b432f1f6b1e0c33", 7, """{"booking":"example"}"""u8.ToArray());

    private static InterfaceSendContext Context() =>
        new(Guid.Parse("7a1f0c52-3f8e-4b1d-9a55-0d6c1c5b2e90"), Guid.NewGuid(), TimeSpan.FromSeconds(30)) { Secret = new InterfaceSecretText("kT7wQ2mZ9xR4vB6nL8pJ3hF5dS1gY0cA"u8.ToArray()) };

    private static async Task<InterfaceDeliveryOutcome> SendAsync(Line line, InterfaceSendContext? context = null, CancellationToken cancellationToken = default) =>
        await SignedHttpsClient.SendAsync(line, Url, Message, context ?? Context(), Now, cancellationToken);

    private static Line Answers(HttpStatusCode status, string? body = null, Action<HttpResponseHeaders>? headers = null) => new(_ =>
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body ?? string.Empty) };
        headers?.Invoke(response.Headers);
        return response;
    });

    [Fact]
    public async Task The_message_is_posted_with_the_headers_and_the_signature_of_the_contract()
    {
        var line = Answers(HttpStatusCode.Accepted);

        await SendAsync(line);

        var contract = File.ReadAllText(Path.Combine(RepositoryRoot(), "Documents", "interface-contracts", "signed-https.md")).ReplaceLineEndings("\n");
        Assert.Equal((HttpMethod.Post, Url), (line.Method, line.Url));
        Assert.Equal(Encoding.UTF8.GetString(Message.Content.Span), line.Body);
        Assert.Contains(line.Body!, contract);
        Assert.Contains("kT7wQ2mZ9xR4vB6nL8pJ3hF5dS1gY0cA", contract);
        Assert.Equal("application/json; charset=utf-8", line.Headers["Content-Type"]);
        foreach (var name in (string[])["Interface-Connection", "Idempotency-Key", "Interface-Message-Type", "Interface-Message-Version", "Interface-Record", "Interface-Sequence", "Interface-Timestamp", "Interface-Signature"])
            Assert.Contains($"{name}: {line.Headers[name]}", contract);
        Assert.Equal(["Content-Type", "Idempotency-Key", "Interface-Connection", "Interface-Message-Type", "Interface-Message-Version", "Interface-Record", "Interface-Sequence", "Interface-Signature",
            "Interface-Timestamp", "User-Agent"], line.Headers.Keys.Order(StringComparer.Ordinal));
        Assert.Contains(InterfaceRequestSignature.TextToSign(Url,
            new InterfaceRequestHead(Context().ConnectionId, Message.MessageId, Message.MessageType.Key, 1, Message.RecordKey, Message.Sequence, Now), Message.Content.Span), contract);
        Assert.Equal("Authority.Records", line.Headers["User-Agent"]);
    }

    private static string RepositoryRoot()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at.FullName, "Authority.Records.sln")))
            at = at.Parent ?? throw new InvalidOperationException("The repository's root was not found.");
        return at.FullName;
    }

    [Theory]
    [InlineData(200, InterfaceOutcomeKind.Delivered, InterfaceFailureCause.None)]
    [InlineData(202, InterfaceOutcomeKind.Delivered, InterfaceFailureCause.None)]
    [InlineData(204, InterfaceOutcomeKind.Delivered, InterfaceFailureCause.None)]
    [InlineData(301, InterfaceOutcomeKind.WillRetry, InterfaceFailureCause.ServerError)]
    [InlineData(304, InterfaceOutcomeKind.WillRetry, InterfaceFailureCause.ServerError)]
    [InlineData(400, InterfaceOutcomeKind.NeedsPerson, InterfaceFailureCause.RecordRefused)]
    [InlineData(401, InterfaceOutcomeKind.WillRetry, InterfaceFailureCause.CredentialRefused)]
    [InlineData(403, InterfaceOutcomeKind.WillRetry, InterfaceFailureCause.CredentialRefused)]
    [InlineData(404, InterfaceOutcomeKind.WillRetry, InterfaceFailureCause.ServerError)]
    [InlineData(405, InterfaceOutcomeKind.WillRetry, InterfaceFailureCause.ServerError)]
    [InlineData(408, InterfaceOutcomeKind.WillRetry, InterfaceFailureCause.TimedOut)]
    [InlineData(409, InterfaceOutcomeKind.NeedsPerson, InterfaceFailureCause.RecordRefused)]
    [InlineData(410, InterfaceOutcomeKind.WillRetry, InterfaceFailureCause.ServerError)]
    [InlineData(422, InterfaceOutcomeKind.NeedsPerson, InterfaceFailureCause.RecordRefused)]
    [InlineData(429, InterfaceOutcomeKind.WillRetry, InterfaceFailureCause.SlowDown)]
    [InlineData(500, InterfaceOutcomeKind.WillRetry, InterfaceFailureCause.ServerError)]
    [InlineData(503, InterfaceOutcomeKind.WillRetry, InterfaceFailureCause.ServerError)]
    [InlineData(600, InterfaceOutcomeKind.WillRetry, InterfaceFailureCause.ServerError)]
    public async Task Each_answer_is_whose_trouble_it_is(int status, InterfaceOutcomeKind kind, InterfaceFailureCause cause)
    {
        var outcome = await SendAsync(Answers((HttpStatusCode)status));

        Assert.Equal((kind, cause, false), (outcome.Kind, outcome.Cause, outcome.AlreadyHad));
        if (cause != InterfaceFailureCause.None)
            Assert.Contains(status.ToString(), outcome.Reason);
    }

    [Theory]
    [InlineData("""{"reference":"BK-2026-0117"}""", "BK-2026-0117")]
    [InlineData("""{"reference":""}""", null)]
    [InlineData("""{"reference":17}""", null)]
    [InlineData("""{"reference":"Garcia, Maria"}""", null)] // words, not a reference: not kept
    [InlineData("""{"reference":"GARCIA,MARIA,1980-01-01"}""", null)]
    [InlineData("""{"reference":"garcia-maria"}""", null)]
    [InlineData("""{"reference":"12345678901234567890123456789012345678901234567890123456789012345"}""", null)] // longer than a number of theirs
    [InlineData("""["reference"]""", null)]
    [InlineData("<html>", null)]
    [InlineData("", null)]
    public async Task What_the_other_side_calls_it_is_kept_where_it_is_a_reference(string body, string? kept)
    {
        var outcome = await SendAsync(Answers(HttpStatusCode.OK, body));

        Assert.Equal((InterfaceOutcomeKind.Delivered, kept), (outcome.Kind, outcome.OtherSystemReference));
    }

    /// <summary>The number the jail has the person under is kept beside what it calls the message, and only where it is a number (PR 13b).</summary>
    [Theory]
    [InlineData("""{"reference":"CJ-1","booking-number":"26-008812"}""", "CJ-1", "26-008812")]
    [InlineData("""{"booking-number":"26-008812"}""", null, "26-008812")]
    [InlineData("""{"reference":"CJ-1","booking-number":"Garcia, Maria"}""", "CJ-1", null)]
    [InlineData("""{"reference":"CJ-1","booking-number":26008812}""", "CJ-1", null)]
    [InlineData("""{"reference":"CJ-1","booking-number":null}""", "CJ-1", null)]
    [InlineData("""{"reference":"CJ-1"}""", "CJ-1", null)]
    public async Task A_booking_number_in_the_answer_is_kept_where_it_is_a_number(string body, string? reference, string? number)
    {
        var outcome = await SendAsync(Answers(HttpStatusCode.OK, body));

        Assert.Equal((InterfaceOutcomeKind.Delivered, reference, number), (outcome.Kind, outcome.OtherSystemReference, outcome.BookingNumber));
    }

    [Fact]
    public async Task A_message_it_already_had_is_told_by_208()
    {
        var outcome = await SendAsync(Answers(HttpStatusCode.AlreadyReported, """{"reference":"BK-1"}"""));

        Assert.Equal((InterfaceOutcomeKind.Delivered, true, "BK-1"), (outcome.Kind, outcome.AlreadyHad, outcome.OtherSystemReference));
    }

    [Theory]
    [InlineData("""{"code":"charge-not-known"}""", "The other system does not know one of the charges.")]
    [InlineData("""{"code":"person-incomplete","message":"Garcia, Maria has no address"}""", "The other system needs more about the person than the record has.")]
    [InlineData("""{"code":"already-booked"}""", "The jail has booked the person already, so it did not cancel the arrest. Tell the jail yourself.")]
    [InlineData("""{"code":"Garcia, Maria"}""", "The other system refused the record (it answered 422).")]
    [InlineData("Garcia, Maria has no address", "The other system refused the record (it answered 422).")]
    public async Task A_refusals_reason_is_one_of_the_contracts_and_never_the_other_sides_words(string body, string reason) =>
        Assert.Equal(reason, (await SendAsync(Answers(HttpStatusCode.UnprocessableEntity, body))).Reason);

    [Theory]
    [InlineData(429, "120", 120)]
    [InlineData(503, "120", 120)]
    [InlineData(429, "Wed, 23 Dec 2026 18:02:00 GMT", 120)]
    [InlineData(429, "Wed, 23 Dec 2026 17:00:00 GMT", null)]
    [InlineData(429, "0", null)]
    [InlineData(429, "soon", null)]
    [InlineData(429, null, null)]
    [InlineData(422, "120", null)]
    public async Task How_long_it_asks_us_to_wait_is_read(int status, string? header, int? seconds)
    {
        var outcome = await SendAsync(Answers((HttpStatusCode)status, headers: h =>
        {
            if (header is not null)
                h.TryAddWithoutValidation("Retry-After", header);
        }));

        Assert.Equal(seconds is { } s ? TimeSpan.FromSeconds(s) : null, outcome.RetryAfter);
    }

    [Fact]
    public async Task An_answer_too_large_to_read_or_one_that_breaks_off_changes_nothing_of_what_its_status_says()
    {
        var large = await SendAsync(Answers(HttpStatusCode.OK, $$"""{"reference":"BK-1","rest":"{{new string('x', 70_000)}}"}"""));
        var broken = await SendAsync(new Line(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BreaksOff()) }));
        // With no length said, it is read to the limit and no further.
        var endless = await SendAsync(new Line(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Endless()) }));

        Assert.All([large, broken, endless], o => Assert.Equal((InterfaceOutcomeKind.Delivered, null), (o.Kind, o.OtherSystemReference)));
    }

    /// <summary>An answer that comes at the end of the call's time is what its status says: reading what else it holds must not use up the rest, or the engine books the try as one that ran out.</summary>
    [Theory]
    [InlineData(HttpStatusCode.OK, InterfaceOutcomeKind.Delivered)]
    [InlineData(HttpStatusCode.UnprocessableEntity, InterfaceOutcomeKind.NeedsPerson)]
    public async Task With_no_time_left_an_answer_is_taken_by_its_status_and_not_read(HttpStatusCode status, InterfaceOutcomeKind kind)
    {
        var body = new NeverComes();

        var outcome = await SendAsync(new Line(_ => new HttpResponseMessage(status) { Content = new StreamContent(body) }), Context() with { Timeout = TimeSpan.FromSeconds(1) });

        Assert.Equal((kind, null), (outcome.Kind, outcome.OtherSystemReference));
        Assert.False(body.WasRead);
    }

    [Fact]
    public async Task Nothing_goes_unsigned_or_unencrypted()
    {
        var line = Answers(HttpStatusCode.OK);

        await Assert.ThrowsAsync<InvalidOperationException>(() => SendAsync(line, Context() with { Secret = null }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SignedHttpsClient.SendAsync(line, new Uri("http://jail.example.test/"), Message, Context(), Now, CancellationToken.None));

        Assert.Null(line.Url);
    }

    [Theory]
    [InlineData(HttpRequestError.NameResolutionError)]
    [InlineData(HttpRequestError.ConnectionError)]
    [InlineData(HttpRequestError.SecureConnectionError)]
    [InlineData(HttpRequestError.ResponseEnded)]
    public async Task No_answer_is_told_in_our_words_and_not_the_networks(HttpRequestError error)
    {
        var outcome = await SendAsync(new Line(_ => throw new HttpRequestException(error, "No such host: jail.example.test (10.4.4.4)")));

        Assert.Equal((InterfaceOutcomeKind.WillRetry, InterfaceFailureCause.NoAnswer), (outcome.Kind, outcome.Cause));
        Assert.DoesNotContain("example", outcome.Reason);
        Assert.DoesNotContain("10.4", outcome.Reason);
    }

    [Fact]
    public async Task The_engines_own_giving_up_is_left_to_the_engine()
    {
        using var giveUp = new CancellationTokenSource();
        var line = new Line(_ =>
        {
            giveUp.Cancel();
            throw new TaskCanceledException();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SendAsync(line, cancellationToken: giveUp.Token));
        // The line's own time to connect is another thing: there the engine has not given up.
        Assert.Equal(SignedHttpsClient.NotReachedReason, (await SendAsync(new Line(_ => throw new TaskCanceledException()))).Reason);
    }

    [Fact]
    public async Task A_check_names_no_record()
    {
        var line = Answers(HttpStatusCode.OK);

        var outcome = await SignedHttpsClient.CheckAsync(line, Url, Context(), Now, CancellationToken.None);

        Assert.Equal(InterfaceOutcomeKind.Delivered, outcome.Kind);
        Assert.Equal("""{"message-type":"connection-check","message-version":1}""", line.Body);
        Assert.Equal("connection-check", line.Headers["Interface-Message-Type"]);
        Assert.False(line.Headers.ContainsKey("Interface-Record") || line.Headers.ContainsKey("Interface-Sequence"));
        Assert.Equal("The other system refused the message (it answered 422).",
            (await SignedHttpsClient.CheckAsync(Answers(HttpStatusCode.UnprocessableEntity), Url, Context(), Now, CancellationToken.None)).Reason);
    }

    private sealed class Line(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public Uri? Url { get; private set; }
        public string? Body { get; private set; }
        public Dictionary<string, string> Headers { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            (Method, Url, Body) = (request.Method, request.RequestUri, await request.Content!.ReadAsStringAsync(cancellationToken));
            foreach (var (name, values) in request.Headers.Concat(request.Content.Headers).Where(h => h.Key != "Content-Length"))
                Headers[name] = string.Join(", ", values);
            return answer(request);
        }
    }

    private class Endless : Stream
    {
        private long _read;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            _read += count;
            Assert.True(_read < 1_000_000, "It was read past what a reference takes.");
            buffer.AsSpan(offset, count).Fill((byte)' ');
            return count;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class NeverComes : Endless
    {
        public bool WasRead { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WasRead = true;
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }

    private sealed class BreaksOff : Endless
    {
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("The line broke.");
    }
}
