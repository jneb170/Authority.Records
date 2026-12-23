using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>
/// What a message to another system said (roadmap 1G.0 PR 12b, D9, D32): one row per message, encrypted by the field protector and bound to
/// this message by <see cref="ProtectionContext"/>, saved with the ledger's line before the message is handed over, and deleted after the agency's
/// content period. The ledger's line stays. What was received is kept apart (<see cref="InterfaceMessageContent"/>).
/// </summary>
/// <remarks>
/// It names its record, so an order that removes the record finds it (court-order class <c>Sent</c>), and nobody opens it but through a line of
/// the ledger that they are shown, about a record that they may see. It has an id of its own, by which an order takes it away and leaves the line.
/// </remarks>
public sealed class InterfaceSentContent : IMultiTenant, IAgencyOwned
{
    public Guid Id { get; private set; }
    public Guid MessageId { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>See <see cref="Common.RestrictableRecordTypes"/>.</summary>
    public string RecordType { get; private set; } = string.Empty;

    public Guid RecordId { get; private set; }

    /// <summary>The content as the field protector stored it: the key's id, a nonce, a tag and the cipher text.</summary>
    public byte[] Protected { get; private set; } = [];

    /// <summary>When the message was last handed over: its period is counted from then.</summary>
    public DateTime HandedOverUtc { get; private set; }

    private InterfaceSentContent() { } // EF Core materialization.

    /// <summary>What the protector binds it to: only this message's row opens it.</summary>
    public static string ProtectionContext(Guid messageId) => $"InterfaceSentContents:{messageId:D}";

    /// <summary>What message <paramref name="messageId"/> about the record of <paramref name="state"/> says, protected.</summary>
    public static InterfaceSentContent For(InterfaceSendState state, Guid messageId, byte[] protectedContent, DateTime nowUtc)
    {
        if (messageId == Guid.Empty)
            throw new ArgumentException("What was sent is of a message.", nameof(messageId));
        if (protectedContent is not { Length: > 0 })
            throw new ArgumentException("Stored content is protected first.", nameof(protectedContent));
        return new InterfaceSentContent
        {
            Id = Guid.NewGuid(),
            MessageId = messageId,
            JurisdictionId = state.JurisdictionId,
            AgencyId = state.AgencyId,
            RecordType = state.RecordType,
            RecordId = state.RecordId,
            Protected = protectedContent,
            HandedOverUtc = nowUtc,
        };
    }

    /// <summary>The same message is handed over again.</summary>
    public void HandedOverAgain(DateTime nowUtc) => HandedOverUtc = nowUtc;
}
