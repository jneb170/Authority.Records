using System.Text;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;
using Shared.Infrastructure.Interfaces.Mapping;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// The dispatch file importer (roadmap 1G.0 PR 5a): what it declares, each format read into the same calls, a call read back as
/// it was split, and a file past its limits or not a file of ours refused with a reason that repeats none of it.
/// </summary>
public sealed class CadFileImportConnectorTests
{
    private readonly CadFileImportConnector _connector = new(new InterfaceFileReader());

    private static InterfaceReceived Message(ReadOnlyMemory<byte> content) => new(Guid.NewGuid(), InterfaceMessageTypes.CallForService, content);

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public void It_declares_a_file_upload_that_sends_nothing_and_needs_no_agreement()
    {
        var declared = _connector.Descriptor;

        Assert.Empty(declared.Problems());
        Assert.Equal((CadFileImportConnector.ConnectorKey, InterfaceSystemKind.Dispatch, InterfaceDirection.Inbound, InterfaceTransport.FileUpload),
            (declared.Key, declared.SystemKind, declared.Direction, declared.Transport));
        Assert.Equal((false, false, true, null), (declared.ReachesRealSystem, declared.NeedsAgreement, declared.Mapped, declared.State));
        Assert.Equal([InterfaceMessageTypes.CallForService], declared.MessageTypes);
        Assert.Empty(declared.Maximum.RecordKinds);
        Assert.Empty(declared.Maximum.Fields);
        Assert.IsNotAssignableFrom<IInterfaceSender>(_connector);
    }

    [Theory]
    [InlineData("no,type\n26-1,THEFT\n26-2,\"ALARM, HOLDUP\"\n")]
    [InlineData("[{\"no\":\"26-1\",\"type\":\"THEFT\"},{\"no\":\"26-2\",\"type\":\"ALARM, HOLDUP\"}]")]
    [InlineData("<calls><call><no>26-1</no><type>THEFT</type></call><call><no>26-2</no><type>ALARM, HOLDUP</type></call></calls>")]
    public async Task Each_format_is_split_into_the_same_calls_and_each_call_is_read_back_as_it_was(string file)
    {
        var reading = _connector.ReadFile(Bytes(file));

        Assert.Null(reading.UnreadableReason);
        Assert.Equal([("26-1", "THEFT"), ("26-2", "ALARM, HOLDUP")], reading.Items.Select(i => (i.Fields["no"], i.Fields["type"])));
        foreach (var item in reading.Items)
        {
            var again = await _connector.ReadAsync(Message(InterfaceFileItem.ToContent(item)), Live, CancellationToken.None);
            Assert.Null(again.UnreadableReason);
            Assert.Equal(item.Fields.OrderBy(f => f.Key, StringComparer.Ordinal), Assert.Single(again.Items).Fields.OrderBy(f => f.Key, StringComparer.Ordinal));
        }
    }

    [Fact]
    public void The_same_call_is_stored_as_the_same_bytes_whatever_the_order_of_its_columns()
    {
        var one = _connector.ReadFile(Bytes("no,type,city\n26-1,THEFT,Plano\n")).Items.Single();
        var other = _connector.ReadFile(Bytes("city,no,type\nPlano,26-1,THEFT\n")).Items.Single();
        Assert.Equal(InterfaceFileItem.ToContent(one), InterfaceFileItem.ToContent(other));
    }

    private static readonly InterfaceReadContext Live = new(Guid.NewGuid(), Guid.NewGuid(), TestMode: false);

    [Fact]
    public void A_file_past_a_limit_is_refused_and_nothing_of_it_is_read()
    {
        var limits = CadFileImportConnector.Limits;
        var tooMany = "no\n" + string.Concat(Enumerable.Range(0, limits.MaxItems + 1).Select(n => $"SECRET-{n}\n"));
        var tooLong = "no,remarks\n1,SECRET" + new string('x', limits.MaxValueLength) + "\n";
        var tooBig = "no\n" + new string('9', limits.MaxBytes);
        foreach (var file in new[] { tooMany, tooLong, tooBig })
        {
            var reading = _connector.ReadFile(Bytes(file));
            Assert.NotNull(reading.UnreadableReason);
            Assert.Empty(reading.Items);
            Assert.DoesNotContain("SECRET", reading.UnreadableReason!);
        }
        // The day the specification names, and more, is within them.
        Assert.Equal(limits.MaxItems, _connector.ReadFile(Bytes("no\n" + string.Concat(Enumerable.Range(0, limits.MaxItems).Select(n => $"{n}\n")))).Items.Count);
    }

    [Fact]
    public async Task What_is_no_file_of_calls_is_refused_and_never_throws()
    {
        var random = new Random(20261221);
        var files = new List<byte[]>
        {
            Array.Empty<byte>(), new byte[] { 0 }, new byte[] { 0xEF, 0xBB, 0xBF }, new byte[] { 0xFF, 0xFE, 0x41, 0xD8 }, Bytes("PK\u0003\u0004"), Bytes("%PDF-1.7"),
            Bytes("{"), Bytes("[[[["), Bytes("[1,2]"), Bytes("<a>"), Bytes("<a/>"), Bytes("<!DOCTYPE a [<!ENTITY b \"c\">]><a><d><e>&b;</e></d></a>"), Bytes("\"open"),
        };
        for (var i = 0; i < 300; i++)
        {
            var bytes = new byte[random.Next(1, 200)];
            random.NextBytes(bytes);
            files.Add(bytes);
        }
        foreach (var file in files)
        {
            var reading = _connector.ReadFile(file);
            Assert.True(reading.UnreadableReason is null || reading.Items.Count == 0);
            var one = await _connector.ReadAsync(Message(file), Live, CancellationToken.None);
            Assert.True(one.UnreadableReason is null || one.Items.Count == 0);
        }
    }
}
