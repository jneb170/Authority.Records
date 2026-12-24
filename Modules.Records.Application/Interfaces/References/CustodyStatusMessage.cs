using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.References;

/// <summary>
/// The <c>custody-status</c> message type, version 1 (roadmap 1G.0 PR 13b, D24): what a jail's system says of one arrest it was sent, in our own fixed
/// contract. It names the arrest as our message to it did, and gives the booking number, where the person stands with the jail, or both, and since when.
/// </summary>
/// <remarks>
/// It is not mapped: the jail's vendor builds to our document (<c>Documents/interface-contracts/signed-https.md</c>), which it does anyway to take what we
/// send. It has no field for the person: whoever sends it has them from us. What a message of it carries is deleted with its outcome, whatever that is
/// (<see cref="InterfaceMessageType.ContentGoesWithOutcome"/>).
/// </remarks>
public static partial class CustodyStatusMessage
{
    public const string Key = "custody-status";

    public const string Record = "record", AsOf = "as-of", BookingNumber = "booking-number", Status = "status";

    /// <summary>How far ahead of ours the other system's clock may be. A time further on would keep out everything it says until then.</summary>
    public static readonly TimeSpan ClocksApart = TimeSpan.FromMinutes(10);

    public static readonly InterfaceCodeList Statuses = new("jail-custody-status", "Where the person stands with the jail",
        JailCustodyStatuses.All.Select(s => new InterfaceCode(s.Code, s.Label)).ToList());

    public static readonly InterfaceMessageType Type = new(Key, 1, InterfaceDirection.Inbound, "Booking number and custody status",
        "What the jail says of one arrest it was sent: the booking number, whether it holds the person, and since when. It is shown on the arrest beside "
        + "the jail's name, and changes nothing of the arrest.")
    {
        ContentGoesWithOutcome = true,
        Fields =
        [
            new(Record, "The arrest, exactly as the header Interface-Record of the message about it named it", InterfaceFieldKind.Text, Required: true, MaxLength: 80),
            new(AsOf, "When what this message says became so", InterfaceFieldKind.Instant, Required: true),
            new(BookingNumber, "The number the jail has the person under", InterfaceFieldKind.Text, MaxLength: InterfaceOutsideReference.ValueMaxLength),
            new(Status, "Where the person stands with the jail", InterfaceFieldKind.Code, MaxLength: 40, CodeList: Statuses),
        ],
    };

    /// <summary>The record as a message to the other system names it (<see cref="InterfaceDelivery.RecordKey"/>).</summary>
    public static string RecordKeyOf(string recordType, Guid recordId) => $"{recordType}:{recordId:N}";

    /// <summary>
    /// What <paramref name="item"/> says, or why it says nothing that can be used, in plain words that quote nothing of it. All of it is asked here, before
    /// anything of ours is looked for, so that what the other system is told never depends on what the agency has.
    /// </summary>
    public static bool TryRead(InterfaceReadItem item, DateTime nowUtc, [NotNullWhen(true)] out CustodyStatusSaid? said, [NotNullWhen(false)] out CustodyStatusProblem? problem)
    {
        ArgumentNullException.ThrowIfNull(item);
        said = null;
        problem = null;
        var (record, asOf, number, status) = (Text(Record), Text(AsOf), Text(BookingNumber), Text(Status));
        if (record is null || asOf is null)
            problem = Missing($"A {Key} message needs {Record} and {AsOf}.");
        else if (number is null && status is null)
            problem = Missing($"A {Key} message gives {BookingNumber}, {Status} or both.");
        else if (ArrestOf(record) is not { } arrestId)
            problem = NotRead($"{Record} does not name an arrest as our message did, in the header Interface-Record.");
        else if (!Offset().IsMatch(asOf) || InterfaceMappingRunner.ReadInstant(asOf, InterfaceDatePattern.Iso8601, TimeZoneInfo.Utc) is not { } asOfUtc)
            problem = NotRead($"{AsOf} is not a date and time in ISO 8601 with its offset.");
        else if (asOfUtc > nowUtc + ClocksApart)
            problem = NotRead($"{AsOf} is in the future.");
        else if (number is not null && !InterfaceOutsideReference.IsNumber(number))
            problem = NotRead($"{BookingNumber} is not a number: up to {InterfaceOutsideReference.ValueMaxLength} letters, digits and - . _ / : #, with a digit and no space.");
        else if (status is not null && Statuses.Ours(status) is null)
            problem = NotRead($"{Status} is none of the codes of this contract.");
        else
            said = new CustodyStatusSaid(arrestId, asOfUtc, number, Statuses.Ours(status));
        return said is not null;

        string? Text(string key) => item.Fields.GetValueOrDefault(key)?.Trim() is { Length: > 0 } text ? text : null;
        static CustodyStatusProblem Missing(string reason) => new(InterfaceHeldCause.RequiredFieldMissing, reason);
        static CustodyStatusProblem NotRead(string reason) => new(InterfaceHeldCause.ValueNotRead, reason);
    }

    private static Guid? ArrestOf(string record) =>
        record.Split(':') is [var type, var id] && string.Equals(type, RestrictableRecordTypes.Arrest, StringComparison.OrdinalIgnoreCase)
        && Guid.TryParseExact(id, "N", out var arrestId) && arrestId != Guid.Empty
            ? arrestId
            : null;

    [GeneratedRegex(@"(Z|[+-][0-9]{2}:[0-9]{2})\z", RegexOptions.CultureInvariant)]
    private static partial Regex Offset();
}

/// <summary>What a jail's system said of one arrest. Never logged: a booking number leads to a person.</summary>
/// <param name="Status">One of <see cref="JailCustodyStatuses"/>, or null when it gave only the number.</param>
public sealed record CustodyStatusSaid(Guid ArrestId, DateTime AsOfUtc, string? BookingNumber, string? Status)
{
    public override string ToString() => nameof(CustodyStatusSaid);
}

/// <summary>Why a message says nothing that can be used, in plain words.</summary>
public sealed record CustodyStatusProblem(InterfaceHeldCause Cause, string Reason);
