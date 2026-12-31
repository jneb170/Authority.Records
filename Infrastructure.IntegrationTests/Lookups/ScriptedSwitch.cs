using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Lookups;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Entities.Lookups;

namespace Infrastructure.IntegrationTests.Lookups;

/// <summary>
/// A state's switch that a test speaks for (roadmap 1G.1, D30): it runs in the test, reaches nothing, and says what it is told to, when it is told to. The simulator that a
/// person can use comes with the screens (PR 19).
/// </summary>
public sealed class ScriptedSwitch : IInterfaceAsker
{
    public const string ConnectorKey = "scripted-switch";
    public const string National = "national";
    public const string State = "state";
    public const string Records = "motor-vehicle";

    public static InterfaceConnectorDescriptor Declared { get; } = new()
    {
        Key = ConnectorKey,
        Name = "Scripted state switch",
        Description = "Answers as a test tells it to.",
        SystemKind = InterfaceSystemKind.StateSwitch,
        Direction = InterfaceDirection.Asks,
        MessageTypes = LookupMessageTypes.All,
        Transport = InterfaceTransport.InProcess,
        Maximum = new InterfaceMaximum([], [], "What a person asks about one person, vehicle or thing."),
        DestinationKind = InterfaceDestinationKind.StateSwitch,
        ReachesRealSystem = false,
        NeedsAgreement = false,
    };

    private readonly ConcurrentDictionary<Guid, Channel<LookupPart>> _lines = new();
    private readonly ConcurrentQueue<LookupAsk> _asked = new();

    public InterfaceConnectorDescriptor Descriptor { get; init; } = Declared;

    /// <summary>What was asked, in the order it came.</summary>
    public IReadOnlyList<LookupAsk> Asked => [.. _asked];

    /// <summary>Runs as an ask arrives, before anything is answered: what the log holds at that moment.</summary>
    public Func<LookupAsk, Task>? OnAsked { get; set; }

    /// <summary>The asks whose caller has stopped listening.</summary>
    public ConcurrentQueue<Guid> LeftBy { get; } = new();

    public IReadOnlyList<LookupSourceName> SourcesOf(LookupKind kind, StateProfile state) => kind is LookupKind.Person or LookupKind.Vehicle or LookupKind.Driver
        ? [new(National, "NCIC"), new(State, $"{state.Name} files"), new(Records, "Vehicle and license records")]
        : [new(National, "NCIC"), new(State, $"{state.Name} files")];

    public async IAsyncEnumerable<LookupPart> AskAsync(LookupAsk ask, InterfaceSendContext context, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (OnAsked is { } first)
            await first(ask);
        _asked.Enqueue(ask);
        try
        {
            await foreach (var part in LineOf(ask.LookupId).Reader.ReadAllAsync(cancellationToken))
                yield return part;
        }
        finally
        {
            LeftBy.Enqueue(ask.LookupId);
        }
    }

    public void Say(Guid lookup, params LookupPart[] parts)
    {
        foreach (var part in parts)
            Assert.True(LineOf(lookup).Writer.TryWrite(part));
    }

    /// <summary>It has said all it will; with <paramref name="broken"/>, it broke off.</summary>
    public void Finish(Guid lookup, Exception? broken = null) => LineOf(lookup).Writer.TryComplete(broken);

    public static LookupAnswer Hit(string source, string file, string text, params (string Name, string Value)[] fields) =>
        new(source, [file], LookupReading.Record, text, fields.Select(f => new LookupAnswerField(f.Name, f.Value)).ToList());

    public static LookupAnswer NoRecord(string source, string file) => new(source, [file], LookupReading.NoRecord, "NO RECORD", []);

    private Channel<LookupPart> LineOf(Guid lookup) => _lines.GetOrAdd(lookup, _ => Channel.CreateUnbounded<LookupPart>());
}
