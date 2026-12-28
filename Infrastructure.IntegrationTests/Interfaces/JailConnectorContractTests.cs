using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Sending;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;
using Shared.Infrastructure.Interfaces.Https;
using Shared.Infrastructure.Interfaces.Mapping;
using Shared.Infrastructure.Interfaces.Simulators;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>What the two jail connectors' tests share (roadmap 1G.0 PR 13): the invented jail plays the other side of both.</summary>
public abstract class JailContractTests : InterfaceConnectorContract
{
    protected static readonly DateTimeOffset Now = new(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
    protected static readonly InterfaceSecretText Agreed = new("kT7wQ2mZ9xR4vB6nL8pJ3hF5dS1gY0cA"u8.ToArray());

    /// <summary>The time at both ends.</summary>
    protected StoppedClock Clock { get; } = new(Now);

    protected abstract CountyJail Jail { get; }

    protected override InterfaceSendContext Context(Guid connectionId) => new(connectionId, Guid.NewGuid(), TimeSpan.FromSeconds(30)) { Secret = Agreed };

    protected override IReadOnlyList<Guid> OtherSideHolds(Guid connectionId)
    {
        _ = Sender;
        return Jail.Taken(connectionId);
    }

    protected override void OtherSideWill(Guid connectionId, params ContractAnswer[] answers)
    {
        _ = Sender;
        foreach (var answer in answers)
            Jail.AnswerNext(connectionId, () => answer switch
            {
                ContractAnswer.Answer => new HttpResponseMessage(HttpStatusCode.Accepted),
                ContractAnswer.AnswerTooLate => new HttpResponseMessage(HttpStatusCode.RequestTimeout),
                ContractAnswer.NoAnswer => throw new HttpRequestException(HttpRequestError.ConnectionError),
                ContractAnswer.ServerError => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                ContractAnswer.RefuseCredential => new HttpResponseMessage(HttpStatusCode.Forbidden),
                ContractAnswer.SlowDown => new HttpResponseMessage(HttpStatusCode.TooManyRequests),
                ContractAnswer.RefuseRecord => new HttpResponseMessage(HttpStatusCode.UnprocessableEntity) { Content = new StringContent("""{"code":"charge-not-known"}""") },
                _ => throw new ArgumentOutOfRangeException(nameof(answers)),
            }, takes: answer is ContractAnswer.Answer or ContractAnswer.AnswerTooLate);
    }

    [Fact]
    public async Task A_check_is_answered_and_leaves_nothing_there()
    {
        var connection = Guid.NewGuid();

        var outcome = await ((IInterfaceChecker)Sender).CheckAsync(Context(connection), CancellationToken.None);

        Assert.Equal(InterfaceOutcomeKind.Delivered, outcome.Kind);
        Assert.Empty(OtherSideHolds(connection));
        Assert.Empty(Jail.Arrests(connection));
    }

    [Fact]
    public async Task The_jail_keeps_the_newest_of_an_arrest_whichever_came_last()
    {
        var connection = Guid.NewGuid();
        var (first, second) = (Delivery(sequence: 1), Delivery(sequence: 2));

        var newest = await Sender.SendAsync(second, Context(connection), CancellationToken.None);
        var late = await Sender.SendAsync(first, Context(connection), CancellationToken.None);

        Assert.True(late.AlreadyHad);
        Assert.Equal((second.MessageId, newest.OtherSystemReference), (Assert.Single(Jail.Arrests(connection)).MessageId, Jail.Arrests(connection)[0].Reference));
    }

    /// <summary>A cancel message as the engine hands it over (PR 13b): the same record, a higher number.</summary>
    private static InterfaceDelivery Cancels(InterfaceDelivery arrest, long sequence) =>
        arrest with { MessageId = Guid.NewGuid(), MessageType = InterfaceMessageTypes.ArrestCancelled, Sequence = sequence, Content = "{}"u8.ToArray() };

    [Fact]
    public async Task The_jail_gives_an_arrest_one_booking_number_however_often_it_is_corrected_and_tells_it_again_when_asked_twice()
    {
        var connection = Guid.NewGuid();
        var (first, second) = (Delivery(sequence: 1), Delivery(sequence: 2));

        var given = await Sender.SendAsync(first, Context(connection), CancellationToken.None);
        var again = await Sender.SendAsync(first, Context(connection), CancellationToken.None);
        var corrected = await Sender.SendAsync(second, Context(connection), CancellationToken.None);

        Assert.NotNull(given.BookingNumber);
        Assert.NotEqual(given.OtherSystemReference, given.BookingNumber);
        Assert.Equal((given.BookingNumber, given.BookingNumber), (again.BookingNumber, corrected.BookingNumber));
    }

    /// <summary>What the demo's jail that calls back asks (PR 15): each arrest until its person is booked, since it first came, and none that was cancelled.</summary>
    [Fact]
    public async Task The_jail_has_an_arrest_to_book_from_when_it_first_came_until_it_is_booked_or_cancelled()
    {
        var connection = Guid.NewGuid();
        var (first, other) = (Delivery(sequence: 1), Delivery(sequence: 1) with { RecordKey = "Arrest:another", MessageId = Guid.NewGuid() });
        await Sender.SendAsync(first, Context(connection), CancellationToken.None);
        await Sender.SendAsync(other, Context(connection), CancellationToken.None);

        Assert.Equal([(first.RecordKey, Now), (other.RecordKey, Now)], Jail.ToBook(connection).Select(a => (a.Record, a.TakenAt)));
        Assert.Empty(Jail.ToBook(Guid.NewGuid()));

        // A correction that comes later does not start the wait again.
        Clock.Now = Now.AddMinutes(1);
        await Sender.SendAsync(first with { Sequence = 2, MessageId = Guid.NewGuid() }, Context(connection), CancellationToken.None);
        Assert.Equal(Now, Jail.ToBook(connection).Single(a => a.Record == first.RecordKey).TakenAt);

        await Sender.SendAsync(Cancels(other, 2), Context(connection), CancellationToken.None);
        Assert.Equal([first.RecordKey], Jail.ToBook(connection).Select(a => a.Record));
        Jail.Book(connection, first.RecordKey);
        Assert.Empty(Jail.ToBook(connection));
    }

    [Fact]
    public async Task A_cancelled_arrest_stays_cancelled_when_an_older_message_of_it_comes_late()
    {
        var connection = Guid.NewGuid();
        var arrest = Delivery(sequence: 1);
        await Sender.SendAsync(arrest, Context(connection), CancellationToken.None);

        var cancelled = await Sender.SendAsync(Cancels(arrest, 3), Context(connection), CancellationToken.None);
        var late = await Sender.SendAsync(arrest with { MessageId = Guid.NewGuid(), Sequence = 2 }, Context(connection), CancellationToken.None);

        Assert.Equal((InterfaceOutcomeKind.Delivered, null), (cancelled.Kind, cancelled.BookingNumber));
        Assert.True(late.AlreadyHad);
        Assert.True(Assert.Single(Jail.Arrests(connection)).IsCancelled);
    }

    [Fact]
    public async Task A_jail_that_booked_the_person_says_so_in_our_words_and_keeps_the_arrest()
    {
        var connection = Guid.NewGuid();
        var arrest = Delivery(sequence: 1);
        await Sender.SendAsync(arrest, Context(connection), CancellationToken.None);
        Jail.Book(connection, arrest.RecordKey);

        var refused = await Sender.SendAsync(Cancels(arrest, 2), Context(connection), CancellationToken.None);

        Assert.Equal((InterfaceOutcomeKind.NeedsPerson, InterfaceFailureCause.RecordRefused), (refused.Kind, refused.Cause));
        Assert.Contains("booked the person already", refused.Reason);
        Assert.False(Assert.Single(Jail.Arrests(connection)).IsCancelled);
    }

    /// <summary>What a jail calls in with is one message, read by our contract's names, in JSON or XML.</summary>
    [Theory]
    [InlineData("""{"record":"Arrest:1","status":"in-custody"}""")]
    [InlineData("<custody-status><record>Arrest:1</record><status>in-custody</status></custody-status>")]
    public async Task What_the_jail_calls_in_with_is_read_alike_in_json_and_xml(string content)
    {
        var reading = await ReadAsync(content);

        Assert.Null(reading.UnreadableReason);
        Assert.Equal([("record", "Arrest:1"), ("status", "in-custody")], Assert.Single(reading.Items).Fields.Select(f => (f.Key, f.Value)));
    }

    [Theory]
    [InlineData("""[{"record":"SECRET"},{"record":"Arrest:2"}]""")]
    [InlineData("SECRET")]
    [InlineData("")]
    public async Task What_is_not_one_message_is_unreadable_and_repeated_nowhere(string content)
    {
        var reading = await ReadAsync(content);

        Assert.NotNull(reading.UnreadableReason);
        Assert.DoesNotContain("SECRET", reading.UnreadableReason, StringComparison.Ordinal);
    }

    private Task<InterfaceReading> ReadAsync(string content) => ((IInterfaceReceiver)Sender).ReadAsync(
        new InterfaceReceived(Guid.NewGuid(), InterfaceMessageTypes.CustodyStatus, Encoding.UTF8.GetBytes(content)),
        new InterfaceReadContext(Guid.NewGuid(), Guid.NewGuid(), TestMode: false), CancellationToken.None);

    [Fact]
    public void It_is_a_jail_in_law_that_signs_passes_on_no_mark_and_may_call_back_with_a_key()
    {
        var declared = Sender.Descriptor;

        Assert.Equal((InterfaceDestinationKind.Jail, InterfaceSystemKind.Jail, InterfaceDirection.Both), (declared.DestinationKind, declared.SystemKind, declared.Direction));
        Assert.Equal((true, false, false), (declared.TakesKeys, declared.NeedsKey, declared.Mapped));
        Assert.Equal((true, false, false), (declared.SignsRequests, declared.CarriesOrderMark, declared.KeepsChildrensRecordsApart));
        Assert.Equal([RestrictableRecordTypes.Arrest], declared.Maximum.RecordKinds);
        Assert.Null(declared.State);
    }
}

/// <summary>The simulated jail passes the connector contract, and refuses what is not signed as ours.</summary>
public sealed class CountyJailConnectorContractTests : JailContractTests
{
    private CountyJailConnector? _connector;

    public override Type ConnectorType => typeof(CountyJailConnector);

    protected override CountyJail Jail => _connector!.Jail;

    protected override IInterfaceSender CreateSender(ILoggerFactory logs) =>
        _connector = new CountyJailConnector(new InterfaceFileReader(), Clock, logs.CreateLogger<CountyJailConnector>());

    [Fact]
    public async Task A_jail_told_not_to_answer_answers_nothing_until_it_is_told_to()
    {
        var connection = Guid.NewGuid();
        _ = Sender;
        Jail.Answers(connection, false);
        var silent = await Sender.SendAsync(Delivery(), Context(connection), CancellationToken.None);
        var elsewhere = await Sender.SendAsync(Delivery(), Context(Guid.NewGuid()), CancellationToken.None);
        Jail.Answers(connection, true);
        var again = await Sender.SendAsync(Delivery(), Context(connection), CancellationToken.None);

        Assert.Equal((InterfaceFailureCause.NoAnswer, InterfaceOutcomeKind.Delivered, InterfaceOutcomeKind.Delivered), (silent.Cause, elsewhere.Kind, again.Kind));
    }

    /// <summary>It remembers nothing over a restart, so a number must come from the arrest: counted, another person would get one that was given already.</summary>
    [Fact]
    public async Task An_arrest_has_the_same_booking_number_at_a_jail_that_started_again_and_no_other_arrest_has_it()
    {
        var connection = Guid.NewGuid();
        var arrest = Delivery(sequence: 1);
        var given = (await Sender.SendAsync(arrest, Context(connection), CancellationToken.None)).BookingNumber;
        var elsewhere = (await Sender.SendAsync(arrest, Context(Guid.NewGuid()), CancellationToken.None)).BookingNumber;

        var restarted = new CountyJailConnector(new InterfaceFileReader(), new StoppedClock(Now), NullLogger<CountyJailConnector>.Instance);
        await restarted.SendAsync(arrest with { RecordKey = "Arrest:another", MessageId = Guid.NewGuid() }, Context(connection), CancellationToken.None);
        await restarted.SendAsync(arrest, Context(connection), CancellationToken.None);

        var held = restarted.Jail.Arrests(connection);
        Assert.Equal(given, held[1].BookingNumber);
        Assert.Equal(3, new[] { given, elsewhere, held[0].BookingNumber }.Distinct().Count());
    }

    /// <summary>How an administrator sees a jail that is down, from the screens (PR 15): by the secret alone, and by no other.</summary>
    [Fact]
    public async Task The_jail_answers_nothing_while_the_secret_asks_it_not_to()
    {
        var connection = Guid.NewGuid();
        var silent = Context(connection) with { Secret = new InterfaceSecretText(Encoding.ASCII.GetBytes(CountyJail.SilentSecret + "2mZ9xR4vB6nL8pJ3hF5dS1gY0cA")) };
        var arrest = Delivery(sequence: 1);

        var sent = await Sender.SendAsync(arrest, silent, CancellationToken.None);
        var asked = await ((IInterfaceChecker)Sender).CheckAsync(silent, CancellationToken.None);
        Assert.Equal((InterfaceFailureCause.NoAnswer, InterfaceFailureCause.NoAnswer), (sent.Cause, asked.Cause));
        Assert.Empty(Jail.Arrests(connection));

        Assert.Equal(InterfaceOutcomeKind.Delivered, (await Sender.SendAsync(arrest, Context(connection), CancellationToken.None)).Kind);
    }

    /// <summary>The jail checks the signature by the contract's words, not with the code that made it: each part of the message that is changed on the way is noticed.</summary>
    [Theory]
    [InlineData("content")]
    [InlineData("address")]
    [InlineData("secret")]
    [InlineData("five minutes ago")]
    [InlineData(InterfaceRequestSignature.ConnectionHeader)]
    [InlineData(InterfaceRequestSignature.MessageIdHeader)]
    [InlineData(InterfaceRequestSignature.MessageTypeHeader)]
    [InlineData(InterfaceRequestSignature.VersionHeader)]
    [InlineData(InterfaceRequestSignature.RecordHeader)]
    [InlineData(InterfaceRequestSignature.SequenceHeader)]
    [InlineData(InterfaceRequestSignature.TimestampHeader)]
    [InlineData(InterfaceRequestSignature.SignatureHeader)]
    [InlineData(null)]
    public async Task What_was_changed_after_it_was_signed_is_refused(string? changed)
    {
        _ = Sender;
        var connection = Guid.NewGuid();
        var content = Encoding.UTF8.GetBytes("{}");
        var sentAt = changed == "five minutes ago" ? Now.AddMinutes(-5).AddSeconds(-1) : Now;
        var head = new InterfaceRequestHead(connection, Guid.NewGuid(), InterfaceMessageTypes.ArrestForBooking.Key, 1, "Arrest:1", 1, sentAt);
        using var request = new HttpRequestMessage(HttpMethod.Post, changed == "address" ? new Uri("https://county-jail.invalid/others") : CountyJailConnector.Address)
        {
            Content = new ByteArrayContent(changed == "content" ? Encoding.UTF8.GetBytes("[]") : content),
        };
        foreach (var (name, value) in InterfaceRequestSignature.Headers(CountyJailConnector.Address, head, content, changed == "secret" ? "another"u8 : Agreed.Bytes))
            request.Headers.Add(name, name == changed ? value[..^1] + (value[^1] == '1' ? '2' : '1') : value);

        using var line = new HttpMessageInvoker(Jail.Line(Context(connection)));
        using var answer = await line.SendAsync(request, CancellationToken.None);

        Assert.Equal(changed is null ? HttpStatusCode.Accepted : HttpStatusCode.Unauthorized, answer.StatusCode);
    }
}

/// <summary>The connector to a real jail passes the same contract over a real TLS connection, to a server of the test's on this machine.</summary>
public sealed class JailHttpsConnectorContractTests : JailContractTests, IDisposable
{
    private CountyJail? _jail;
    private JailServer? _server;

    public override Type ConnectorType => typeof(JailHttpsConnector);

    protected override CountyJail Jail => _jail ??= new CountyJail(Clock);

    protected override IInterfaceSender CreateSender(ILoggerFactory logs)
    {
        _server = new JailServer(request => Jail.Line(base.Context(Guid.Parse(request.Headers.GetValues(InterfaceRequestSignature.ConnectionHeader).Single()))));
        return new JailHttpsConnector(
            new ApprovedAddressHandlers((_, _) => Task.FromResult<IPAddress[]>([IPAddress.Loopback]), _server.Trusted), new InterfaceFileReader(), Clock, logs.CreateLogger<JailHttpsConnector>());
    }

    protected override InterfaceSendContext Context(Guid connectionId)
    {
        _ = Sender;
        return base.Context(connectionId) with
        {
            Address = new InterfaceApprovedAddress(new Uri($"https://{JailServer.Name}:{_server!.Port}/rms/arrests"), [IPNetwork.Parse("127.0.0.0/8")]),
        };
    }

    [Fact]
    public void It_reaches_a_real_system_under_an_agreement() =>
        Assert.Equal((InterfaceTransport.HttpsOut, true, true), (Sender.Descriptor.Transport, Sender.Descriptor.ReachesRealSystem, Sender.Descriptor.NeedsAgreement));

    public void Dispose() => _server?.Dispose();
}

/// <summary>A clock that stands still until a test moves it.</summary>
public sealed class StoppedClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}
