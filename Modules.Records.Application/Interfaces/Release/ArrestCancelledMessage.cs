using System.Text.Json;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Release;

/// <summary>
/// The <c>arrest-cancelled</c> message type, version 1 (roadmap 1G.0 PR 13b, D23, D26): an arrest that the jail was sent has been voided before the person was booked, so nobody
/// is to be booked under it. It names the arrest and nobody in it: the jail has the rest from the message it cancels.
/// </summary>
/// <remarks>
/// No rule sends it. It takes the place of <c>arrest-for-booking</c> where that is due and the arrest is gone (<see cref="InterfaceOutbound"/>), goes the same way under the same
/// limits, and is one of the same record's messages: its number rises with theirs. It says why no more than that the arrest was voided. It is never sent of an arrest that a court order takes away or closes:
/// to tell a system the order does not name that the arrest existed is itself a release (D23).
/// </remarks>
public static class ArrestCancelledMessage
{
    public const string Key = "arrest-cancelled";

    public static readonly InterfaceMessageType Type = new(Key, 1, InterfaceDirection.Outbound, "Arrest cancelled",
        "An arrest the jail was sent was voided before the person was booked. It names the arrest and nobody in it.")
    {
        RecordKind = RestrictableRecordTypes.Arrest,
        CarriesVictims = false,
        GoesBeforeApproval = true,
        Fields = ArrestForBookingMessage.Type.Fields
            .Where(f => f.Key is ArrestForBookingMessage.Agency or ArrestForBookingMessage.AgencyOri or ArrestForBookingMessage.ArrestNumber).ToList(),
    };

    /// <summary>
    /// The message for <paramref name="source"/>, with the fields <paramref name="release"/> lets go and no other. Called by <see cref="InterfaceOutbound"/> alone
    /// (<c>InterfaceReleaseGuardTests</c>); a decision that withholds, or one about another record, throws.
    /// </summary>
    internal static InterfaceOutboundMessage Build(InterfaceRelease release, ArrestCancelledSource source)
    {
        release.Require(Type, RestrictableRecordTypes.Arrest, source.ArrestId);
        var sent = Type.Fields.Where(f => release.Fields.Contains(f.Key) && !string.IsNullOrWhiteSpace(source.Values.GetValueOrDefault(f.Key))).ToList();
        if (Type.Fields.FirstOrDefault(f => f.Required && !sent.Contains(f)) is { } missing)
            throw new InvalidOperationException($"An {Type.Key} message cannot go without {missing.Key}.");

        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("message-type", Type.Key);
            json.WriteNumber("message-version", Type.Version);
            foreach (var field in sent)
                json.WriteString(field.Key, source.Values[field.Key]!.Trim());
            json.WriteEndObject();
        }
        return new InterfaceOutboundMessage(Type, source.ArrestId, source.Version, stream.ToArray(), sent.Select(f => f.Key).ToList(), PeopleNameIds: []);
    }
}

/// <summary>A voided arrest as it is read to be cancelled: whose it was and its number. Read by <see cref="ArrestForBookingReader"/>.</summary>
internal sealed record ArrestCancelledSource(Guid ArrestId, long Version, IReadOnlyDictionary<string, string?> Values)
{
    /// <summary>Never what it holds: a log line may quote it.</summary>
    public override string ToString() => $"Voided arrest {ArrestId}, version {Version}";
}

/// <summary>What of a record the connection was handed before, as the send state has it (PR 12b): what a look at the record as it stands now goes by.</summary>
/// <param name="Before">Something of it was handed over: what must now be held back is told of also when the message is no longer for the record (D23).</param>
/// <param name="TheyMayHaveIt">
/// The other system has it, or may have: it took a message of the record, or one was handed over that it has not answered, whatever it said of a later one. Not where it refused each one.
/// </param>
public readonly record struct InterfaceHandedOver(bool Before, bool TheyMayHaveIt)
{
    public static readonly InterfaceHandedOver Nothing;

    public static InterfaceHandedOver Of(InterfaceSendState state) =>
        new(state.Messages > 0, (state.SentMessageId ?? state.PendingMessageId ?? state.UnansweredMessageId) is not null);
}
