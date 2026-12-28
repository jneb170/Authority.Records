using System.Globalization;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Calls;

/// <summary>A call's caller and remarks as dispatch sent them (D11): what <see cref="CallRemarks"/> keeps encrypted. Never logged.</summary>
public sealed record CallRemarksContent(string? CallerName, string? CallerPhone, string? CallerAddress, string? Remarks)
{
    public bool HasCaller => CallerName is not null || CallerPhone is not null || CallerAddress is not null;

    /// <summary>Whether there is a caller and remarks, never what they say.</summary>
    public override string ToString() => $"Caller {(HasCaller ? "given" : "not given")}, remarks {(Remarks is null ? "none" : "given")}";

    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(this, Json);

    public static CallRemarksContent FromJson(ReadOnlySpan<byte> json) =>
        JsonSerializer.Deserialize<CallRemarksContent>(json, Json) ?? throw new InvalidOperationException("A call's remarks were stored empty.");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

/// <summary>
/// The <c>call-for-service</c> message type, version 1 (roadmap 1G.0 PR 5a, D10): one call as a dispatch system keeps it, in our
/// words, and what a mapped message becomes. A connector's file is read into the source's own fields; the connection's mapping
/// makes these of them.
/// </summary>
/// <remarks>
/// A message says the whole call as it now stands: a newer one replaces every field, and a field it leaves out is emptied.
/// The text fields keep dispatch's own words; the code fields beside them (<see cref="TypeReceivedCode"/>,
/// <see cref="TypeClosedCode"/>, <see cref="DispositionCode"/>, <see cref="Officer"/>, <see cref="Unit"/>) say what they mean to the
/// agency, each through a crosswalk. The two type codes are required beside their text and made by the crosswalk alone, because
/// they decide who sees the call (D11): a type nobody has answered holds its calls, and one answered anything but "general"
/// is shown only to who sees juvenile records.
/// </remarks>
public static class CallForServiceMessage
{
    public const string Key = "call-for-service";

    public const string CallNumber = "call-number", CallId = "call-id", UpdateSequence = "update-sequence", UpdatedAt = "updated-at",
        DispatchReportNumber = "report-number", ReceivedAt = "received-at", DispatchedAt = "dispatched-at", EnrouteAt = "enroute-at",
        ArrivedAt = "arrived-at", ClearedAt = "cleared-at", TypeReceived = "type-received", TypeReceivedCode = "type-received-code",
        TypeClosed = "type-closed", TypeClosedCode = "type-closed-code", Priority = "priority", Address = "address", PlaceName = "place-name",
        City = "city", Units = "units", Unit = "unit", Officers = "officers", Officer = "officer", Disposition = "disposition",
        DispositionCode = "disposition-code", CallerName = "caller-name", CallerPhone = "caller-phone", CallerAddress = "caller-address",
        Remarks = "remarks";

    /// <summary>The crosswalk that says who sees a call by its type (D11), its list key and its codes.</summary>
    public const string TypeListKey = "call-type", GeneralType = "general", AboutChildType = "about-child";

    public const string DispositionListKey = "call-disposition", ReportNeeded = "report-needed", NoReport = "no-report";

    public const string OfficerListKey = "agency-officer", UnitListKey = "agency-unit";

    /// <summary>
    /// What a call type means for who sees the call (D11). Only "general" shows it to every reader of calls; any other answer,
    /// "unknown" and "not recorded" included, keeps it to who sees juvenile records.
    /// </summary>
    public static readonly InterfaceCodeList CallTypes = new(TypeListKey, "Who sees a call of this type",
    [
        new(GeneralType, "Everyone who reads calls"),
        new(AboutChildType, "About a child: only who sees juvenile records"),
    ]);

    /// <summary>What a disposition says about a report (D13).</summary>
    public static readonly InterfaceCodeList Dispositions = new(DispositionListKey, "Call disposition",
    [
        new(ReportNeeded, "Report needed"),
        new(NoReport, "No report"),
    ]);

    public static readonly InterfaceCodeList OfficersOfAgency = new(OfficerListKey, "Officer", []) { Source = InterfaceCodeSource.AgencyUsers };

    public static readonly InterfaceCodeList UnitsOfAgency = new(UnitListKey, "Unit", []) { Source = InterfaceCodeSource.AgencyUnits };

    public static readonly InterfaceMessageType Type = new(
        Key, 1, InterfaceDirection.Inbound, "Call for service",
        "One call for service as the dispatch system keeps it now: a newer message about the same call replaces it.")
    {
        ContentPermission = Permissions.CallRemarks,
        ContentMayTellOfAChild = true,
        AcceptanceKinds = [Interfaces.Acceptance.InterfaceAcceptanceRegistry.ReportDraft, Interfaces.Acceptance.InterfaceAcceptanceRegistry.ReportCorrection],
        Fields =
        [
            new(CallNumber, "Call number", InterfaceFieldKind.Text, Required: true, MaxLength: CallForService.CallNumberMaxLength)
                { Aliases = ["cfs", "cfs number", "cfs num", "cfsnum", "call no", "call num", "event number", "incident number", "number"] },
            new(CallId, "Dispatch's own id of the call", InterfaceFieldKind.Text, MaxLength: CallForService.SourceCallIdMaxLength)
                { Aliases = ["id", "event id", "cad id", "unique id"] },
            new(UpdateSequence, "Update number", InterfaceFieldKind.WholeNumber, Minimum: 0) { Aliases = ["sequence", "revision", "version", "update no"] },
            new(UpdatedAt, "Last updated", InterfaceFieldKind.Instant) { Aliases = ["updated", "last update", "modified", "last modified", "changed at"] },
            new(DispatchReportNumber, "Report number dispatch issued", InterfaceFieldKind.Text, MaxLength: CallForService.DispatchReportNumberMaxLength)
                { Aliases = ["case number", "case no", "report no", "rms number"] },
            new(ReceivedAt, "Received", InterfaceFieldKind.Instant, Required: true)
                { Aliases = ["received", "call time", "call received", "created", "time received", "date time", "call date"] },
            new(DispatchedAt, "Dispatched", InterfaceFieldKind.Instant) { Aliases = ["dispatched", "dispatch time", "time dispatched"] },
            new(EnrouteAt, "En route", InterfaceFieldKind.Instant) { Aliases = ["enroute", "en route", "time enroute"] },
            new(ArrivedAt, "Arrived", InterfaceFieldKind.Instant) { Aliases = ["arrived", "on scene", "onscene", "arrival", "time arrived"] },
            new(ClearedAt, "Cleared", InterfaceFieldKind.Instant) { Aliases = ["cleared", "closed", "clear time", "time cleared", "completed"] },
            new(TypeReceived, "Type as received", InterfaceFieldKind.Text, Required: true, MaxLength: CallForService.TypeMaxLength)
                { Aliases = ["call type", "nature", "type", "initial type", "nature of call", "event type"] },
            new(TypeReceivedCode, "Who sees the type received", InterfaceFieldKind.Code, Required: true, MaxLength: 40, CodeList: CallTypes)
                { CrosswalkOnly = true, Aliases = ["type received", "call type", "nature", "type", "initial type", "nature of call", "event type"] },
            new(TypeClosed, "Type as closed", InterfaceFieldKind.Text, MaxLength: CallForService.TypeMaxLength)
                { Aliases = ["closed type", "final type", "final call type", "closing type"] },
            new(TypeClosedCode, "Who sees the type as closed", InterfaceFieldKind.Code, MaxLength: 40, CodeList: CallTypes)
                { CrosswalkOnly = true, RequiredWith = TypeClosed, Aliases = ["type closed", "closed type", "final type", "final call type", "closing type"] },
            new(Priority, "Priority", InterfaceFieldKind.Text, MaxLength: CallForService.PriorityMaxLength) { Aliases = ["pri", "call priority"] },
            new(Address, "Address", InterfaceFieldKind.Text, MaxLength: CallForService.AddressMaxLength)
                { Aliases = ["location", "street", "call address", "incident address"] },
            new(PlaceName, "Place name", InterfaceFieldKind.Text, MaxLength: CallForService.PlaceNameMaxLength)
                { Aliases = ["common place", "common name", "business", "premise"] },
            new(City, "City", InterfaceFieldKind.Text, MaxLength: CallForService.CityMaxLength) { Aliases = ["town", "municipality"] },
            new(Units, "Units as sent", InterfaceFieldKind.Text, MaxLength: CallForService.UnitsMaxLength) { Aliases = ["unit", "units", "assigned units"] },
            new(Unit, "Our unit", InterfaceFieldKind.Code, MaxLength: 40, CodeList: UnitsOfAgency)
                { CrosswalkOnly = true, Aliases = ["primary unit", "beat", "district"] },
            new(Officers, "Officers as sent", InterfaceFieldKind.Text, MaxLength: CallForService.OfficersMaxLength) { Aliases = ["officer", "officers", "personnel"] },
            new(Officer, "Our officer", InterfaceFieldKind.Code, MaxLength: 40, CodeList: OfficersOfAgency)
                { CrosswalkOnly = true, Aliases = ["primary officer", "badge", "badge number", "officer id", "primary officer id"] },
            new(Disposition, "Disposition as sent", InterfaceFieldKind.Text, MaxLength: CallForService.DispositionMaxLength)
                { Aliases = ["dispo", "clearance", "result", "outcome"] },
            new(DispositionCode, "Is a report needed", InterfaceFieldKind.Code, MaxLength: 40, CodeList: Dispositions)
                { CrosswalkOnly = true, Aliases = ["disposition", "dispo", "clearance", "result", "outcome"] },
            new(CallerName, "Caller's name", InterfaceFieldKind.Text, MaxLength: CallRemarks.CallerNameMaxLength)
                { Aliases = ["caller", "complainant", "reporting party", "rp name"] },
            new(CallerPhone, "Caller's phone", InterfaceFieldKind.Text, MaxLength: CallRemarks.CallerPhoneMaxLength)
                { Aliases = ["phone", "callback", "callback number", "rp phone"] },
            new(CallerAddress, "Caller's address", InterfaceFieldKind.Text, MaxLength: CallRemarks.CallerAddressMaxLength) { Aliases = ["rp address"] },
            new(Remarks, "Remarks", InterfaceFieldKind.Text, MaxLength: CallRemarks.RemarksMaxLength)
                { Aliases = ["comments", "narrative", "notes", "call notes", "details"] },
        ],
    };

    /// <summary>The call a mapped, unskipped item of this type tells of, and what is kept apart from it.</summary>
    public static (CallForServiceDetails Call, CallRemarksContent Apart) Read(InterfaceMappedItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        string? Text(string key) => CallForService.Clean(item.Values[key].Value);
        DateTime? At(string key) => item.Values[key].Value is { } value ? Instant(value) : null;
        Guid? Id(string key) => Guid.TryParse(item.Values[key].Value, out var id) ? id : null;

        var call = new CallForServiceDetails
        {
            CallNumber = Text(CallNumber) ?? throw Missing(CallNumber),
            SourceCallId = Text(CallId),
            DispatchReportNumber = Text(DispatchReportNumber),
            CallReceivedUtc = At(ReceivedAt) ?? throw Missing(ReceivedAt),
            DispatchedUtc = At(DispatchedAt),
            EnrouteUtc = At(EnrouteAt),
            ArrivedUtc = At(ArrivedAt),
            ClearedUtc = At(ClearedAt),
            TypeReceived = Text(TypeReceived) ?? throw Missing(TypeReceived),
            TypeReceivedKey = item.Values[TypeReceivedCode].TheirKey ?? throw Missing(TypeReceivedCode),
            TypeClosed = Text(TypeClosed),
            TypeClosedKey = item.Values[TypeClosedCode].TheirKey,
            Priority = Text(Priority),
            Address = Text(Address),
            PlaceName = Text(PlaceName),
            City = Text(City),
            Units = Text(Units),
            Officers = Text(Officers),
            OfficerUserId = Id(Officer),
            UnitId = Id(Unit),
            Disposition = Text(Disposition),
            ReportNeed = item.Values[DispositionCode].Value switch
            {
                ReportNeeded => CallReportNeed.Needed,
                NoReport => CallReportNeed.NotNeeded,
                _ => CallReportNeed.NotSaid,
            },
        };
        var apart = new CallRemarksContent(
            Text(CallerName), Text(CallerPhone), Text(CallerAddress), CallForService.Clean(item.Values[Remarks].Value, keepLines: true));
        return (call, apart);
    }

    /// <summary>
    /// The message's place in the order of the call's updates: the source's own number and time of the update, when the mapping
    /// makes them, and when we received it.
    /// </summary>
    public static CallUpdateStamp Stamp(InterfaceMappedItem item, InterfaceMessage message) => new(
        int.TryParse(item.Values[UpdateSequence].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var sequence) ? sequence : null,
        item.Values[UpdatedAt].Value is { } updated ? Instant(updated) : null,
        message.OrderedAtUtc,
        message.BatchPosition ?? 0);

    private static DateTime Instant(string value) =>
        DateTime.ParseExact(value, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    /// <summary>
    /// Why a message with another number of calls is held: a file is split into its calls when it is uploaded, and a system hands in one call a message.
    /// </summary>
    public static string HoldsOneCall(int items) => $"A {Type.Name} message holds one call; this one holds {items}.";

    /// <summary>A required field cleaned to nothing (control characters only): the item is held for it, as for one that came out empty.</summary>
    private static CallFieldMissingException Missing(string field) => new(Type.Field(field)!.Name);
}

/// <summary>A field a call needs held nothing a call can keep. Carries the field's name, never its value.</summary>
public sealed class CallFieldMissingException(string fieldName) : Exception($"{fieldName} is required and came out empty.")
{
    public string FieldName { get; } = fieldName;
}
