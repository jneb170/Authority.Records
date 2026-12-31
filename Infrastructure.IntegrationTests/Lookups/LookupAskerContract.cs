using Infrastructure.IntegrationTests.Interfaces;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Lookups;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Entities.Lookups;
using Shared.Infrastructure.Interfaces;

namespace Infrastructure.IntegrationTests.Lookups;

/// <summary>What the other side of a connector that asks does with an ask, in the contract's words.</summary>
public enum SwitchReply
{
    /// <summary>A source returns a record of one of its files, holding <see cref="LookupAskerContract.Secret"/>.</summary>
    Record,

    /// <summary>A source's own no-record reply.</summary>
    NoRecord,

    /// <summary>Text that is neither, of a file the connector cannot tell: cut off, garbled, or of a layout nobody described.</summary>
    Garbled,

    /// <summary>A source that says it cannot answer.</summary>
    Unavailable,

    RefusesOperator,
    RefusesConnection,
    RefusesRequest,

    /// <summary>The line breaks before anything came.</summary>
    BreaksOff,

    /// <summary>Nothing at all.</summary>
    Silence,
}

/// <summary>
/// The contract every connector that asks passes (roadmap 1G.1, D2, D30): its descriptor is complete, each kind has its sources, an answer names the source and the files it came
/// from, "no record" is said only of a source's own no-record reply, what the state refuses is told apart, a caller who stops listening is let go of, and nothing of an ask or an
/// answer is logged, an error's words included. A connector's tests derive from this class and say how to script its other side; the last test here fails one with no such class.
/// </summary>
public abstract class LookupAskerContract
{
    /// <summary>What no log line and no error may ever hold: it stands for what was asked and what came back.</summary>
    protected const string Secret = "QUILLFEATHER 1990-04-12";

    protected readonly InterfaceConnectorContract.CapturingLogs Logs = new();
    private IInterfaceAsker? _asker;

    protected abstract IInterfaceAsker CreateAsker(ILoggerFactory logs);

    /// <summary>Has the other side do <paramref name="reply"/> with the ask of <paramref name="lookupId"/>, for its first source, and then say that it is done where it can.</summary>
    protected abstract void OtherSideWill(Guid lookupId, SwitchReply reply);

    protected IInterfaceAsker Asker => _asker ??= CreateAsker(Logs.Factory);

    protected static LookupAsk Ask(LookupKind kind = LookupKind.Person) => new(Guid.NewGuid(), kind, LookupMessageTypes.For(kind).Version,
        new LookupFields { LastName = "QUILLFEATHER", FirstName = "MARISOL", DateOfBirth = new DateOnly(1990, 4, 12) }, "TX0430100", "TX-A100", LookupAccessLevel.InquiryOnly, "AR.TEST");

    private static InterfaceSendContext Context => new(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.FromSeconds(30));

    private async Task<(List<LookupPart> Parts, Exception? Broke)> HearAsync(SwitchReply reply)
    {
        var ask = Ask();
        OtherSideWill(ask.LookupId, reply);
        var parts = new List<LookupPart>();
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await foreach (var part in Asker.AskAsync(ask, Context, guard.Token))
                parts.Add(part);
            return (parts, null);
        }
        catch (Exception exception) when (!guard.IsCancellationRequested)
        {
            return (parts, exception);
        }
        finally
        {
            Assert.All(Logs.Lines, l => Assert.DoesNotContain("QUILLFEATHER", l, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void It_declares_itself_completely_and_names_the_sources_of_every_kind()
    {
        var descriptor = Asker.Descriptor;
        // The registry refuses an incomplete one as the host starts.
        _ = new InterfaceConnectorRegistry([Asker]);
        Assert.Equal((InterfaceSystemKind.StateSwitch, InterfaceDirection.Asks, InterfaceDestinationKind.StateSwitch),
            (descriptor.SystemKind, descriptor.Direction, descriptor.DestinationKind));
        Assert.Equal(LookupMessageTypes.All, descriptor.MessageTypes);
        foreach (var kind in Enum.GetValues<LookupKind>())
        {
            var sources = Asker.SourcesOf(kind, StateProfile.Texas);
            Assert.NotEmpty(sources);
            Assert.Equal(sources.Count, sources.Select(s => s.Key).Distinct().Count());
            Assert.All(sources, s => Assert.True(s.Key.Length is > 0 and <= LookupSource.KeyMaxLength && s.Name.Length is > 0 and <= LookupSource.NameMaxLength));
        }
    }

    [Theory]
    [InlineData(SwitchReply.Record, LookupReading.Record)]
    [InlineData(SwitchReply.NoRecord, LookupReading.NoRecord)]
    public async Task An_answer_names_its_source_and_its_file(SwitchReply reply, LookupReading reading)
    {
        var (parts, broke) = await HearAsync(reply);
        Assert.Null(broke);
        var answer = Assert.Single(parts.OfType<LookupAnswer>());
        Assert.Equal(reading, answer.Reading);
        Assert.Contains(answer.SourceKey, Asker.SourcesOf(LookupKind.Person, StateProfile.Texas).Select(s => s.Key));
        Assert.All(answer.Files, f => Assert.NotNull(LookupFiles.Find(f, StateProfile.Texas)));
        Assert.NotEmpty(answer.Files);
        Assert.NotEmpty(answer.Text);
        if (reply == SwitchReply.Record)
            Assert.Contains(Secret, answer.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_it_cannot_read_is_never_no_record_and_is_handed_over_whole()
    {
        var (parts, _) = await HearAsync(SwitchReply.Garbled);
        var answer = Assert.Single(parts.OfType<LookupAnswer>());
        Assert.NotEqual(LookupReading.NoRecord, answer.Reading);
        Assert.Equal(LookupAnswerClass.Protected, LookupFiles.ClassOf(answer.Files, StateProfile.Texas));
        Assert.Contains(Secret, answer.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SwitchReply.RefusesOperator, LookupStateRefusal.Operator)]
    [InlineData(SwitchReply.RefusesConnection, LookupStateRefusal.Connection)]
    [InlineData(SwitchReply.RefusesRequest, LookupStateRefusal.Request)]
    public async Task What_the_state_refuses_is_told_apart(SwitchReply reply, LookupStateRefusal what)
    {
        var (parts, _) = await HearAsync(reply);
        Assert.Equal(what, Assert.Single(parts.OfType<LookupRefusedByState>()).What);
        Assert.Empty(parts.OfType<LookupAnswer>());
    }

    [Fact]
    public async Task A_source_that_cannot_answer_and_a_line_that_breaks_give_no_answer_at_all()
    {
        var (parts, _) = await HearAsync(SwitchReply.Unavailable);
        Assert.Single(parts.OfType<LookupSourceFailed>());
        Assert.Empty(parts.OfType<LookupAnswer>());

        (parts, var broke) = await HearAsync(SwitchReply.BreaksOff);
        Assert.Empty(parts.OfType<LookupAnswer>());
        // It may throw or end: the desk reads both as "failed". What it says of it holds nothing of the ask.
        Assert.DoesNotContain("QUILLFEATHER", broke?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_caller_who_stops_listening_is_let_go_of()
    {
        var ask = Ask();
        OtherSideWill(ask.LookupId, SwitchReply.Silence);
        using var listening = new CancellationTokenSource();
        await using var parts = Asker.AskAsync(ask, Context, listening.Token).GetAsyncEnumerator(listening.Token);
        var next = parts.MoveNextAsync().AsTask();
        await listening.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void Neither_an_ask_nor_an_answer_prints_what_it_holds()
    {
        Assert.DoesNotContain("QUILLFEATHER", Ask().ToString(), StringComparison.Ordinal);
        object[] parts =
        [
            new LookupAnswer("national", ["ncic.wanted-person"], LookupReading.Record, Secret, [new("NAM", Secret)]), new LookupAnswerField("NAM", Secret),
            new LookupRefusedByState(LookupStateRefusal.Request, Secret), new HeldAnswer(1, LookupReading.Record, LookupAnswerClass.Protected, [], Secret, [], DateTime.UnixEpoch, false),
            new LookupAnswerDto(1, LookupReading.Record, LookupAnswerClass.Protected, [], true, Secret, [new("NAM", Secret)], DateTime.UnixEpoch, false),
            new LookupAnswerFieldDto("NAM", Secret), new LookupAskedText(Ask().Asked, Secret, Secret),
        ];
        Assert.All(parts, p => Assert.DoesNotContain("QUILLFEATHER", p.ToString(), StringComparison.Ordinal));
    }
}

/// <summary>The tests' own switch passes it, so what the other tests are told is what a connector may say.</summary>
public sealed class ScriptedSwitchContractTests : LookupAskerContract
{
    private readonly ScriptedSwitch _switch = new();

    protected override IInterfaceAsker CreateAsker(ILoggerFactory logs) => _switch;

    protected override void OtherSideWill(Guid lookupId, SwitchReply reply)
    {
        LookupPart? part = reply switch
        {
            SwitchReply.Record => ScriptedSwitch.Hit(ScriptedSwitch.National, "ncic.wanted-person", $"WANTED {Secret}"),
            SwitchReply.NoRecord => ScriptedSwitch.NoRecord(ScriptedSwitch.National, "ncic.wanted-person"),
            SwitchReply.Garbled => new LookupAnswer(ScriptedSwitch.National, [null], LookupReading.Unreadable, $"%% {Secret} %", []),
            SwitchReply.Unavailable => new LookupSourceFailed(ScriptedSwitch.National),
            SwitchReply.RefusesOperator => new LookupRefusedByState(LookupStateRefusal.Operator),
            SwitchReply.RefusesConnection => new LookupRefusedByState(LookupStateRefusal.Connection),
            SwitchReply.RefusesRequest => new LookupRefusedByState(LookupStateRefusal.Request, $"BAD {Secret}"),
            _ => null,
        };
        if (part is not null)
            _switch.Say(lookupId, part);
        if (reply != SwitchReply.Silence)
            _switch.Finish(lookupId, reply == SwitchReply.BreaksOff ? new IOException("The line broke.") : null);
    }

    /// <summary>None is in the product yet: the simulator comes with the screens. Each that comes needs its own class of the contract.</summary>
    [Fact]
    public void Every_connector_that_asks_has_a_class_of_this_contract()
    {
        var askers = typeof(InterfaceConnectorRegistry).Assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IInterfaceAsker).IsAssignableFrom(t));
        var tested = typeof(LookupAskerContract).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(LookupAskerContract))).Select(t => t.Name).ToHashSet();
        Assert.All(askers, a => Assert.Contains($"{a.Name}ContractTests", tested));
    }
}
