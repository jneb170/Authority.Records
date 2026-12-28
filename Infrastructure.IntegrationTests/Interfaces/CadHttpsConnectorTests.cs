using System.Text;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;
using Shared.Infrastructure.Interfaces.Mapping;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// The dispatch system that calls in (roadmap 1G.0 PR 11): what it declares, one call read alike from JSON and XML, and anything
/// that is not one call unreadable, with a reason that repeats none of it.
/// </summary>
public sealed class CadHttpsConnectorTests
{
    private readonly CadHttpsConnector _connector = new(new InterfaceFileReader());

    private async Task<InterfaceReading> ReadAsync(byte[] content, bool sample = false) => await _connector.ReadAsync(
        new InterfaceReceived(Guid.NewGuid(), InterfaceMessageTypes.CallForService, content),
        new InterfaceReadContext(Guid.NewGuid(), Guid.NewGuid(), TestMode: false, sample), CancellationToken.None);

    private Task<InterfaceReading> ReadAsync(string content, bool sample = false) => ReadAsync(Encoding.UTF8.GetBytes(content), sample);

    [Fact]
    public void It_declares_a_real_system_that_calls_in_with_a_key_under_an_agreement()
    {
        var declared = _connector.Descriptor;

        Assert.Empty(declared.Problems());
        Assert.Equal((CadHttpsConnector.ConnectorKey, InterfaceSystemKind.Dispatch, InterfaceDirection.Inbound, InterfaceTransport.HttpsIn),
            (declared.Key, declared.SystemKind, declared.Direction, declared.Transport));
        Assert.Equal((true, true, true, true, null), (declared.ReachesRealSystem, declared.NeedsAgreement, declared.Mapped, declared.TakesKeys, declared.State));
        Assert.Equal([InterfaceMessageTypes.CallForService], declared.MessageTypes);
        Assert.Empty(declared.Maximum.RecordKinds);
        Assert.IsNotAssignableFrom<IInterfaceSender>(_connector);
    }

    [Theory]
    [InlineData("{\"call-number\":\"26-1\",\"units\":\"214\"}")]
    [InlineData("\uFEFF \r\n [{\"call-number\":\"26-1\",\"units\":\"214\"}]")]
    [InlineData("<call><call-number>26-1</call-number><units>214</units></call>")]
    [InlineData("<?xml version=\"1.0\"?>\n<calls><call><call-number>26-1</call-number><units>214</units></call></calls>")]
    public async Task One_call_is_read_alike_in_json_and_xml(string message)
    {
        var reading = await ReadAsync(message);

        Assert.Null(reading.UnreadableReason);
        Assert.Equal([("call-number", "26-1"), ("units", "214")], Assert.Single(reading.Items).Fields.Select(f => (f.Key, f.Value)));
    }

    [Theory]
    [InlineData("call-number,units\nSECRET,214\n")]
    [InlineData("SECRET")]
    [InlineData("")]
    [InlineData("\uFEFF")]
    [InlineData("[{\"call-number\":\"SECRET\"},{\"call-number\":\"26-2\"}]")]
    [InlineData("{\"call-number\":\"SECRET\"")]
    [InlineData("<!DOCTYPE a [<!ENTITY b \"SECRET\">]><call><call-number>&b;</call-number></call>")]
    [InlineData("{\"call-number\":\"SECRET\",\"call-number\":\"26-2\"}")]
    public async Task What_is_not_one_call_is_unreadable_and_repeated_nowhere(string message)
    {
        var reading = await ReadAsync(message);

        Assert.NotNull(reading.UnreadableReason);
        Assert.Empty(reading.Items);
        Assert.DoesNotContain("SECRET", reading.UnreadableReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_longest_remarks_kept_are_read_and_a_sample_may_hold_several_calls_or_be_a_file()
    {
        var longest = new string('x', CadHttpsConnector.Limits.MaxValueLength);
        Assert.Null((await ReadAsync($"{{\"remarks\":\"{longest}\"}}")).UnreadableReason);
        Assert.NotNull((await ReadAsync($"{{\"remarks\":\"{longest}x\"}}")).UnreadableReason);

        Assert.Equal(2, (await ReadAsync("[{\"call-number\":\"26-1\"},{\"call-number\":\"26-2\"}]", sample: true)).Items.Count);
        Assert.Equal(2, (await ReadAsync("call-number\n26-1\n26-2\n", sample: true)).Items.Count);
        Assert.Null((await ReadAsync($"{{\"remarks\":\"{longest}\"}}", sample: true)).UnreadableReason);
    }
}
