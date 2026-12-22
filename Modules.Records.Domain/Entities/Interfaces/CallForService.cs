using System.Text;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>
/// What dispatch's disposition says about a report (roadmap 1G.0, D13), as the agency's crosswalk maps it. PR 5b makes the
/// suggestion "New report from call" from a call that needs one and has none.
/// </summary>
public enum CallReportNeed
{
    /// <summary>The call has no disposition yet, or the mapping makes no field of it.</summary>
    NotSaid = 0,

    Needed,
    NotNeeded,
}

/// <summary>
/// What one message says of a call, as dispatch sent it (D10): the call's own fields, cleaned (<see cref="CallForService.Clean"/>)
/// and within their lengths. The caller and the remarks are not here: they are kept apart (<see cref="CallRemarks"/>, D11).
/// </summary>
public sealed record CallForServiceDetails
{
    public required string CallNumber { get; init; }

    /// <summary>The source's own unchanging identifier of the call, when it sends one beside the number people use.</summary>
    public string? SourceCallId { get; init; }

    /// <summary>The report number dispatch issued, when it issues them (D12): kept on the call, never made the report's own.</summary>
    public string? DispatchReportNumber { get; init; }

    public required DateTime CallReceivedUtc { get; init; }
    public DateTime? DispatchedUtc { get; init; }
    public DateTime? EnrouteUtc { get; init; }
    public DateTime? ArrivedUtc { get; init; }
    public DateTime? ClearedUtc { get; init; }

    public required string TypeReceived { get; init; }

    /// <summary>The source's code for the type received, as the call-type crosswalk matches it: what the mark for a child follows (D11).</summary>
    public required string TypeReceivedKey { get; init; }

    public string? TypeClosed { get; init; }

    /// <summary>The source's code for the type as closed; required with <see cref="TypeClosed"/>.</summary>
    public string? TypeClosedKey { get; init; }

    public string? Priority { get; init; }
    public string? Address { get; init; }
    public string? PlaceName { get; init; }
    public string? City { get; init; }
    public string? Units { get; init; }
    public string? Officers { get; init; }

    /// <summary>Our user the officer crosswalk maps the call's first officer to, when it does.</summary>
    public Guid? OfficerUserId { get; init; }

    /// <summary>Our unit the unit crosswalk maps the call's first unit to, when it does.</summary>
    public Guid? UnitId { get; init; }

    public string? Disposition { get; init; }
    public CallReportNeed ReportNeed { get; init; }
}

/// <summary>
/// Which of two messages about a call is newer (D10, "the newest by the source's own sequence or time wins"): by the source's
/// update sequence when both have one, then by the source's time of the update when both have one, then by when we received
/// them and their place in the file.
/// </summary>
/// <param name="Sequence">The source's own count of the call's updates.</param>
/// <param name="UpdatedUtc">The source's time of the update.</param>
/// <param name="ReceivedUtc">When what the message says came to us (<see cref="InterfaceMessage.OrderedAtUtc"/>): a file uploaded again is as old as when it first came.</param>
/// <param name="Position">Its place in the file it came in; 0 for a message handed in on its own.</param>
public readonly record struct CallUpdateStamp(int? Sequence, DateTime? UpdatedUtc, DateTime ReceivedUtc, int Position)
{
    /// <summary>True when this message is older than <paramref name="held"/>, the newest already applied to the call.</summary>
    public bool IsOlderThan(CallUpdateStamp held)
    {
        if (Sequence is { } mine && held.Sequence is { } theirs && mine != theirs)
            return mine < theirs;
        if (UpdatedUtc is { } at && held.UpdatedUtc is { } heldAt && at != heldAt)
            return at < heldAt;
        return ReceivedUtc != held.ReceivedUtc ? ReceivedUtc < held.ReceivedUtc : Position < held.Position;
    }
}

/// <summary>
/// A call for service as dispatch keeps it (roadmap 1G.0, D10, D11, D12; item 4.6; <c>Documents/specs/1G.0-interface-engine.md</c>,
/// "As built: PR 5a"): dispatch's record, not one of ours. It is read-only here: only the inbound worker writes it, from a
/// message of the connection it came on, a newer message replaces it whole, and a person never edits it. It becomes part of
/// our records only when a person starts a report from it (<see cref="CallIncidentLink"/>).
/// </summary>
/// <remarks>
/// <para>
/// Identity. A call is known by its connection and the source's own identifier, or by its call number when the source sends
/// none (<see cref="SourceKey"/>). Some systems start their numbers again (each year or month, or when a counter runs out), so the same
/// number with a received time more than <see cref="SameNumberWithin"/> away is another call (<see cref="SourceKeyUse"/>); a
/// source's own identifier is never used twice. A mapping may begin or stop reading that identifier while calls are held
/// (<see cref="MatchAcrossKeys"/>): the call held under the one is the call that comes under the other, never a second one.
/// </para>
/// <para>
/// Who sees it is <c>WhereVisibleTo</c> (D11): <c>call.read</c>; a call linked to reports only for who can see every one of them;
/// and a call whose type the agency's crosswalk does not mark as general only for who sees juvenile records. The mark is not on
/// the row: the row keeps the source's own type codes (<see cref="TypeReceivedKey"/>, <see cref="TypeClosedKey"/>) and every read
/// asks the crosswalk, so an answer changed today covers the calls already held.
/// </para>
/// <para>
/// It raises no event and has no history of its own: each message that changed it is kept, with its outcome, and names it
/// (<see cref="InterfaceMessageRecord"/>). It is never soft deleted.
/// </para>
/// </remarks>
public sealed class CallForService : AggregateRoot, IMultiTenant, IAgencyOwned
{
    /// <summary>As long as the number an incident keeps of its call (<c>IncidentDetails.CFSNum</c>), which it fills.</summary>
    public const int CallNumberMaxLength = 30;
    public const int SourceCallIdMaxLength = 64;
    public const int SourceKeyMaxLength = SourceCallIdMaxLength + 3;
    public const int DispatchReportNumberMaxLength = 30;
    public const int TypeMaxLength = 100;
    public const int TypeKeyMaxLength = InterfaceCrosswalkEntry.TheirValueMaxLength;
    public const int PriorityMaxLength = 20;
    public const int AddressMaxLength = 200;
    public const int PlaceNameMaxLength = 100;
    public const int CityMaxLength = 100;
    public const int UnitsMaxLength = 500;
    public const int OfficersMaxLength = 500;
    public const int DispositionMaxLength = 100;
    public const int ReportNeedMaxLength = 16;

    /// <summary>
    /// Two calls of one number received further apart than this are two calls: the source started its numbers again. Shorter
    /// than a month, so numbers that start again each month are told apart; far longer than dispatch corrects a time received
    /// by. A source that starts them again sooner has to send an identifier of its own.
    /// </summary>
    public static readonly TimeSpan SameNumberWithin = TimeSpan.FromDays(14);

    /// <summary>
    /// How near two times received are for a call held by its number and one named by an identifier to be one call
    /// (<see cref="MatchAcrossKeys"/>): a call sent again keeps its time, and a source that has to send identifiers may use a number
    /// again the next day.
    /// </summary>
    public static readonly TimeSpan SameCallAcrossKeysWithin = TimeSpan.FromHours(1);

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid ConnectionId { get; private set; }

    /// <summary>What the call is known by on its connection: <c>id:</c> and the source's identifier, or <c>no:</c> and the call number, in upper case.</summary>
    public string SourceKey { get; private set; } = string.Empty;

    /// <summary>Which call of that number this is, from 1: above 1 once the source started its numbers again.</summary>
    public int SourceKeyUse { get; private set; }

    public string CallNumber { get; private set; } = string.Empty;
    public string? SourceCallId { get; private set; }
    public string? DispatchReportNumber { get; private set; }

    public DateTime CallReceivedUtc { get; private set; }
    public DateTime? DispatchedUtc { get; private set; }
    public DateTime? EnrouteUtc { get; private set; }
    public DateTime? ArrivedUtc { get; private set; }
    public DateTime? ClearedUtc { get; private set; }

    public string TypeReceived { get; private set; } = string.Empty;
    public string TypeReceivedKey { get; private set; } = string.Empty;
    public string? TypeClosed { get; private set; }
    public string? TypeClosedKey { get; private set; }
    public string? Priority { get; private set; }
    public string? Address { get; private set; }
    public string? PlaceName { get; private set; }
    public string? City { get; private set; }
    public string? Units { get; private set; }
    public string? Officers { get; private set; }
    public Guid? OfficerUserId { get; private set; }
    public Guid? UnitId { get; private set; }
    public string? Disposition { get; private set; }
    public CallReportNeed ReportNeed { get; private set; }

    /// <summary>Whether dispatch sent a caller, and remarks: what a reader without <c>call.remarks</c> is told of them, and no more.</summary>
    public bool HasCaller { get; private set; }
    public bool HasRemarks { get; private set; }

    /// <summary>The newest message applied: its place in the order of updates (<see cref="CallUpdateStamp"/>).</summary>
    public int? UpdateSequence { get; private set; }
    public DateTime? SourceUpdatedUtc { get; private set; }
    public DateTime LastMessageReceivedUtc { get; private set; }
    public int LastMessagePosition { get; private set; }

    /// <summary>
    /// When the call first came to us (<see cref="CallUpdateStamp.ReceivedUtc"/>), which its keeping is counted from: a call
    /// deleted and brought back by its old file is as old as that file. Not when dispatch received it
    /// (<see cref="CallReceivedUtc"/>).
    /// </summary>
    public DateTime FirstHeldUtc { get; private set; }

    /// <summary>When a message last changed it here.</summary>
    public DateTime LastChangedUtc { get; private set; }

    private CallForService() { } // EF Core materialization.

    /// <summary>What a call is known by on its connection (<see cref="SourceKey"/>): the source's identifier when it sends one, else the number.</summary>
    public static string KeyOf(string? sourceCallId, string callNumber) =>
        string.IsNullOrWhiteSpace(sourceCallId)
            ? "no:" + callNumber.Trim().ToUpperInvariant()
            : "id:" + sourceCallId.Trim().ToUpperInvariant();

    /// <summary>True when the source knows the call by an identifier of its own, which it never uses for another call.</summary>
    public static bool IsSourceIdentifier(string sourceKey) => sourceKey.StartsWith("id:", StringComparison.Ordinal);

    /// <summary>
    /// The call <paramref name="details"/> tells of among <paramref name="sameKey"/>, the connection's calls of the same
    /// <see cref="SourceKey"/>: the one the source's identifier names, or the one of that number received nearest to it and
    /// within <see cref="SameNumberWithin"/>; null for a call not held yet.
    /// </summary>
    public static CallForService? Match(IEnumerable<CallForService> sameKey, CallForServiceDetails details) =>
        IsSourceIdentifier(KeyOf(details.SourceCallId, details.CallNumber))
            ? sameKey.FirstOrDefault()
            : sameKey.Where(c => (c.CallReceivedUtc - details.CallReceivedUtc).Duration() <= SameNumberWithin)
                .OrderBy(c => (c.CallReceivedUtc - details.CallReceivedUtc).Duration())
                .FirstOrDefault();

    /// <summary>
    /// The call <paramref name="details"/> tells of among <paramref name="sameNumber"/>, the connection's calls of the same number,
    /// when none is held under its own <see cref="SourceKey"/>: one kept by its number alone, for a message that names the
    /// source's identifier, and one kept by its identifier for a message that names none. Null when there is none within
    /// <see cref="SameCallAcrossKeysWithin"/>. Two calls that each have an identifier are never one call.
    /// </summary>
    public static CallForService? MatchAcrossKeys(IEnumerable<CallForService> sameNumber, CallForServiceDetails details) =>
        sameNumber.Where(c => c.IsKnownAcrossKeysBy(details))
            .OrderBy(c => (c.CallReceivedUtc - details.CallReceivedUtc).Duration())
            .FirstOrDefault();

    private bool IsKnownAcrossKeysBy(CallForServiceDetails details) =>
        IsSourceIdentifier(SourceKey) != IsSourceIdentifier(KeyOf(details.SourceCallId, details.CallNumber))
        && KeyOf(null, CallNumber) == KeyOf(null, details.CallNumber)
        && (CallReceivedUtc - details.CallReceivedUtc).Duration() <= SameCallAcrossKeysWithin;

    /// <summary>A call not held yet, from the first message of it.</summary>
    /// <param name="use">1, or one more than the last call of the same number on the connection (<see cref="SourceKeyUse"/>).</param>
    public static CallForService Receive(
        Guid jurisdictionId, Guid agencyId, Guid connectionId, int use, CallForServiceDetails details, CallUpdateStamp stamp, DateTime nowUtc)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty || connectionId == Guid.Empty)
            throw new ArgumentException("A call belongs to an agency's connection.");
        if (use < 1)
            throw new ArgumentOutOfRangeException(nameof(use), "A number's calls are counted from 1.");
        var call = new CallForService
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            ConnectionId = connectionId,
            SourceKey = KeyOf(details.SourceCallId, details.CallNumber),
            SourceKeyUse = use,
            FirstHeldUtc = stamp.ReceivedUtc,
        };
        call.Take(details, stamp, nowUtc);
        return call;
    }

    /// <summary>
    /// Replaces the call by a newer message of it (D10); a message older than the newest applied changes nothing and answers
    /// false (<see cref="InterfaceMessageOutcome.Superseded"/>). A message says the whole call: a field it leaves out is emptied,
    /// but for the source's identifier, which once known stays what the call is known by (<see cref="MatchAcrossKeys"/>).
    /// </summary>
    public bool Update(CallForServiceDetails details, CallUpdateStamp stamp, DateTime nowUtc)
    {
        var key = KeyOf(details.SourceCallId, details.CallNumber);
        if (key != SourceKey && !IsKnownAcrossKeysBy(details))
            throw new ArgumentException("The message is about another call.", nameof(details));
        if (stamp.IsOlderThan(Stamp))
            return false;
        if (key != SourceKey && IsSourceIdentifier(key))
        {
            SourceKey = key;
            SourceKeyUse = 1;
        }
        Take(IsSourceIdentifier(key) ? details : details with { SourceCallId = SourceCallId }, stamp, nowUtc);
        return true;
    }

    /// <summary>The newest message applied, as an update is compared with it.</summary>
    public CallUpdateStamp Stamp => new(UpdateSequence, SourceUpdatedUtc, LastMessageReceivedUtc, LastMessagePosition);

    /// <summary>Says whether dispatch sent a caller and remarks, which <see cref="CallRemarks"/> keeps.</summary>
    public void SetHeldApart(bool hasCaller, bool hasRemarks)
    {
        HasCaller = hasCaller;
        HasRemarks = hasRemarks;
    }

    /// <summary>A person never deletes a call: it is dispatch's record, and the agency's own period clears it.</summary>
    public override void SoftDelete(Guid userId) =>
        throw new DomainException("call.never-deleted", "A call for service is dispatch's record: it is never deleted by a person.");

    /// <summary>
    /// Text as it may be stored and shown: trimmed, each control character a space (a line break too, unless
    /// <paramref name="keepLines"/>); null when nothing is left. A NUL, which the database cannot store as text, can come in a
    /// JSON file's escapes.
    /// </summary>
    public static string? Clean(string? text, bool keepLines = false)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        if (keepLines)
            text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
            builder.Append(char.IsControl(c) && !(keepLines && c is '\n' or '\t') ? ' ' : c);
        var cleaned = builder.ToString().Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }

    private void Take(CallForServiceDetails details, CallUpdateStamp stamp, DateTime nowUtc)
    {
        CallNumber = Needed(details.CallNumber, CallNumberMaxLength, "call number");
        SourceCallId = Within(details.SourceCallId, SourceCallIdMaxLength, "source identifier");
        DispatchReportNumber = Within(details.DispatchReportNumber, DispatchReportNumberMaxLength, "dispatch report number");
        CallReceivedUtc = Utc(details.CallReceivedUtc);
        DispatchedUtc = Utc(details.DispatchedUtc);
        EnrouteUtc = Utc(details.EnrouteUtc);
        ArrivedUtc = Utc(details.ArrivedUtc);
        ClearedUtc = Utc(details.ClearedUtc);
        TypeReceived = Needed(details.TypeReceived, TypeMaxLength, "type");
        TypeReceivedKey = Needed(details.TypeReceivedKey, TypeKeyMaxLength, "type's code");
        TypeClosed = Within(details.TypeClosed, TypeMaxLength, "type as closed");
        TypeClosedKey = Within(details.TypeClosedKey, TypeKeyMaxLength, "closed type's code");
        // The mark for a child follows both types' codes (D11): a closed type with no code would be a type no mark covers.
        if (TypeClosed is not null && TypeClosedKey is null)
            throw new ArgumentException("A call's type as closed comes with its code.", nameof(details));
        Priority = Within(details.Priority, PriorityMaxLength, "priority");
        Address = Within(details.Address, AddressMaxLength, "address");
        PlaceName = Within(details.PlaceName, PlaceNameMaxLength, "place name");
        City = Within(details.City, CityMaxLength, "city");
        Units = Within(details.Units, UnitsMaxLength, "units");
        Officers = Within(details.Officers, OfficersMaxLength, "officers");
        OfficerUserId = details.OfficerUserId;
        UnitId = details.UnitId;
        Disposition = Within(details.Disposition, DispositionMaxLength, "disposition");
        ReportNeed = details.ReportNeed;
        UpdateSequence = stamp.Sequence;
        SourceUpdatedUtc = stamp.UpdatedUtc;
        LastMessageReceivedUtc = stamp.ReceivedUtc;
        LastMessagePosition = stamp.Position;
        LastChangedUtc = nowUtc;
    }

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static DateTime? Utc(DateTime? value) => value is { } at ? Utc(at) : null;

    private static string Needed(string? value, int max, string what) =>
        Within(value, max, what) ?? throw new ArgumentException($"A call has a {what}.");

    private static string? Within(string? value, int max, string what)
    {
        var cleaned = Clean(value);
        return cleaned is { Length: var length } && length > max
            ? throw new ArgumentException($"A call's {what} is at most {max} characters.") // The mapping checked it: never the value.
            : cleaned;
    }
}

/// <summary>
/// A call's caller and remarks (roadmap 1G.0, D11), kept apart from the call and encrypted by the field protector, bound to the
/// call: dispatch remarks often hold query results (criminal justice information), and a 9-1-1 caller's identity is
/// confidential. Only the read that takes <c>call.remarks</c> opens them, one call at a time, and each opening is audited. No
/// list, search or report reads this table.
/// </summary>
public sealed class CallRemarks
{
    public const int CallerNameMaxLength = 200;
    public const int CallerPhoneMaxLength = 40;
    public const int CallerAddressMaxLength = 200;

    /// <summary>The longest remarks kept: a long call's log. A longer one holds the message for a person, never cut.</summary>
    public const int RemarksMaxLength = 100_000;

    public Guid CallId { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The caller and the remarks, as JSON, encrypted by the field protector.</summary>
    public byte[] Protected { get; private set; } = [];

    public DateTime StoredUtc { get; private set; }

    private CallRemarks() { } // EF Core materialization.

    /// <summary>What the protector binds a call's remarks to: only this call's row opens them.</summary>
    public static string ProtectionContext(Guid callId) => $"CallRemarks:{callId:D}";

    public static CallRemarks For(CallForService call, byte[] protectedContent, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(call);
        var remarks = new CallRemarks { CallId = call.Id, JurisdictionId = call.JurisdictionId, AgencyId = call.AgencyId };
        remarks.Replace(protectedContent, nowUtc);
        return remarks;
    }

    /// <summary>Replaces them with a newer message's.</summary>
    public void Replace(byte[] protectedContent, DateTime nowUtc)
    {
        if (protectedContent is not { Length: > 0 })
            throw new ArgumentException("A call's caller and remarks are protected first.", nameof(protectedContent));
        Protected = protectedContent;
        StoredUtc = nowUtc;
    }
}
