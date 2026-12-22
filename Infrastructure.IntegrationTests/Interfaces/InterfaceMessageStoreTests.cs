using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// The message store's front door (roadmap 1G.0 PR 2, D8 step 2, D32): a message is stored with its content encrypted and
/// bound to it, a source's identifier is received once per connection and mode, and a connection that does not receive, a
/// type it does not read or content it cannot hold is refused before anything is stored.
/// </summary>
public sealed class InterfaceMessageStoreTests : InterfaceMessageHarness
{
    [Fact]
    public async Task A_message_is_stored_waiting_with_its_content_encrypted_and_bound_to_it()
    {
        var connection = await ConnectionAsync();

        var receipt = await ReceiveAsync(connection, sourceId: "CAD-1");

        Assert.False(receipt.AlreadyHad);
        var message = await MessageAsync(receipt.MessageId);
        Assert.Equal(InterfaceMessageOutcome.Waiting, message.Outcome);
        Assert.Equal(InterfaceDirection.Inbound, message.Direction);
        Assert.Equal((connection.Id, AgencyA, JurisdictionId), (message.ConnectionId, message.AgencyId, message.JurisdictionId));
        Assert.Equal((InterfaceMessageTypes.LoopbackTestIn.Key, InterfaceMessageTypes.LoopbackTestIn.Version),
            (message.MessageTypeKey, message.MessageTypeVersion));
        Assert.True(message.TestMode);
        Assert.Equal(Now, message.ReceivedUtc);
        Assert.Equal(UserA, message.ReceivedByUserId);
        Assert.Null(message.ReceivedByKeyId);
        Assert.Equal("CAD-1", message.SourceMessageId);
        Assert.Equal(0, message.Attempts);
        Assert.Matches("^[0-9a-f]{64}$", message.ContentDigest!);

        // The database holds ciphertext only: neither the text nor its bytes, and nothing but this message's context opens it.
        var stored = await StoredContentAsync(receipt.MessageId);
        Assert.NotNull(stored);
        Assert.DoesNotContain("Quillfeather", Encoding.UTF8.GetString(stored!), StringComparison.Ordinal);
        Assert.Equal(Secret, Encoding.UTF8.GetString(
            await FieldKeys.Protector.RevealAsync(stored!, InterfaceMessageContent.ProtectionContext(receipt.MessageId))));
        var moved = await Assert.ThrowsAsync<FieldProtectionException>(() =>
            FieldKeys.Protector.RevealAsync(stored!, InterfaceMessageContent.ProtectionContext(Guid.NewGuid())));
        Assert.Equal(FieldProtectionFailure.NotAuthentic, moved.Reason);

        // The digest is keyed, so it is not the content's plain hash.
        Assert.NotEqual(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Secret))),
            message.ContentDigest);
        AssertNoLogLineHoldsTheContent();
    }

    [Fact]
    public async Task A_live_connection_stores_live_messages()
    {
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live);

        var message = await MessageAsync((await ReceiveAsync(connection)).MessageId);

        Assert.False(message.TestMode);
    }

    [Fact]
    public async Task A_repeated_source_identifier_on_the_connection_stores_nothing_and_answers_with_the_first()
    {
        var connection = await ConnectionAsync();
        var first = await ReceiveAsync(connection, sourceId: "CAD-7");

        var again = await ReceiveAsync(connection, "Different content entirely", sourceId: "CAD-7");

        Assert.True(again.AlreadyHad);
        Assert.Equal(first.MessageId, again.MessageId);
        await using var db = CreateDb();
        Assert.Equal(1, await db.InterfaceMessages.IgnoreQueryFilters().CountAsync(m => m.ConnectionId == connection.Id));
        Assert.Equal(1, await db.InterfaceMessageContents.CountAsync());
    }

    [Fact]
    public async Task The_same_source_identifier_on_another_connection_or_in_another_mode_is_another_message()
    {
        var ours = await ConnectionAsync();
        var theirs = await ConnectionAsync(agencyId: AgencyB);
        var first = await ReceiveAsync(ours, sourceId: "CAD-9");

        // Another agency's connection to the same dispatch centre: its numbering never collides with ours.
        var other = await ReceiveAsync(theirs, sourceId: "CAD-9");
        Assert.False(other.AlreadyHad);
        Assert.NotEqual(first.MessageId, other.MessageId);
        Assert.Equal(AgencyB, (await MessageAsync(other.MessageId)).AgencyId);

        // A test message's identifier never swallows the live one sent once the connection is live.
        ours = await ChangeAsync(ours, c => c.Activate(new InterfaceActivation(false, InterfaceDestinationKind.OwnSystem, false, false, false,
            UserA, DateOnly.FromDateTime(Now), Now)));
        var live = await ReceiveAsync(ours, sourceId: "CAD-9");
        Assert.False(live.AlreadyHad);
        Assert.False((await MessageAsync(live.MessageId)).TestMode);
    }

    [Fact]
    public async Task A_source_identifier_is_trimmed_and_an_empty_one_is_none()
    {
        var connection = await ConnectionAsync();

        var trimmed = await MessageAsync((await ReceiveAsync(connection, sourceId: "  CAD-3 ")).MessageId);
        var none = await MessageAsync((await ReceiveAsync(connection, "Other", sourceId: "   ")).MessageId);

        Assert.Equal("CAD-3", trimmed.SourceMessageId);
        Assert.Null(none.SourceMessageId);
    }

    [Theory]
    [InlineData(InterfaceConnectionStatus.Setup)]
    [InlineData(InterfaceConnectionStatus.Paused)]
    [InlineData(InterfaceConnectionStatus.Retired)]
    public async Task A_connection_that_is_not_in_test_or_live_receives_nothing(InterfaceConnectionStatus status)
    {
        var connection = await ConnectionAsync(status);

        var refused = await Assert.ThrowsAsync<DomainException>(() => ReceiveAsync(connection));

        Assert.Equal("interface.message.not-receiving", refused.Code);
        await AssertNothingStoredAsync();
    }

    [Fact]
    public async Task A_message_type_the_connector_does_not_receive_is_refused()
    {
        var connection = await ConnectionAsync();

        var outbound = await Assert.ThrowsAsync<DomainException>(() => ReceiveAsync(connection, type: InterfaceMessageTypes.LoopbackTest));
        var unknown = await Assert.ThrowsAsync<DomainException>(() =>
            ReceiveAsync(connection, type: new InterfaceMessageType("call-for-service", 1, InterfaceDirection.Inbound, "Call for service", "Not one this connector reads.")));

        Assert.Equal("interface.message.type", outbound.Code);
        Assert.Equal("interface.message.type", unknown.Code);
        await AssertNothingStoredAsync();
    }

    [Fact]
    public async Task Empty_or_too_large_content_is_refused()
    {
        var connection = await ConnectionAsync();

        var empty = await Assert.ThrowsAsync<DomainException>(() => ReceiveBytesAsync(connection, []));
        var large = await Assert.ThrowsAsync<DomainException>(() => ReceiveBytesAsync(connection, new byte[InterfaceMessage.MaxContentBytes + 1]));

        Assert.Equal("interface.message.content", empty.Code);
        Assert.Equal("interface.message.content", large.Code);
        await AssertNothingStoredAsync();
        // The largest allowed is stored.
        Assert.False((await ReceiveBytesAsync(connection, new byte[InterfaceMessage.MaxContentBytes])).AlreadyHad);
    }

    [Fact]
    public async Task A_system_key_or_a_person_hands_a_message_in_never_both()
    {
        var connection = await ConnectionAsync();
        var keyId = Guid.NewGuid();
        using var scope = Provider.CreateScope();

        var receipt = await InterfaceMessageStore.ReceiveAsync(
            scope.ServiceProvider.GetRequiredService<IApplicationDbContext>(), FieldKeys.Protector,
            Provider.GetRequiredService<IInterfaceConnectorRegistry>(), connection, InterfaceMessageTypes.LoopbackTestIn,
            Encoding.UTF8.GetBytes("From a key"), "K-1", InterfaceHandedInBy.Key(keyId), Now, CancellationToken.None);
        var both = await Assert.ThrowsAsync<ArgumentException>(() => InterfaceMessageStore.ReceiveAsync(
            scope.ServiceProvider.GetRequiredService<IApplicationDbContext>(), FieldKeys.Protector,
            Provider.GetRequiredService<IInterfaceConnectorRegistry>(), connection, InterfaceMessageTypes.LoopbackTestIn,
            Encoding.UTF8.GetBytes("From both"), "K-2", new InterfaceHandedInBy(keyId, UserA), Now, CancellationToken.None));

        var message = await MessageAsync(receipt.MessageId);
        Assert.Equal(keyId, message.ReceivedByKeyId);
        Assert.Null(message.ReceivedByUserId);
        Assert.NotNull(both);
    }

    [Fact]
    public async Task A_simulator_hands_a_message_in_only_where_the_other_side_runs_inside_this_server()
    {
        var registry = Provider.GetRequiredService<IInterfaceConnectorRegistry>();
        var connection = await ConnectionAsync();
        using var scope = Provider.CreateScope();
        Task<InterfaceReceipt> Simulate(IInterfaceConnectorRegistry connectors) => InterfaceMessageStore.ReceiveAsync(
            scope.ServiceProvider.GetRequiredService<IApplicationDbContext>(), FieldKeys.Protector, connectors, connection,
            InterfaceMessageTypes.LoopbackTestIn, Encoding.UTF8.GetBytes("Simulated"), "S-1", InterfaceHandedInBy.Simulator, Now, CancellationToken.None);

        // The same connection over a transport that another system uses: a message with nobody behind it is refused.
        var refused = await Assert.ThrowsAsync<DomainException>(() => Simulate(new OverTheNetwork(registry)));
        Assert.Equal("interface.message.handed-in", refused.Code);
        await AssertNothingStoredAsync();

        var message = await MessageAsync((await Simulate(registry)).MessageId);
        Assert.Null(message.ReceivedByKeyId);
        Assert.Null(message.ReceivedByUserId);
    }

    /// <summary>The registry's connectors, each saying that its messages come over the network.</summary>
    private sealed class OverTheNetwork(IInterfaceConnectorRegistry inner) : IInterfaceConnectorRegistry
    {
        public IReadOnlyList<IInterfaceConnector> All => inner.All;
        public IInterfaceConnector? Find(string? key) => inner.Find(key) is IInterfaceReceiver found ? new Receiver(found) : null;

        private sealed class Receiver(IInterfaceReceiver inner) : IInterfaceReceiver
        {
            public InterfaceConnectorDescriptor Descriptor => inner.Descriptor with { Transport = InterfaceTransport.HttpsIn };
            public Task<InterfaceReading> ReadAsync(InterfaceReceived message, InterfaceReadContext context, CancellationToken cancellationToken) =>
                inner.ReadAsync(message, context, cancellationToken);
        }
    }

    [Fact]
    public async Task The_same_content_digests_alike_on_one_connection_and_differently_on_another()
    {
        var ours = await ConnectionAsync();
        var another = await ConnectionAsync();

        var first = await MessageAsync((await ReceiveAsync(ours)).MessageId);
        var second = await MessageAsync((await ReceiveAsync(ours)).MessageId);
        var elsewhere = await MessageAsync((await ReceiveAsync(another)).MessageId);

        Assert.Equal(first.ContentDigest, second.ContentDigest);
        Assert.NotEqual(first.ContentDigest, elsewhere.ContentDigest);
    }

    [Fact]
    public async Task A_message_can_never_be_deleted_by_a_person()
    {
        var connection = await ConnectionAsync();
        var id = (await ReceiveAsync(connection)).MessageId;

        await using var db = CreateDb();
        var message = await db.InterfaceMessages.SingleAsync(m => m.Id == id);

        Assert.Equal("interface.message.never-deleted", Assert.Throws<DomainException>(() => message.SoftDelete(UserA)).Code);
    }

    private async Task AssertNothingStoredAsync()
    {
        await using var db = CreateDb();
        Assert.Equal(0, await db.InterfaceMessages.IgnoreQueryFilters().CountAsync());
        Assert.Equal(0, await db.InterfaceMessageContents.CountAsync());
    }
}
