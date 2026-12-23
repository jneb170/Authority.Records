using System.Globalization;
using System.Text.Json;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Release;

/// <summary>
/// The <c>arrest-for-booking</c> message type, version 1 (roadmap 1G.0 PR 12a, D19, D26): one arrest, for the jail the person is
/// taken to. It carries the arrested person, the arrest and its charges, in our words; a connector writes it in its own
/// system's format.
/// </summary>
/// <remarks>
/// It has no field for a narrative, a victim, a witness or the incident, and none for what could lead to one: the place of the
/// arrest (it can be the victim's home) and the family violence answer. Nor has it a Social Security number, a phone number, an
/// address, a state or FBI number, citizenship or a photograph: a jail that needs one of them says so in its own document, and it
/// comes with a later version. The person is the arrest's own copy of them, as they were at the arrest (D21).
/// </remarks>
public static class ArrestForBookingMessage
{
    public const string Key = "arrest-for-booking";

    public const string Agency = "agency", AgencyOri = "agency-ori", ArrestNumber = "arrest-number", ArrestedAt = "arrested-at",
        ArrestedOn = "arrested-on", Facility = "facility", Officer = "arresting-officer", OfficerBadge = "arresting-officer-badge",
        LastName = "last-name", FirstName = "first-name", MiddleName = "middle-name", Suffix = "suffix", DateOfBirth = "date-of-birth",
        Sex = "sex", Race = "race", Ethnicity = "ethnicity", Height = "height-inches", Weight = "weight-pounds", HairColor = "hair-color",
        EyeColor = "eye-color", PlaceOfBirth = "place-of-birth", LicenseNumber = "driver-license-number", LicenseState = "driver-license-state";

    /// <summary>The list of charges, and the fields of one.</summary>
    public const string ChargeList = "charges";

    public const string ChargeSequence = "charge-sequence", Offense = "offense", OffenseLevel = "offense-level", Statute = "statute",
        StateOffenseCode = "state-offense-code", Counts = "counts", OffenseDate = "offense-date";

    /// <summary>Has no field for a victim, so it never carries one, whatever the record it is made from says.</summary>
    public static readonly InterfaceMessageType Type = new(Key, 1, InterfaceDirection.Outbound, "Arrest for booking",
        "One arrest of a person who is being taken to a jail: the person, the arrest and its charges. No narrative, victim or witness.")
    {
        RecordKind = RestrictableRecordTypes.Arrest,
        CarriesVictims = false,
        GoesBeforeApproval = true,
        BirthDateField = DateOfBirth,
        Triggers =
        [
            new(nameof(ArrestForBookingTrigger.Recorded), "an arrest is recorded with a charge and the person is being taken to the jail"),
            new(nameof(ArrestForBookingTrigger.Approved), "the report of such an arrest is approved"),
        ],
        Fields =
        [
            new(Agency, "Arresting agency", InterfaceFieldKind.Text, Required: true, MaxLength: 200),
            new(AgencyOri, "Arresting agency's ORI", InterfaceFieldKind.Text, MaxLength: 9),
            new(ArrestNumber, "Arrest number", InterfaceFieldKind.Text, Required: true, MaxLength: 50),
            new(ArrestedOn, "Date of the arrest", InterfaceFieldKind.Text, Required: true, MaxLength: 10),
            new(ArrestedAt, "Time of the arrest, when it is known", InterfaceFieldKind.Instant),
            new(Facility, "Jail the person is taken to", InterfaceFieldKind.Text),
            new(Officer, "Arresting officer", InterfaceFieldKind.Text),
            new(OfficerBadge, "Arresting officer's badge number", InterfaceFieldKind.Text),
            new(LastName, "Last name", InterfaceFieldKind.Text, Required: true),
            new(FirstName, "First name", InterfaceFieldKind.Text),
            new(MiddleName, "Middle name", InterfaceFieldKind.Text),
            new(Suffix, "Suffix", InterfaceFieldKind.Text),
            new(DateOfBirth, "Date of birth", InterfaceFieldKind.Text, MaxLength: 10),
            new(Sex, "Sex, by the agency's code", InterfaceFieldKind.Text),
            new(Race, "Race, by the agency's code", InterfaceFieldKind.Text),
            new(Ethnicity, "Ethnicity, by the agency's code", InterfaceFieldKind.Text),
            new(Height, "Height in inches", InterfaceFieldKind.WholeNumber),
            new(Weight, "Weight in pounds", InterfaceFieldKind.WholeNumber),
            new(HairColor, "Hair color, by the agency's code", InterfaceFieldKind.Text),
            new(EyeColor, "Eye color, by the agency's code", InterfaceFieldKind.Text),
            new(PlaceOfBirth, "Place of birth", InterfaceFieldKind.Text),
            new(LicenseNumber, "Driver license number", InterfaceFieldKind.Text),
            new(LicenseState, "Driver license state", InterfaceFieldKind.Text),
            new(ChargeSequence, "Charge's place in the list", InterfaceFieldKind.WholeNumber, Required: true) { List = ChargeList },
            new(Offense, "Offense", InterfaceFieldKind.Text, Required: true) { List = ChargeList },
            new(OffenseLevel, "Offense level", InterfaceFieldKind.Text) { List = ChargeList },
            new(Statute, "Statute", InterfaceFieldKind.Text) { List = ChargeList },
            new(StateOffenseCode, "State offense code", InterfaceFieldKind.Text) { List = ChargeList },
            new(Counts, "Counts", InterfaceFieldKind.WholeNumber) { List = ChargeList },
            new(OffenseDate, "Date of the offense", InterfaceFieldKind.Text, MaxLength: 10) { List = ChargeList },
        ],
    };

    /// <summary>
    /// The message for <paramref name="source"/>, with the fields <paramref name="release"/> lets go and no other. Called by
    /// <see cref="InterfaceOutbound"/> alone (<c>InterfaceReleaseGuardTests</c>); a decision that withholds, or one about another
    /// record, throws.
    /// </summary>
    /// <remarks>
    /// The same record and decision make the same bytes, so the engine can tell that nothing changed (D22). A field with no value is
    /// left out. <see cref="InterfaceRelease.Changes"/> needs nothing here: a child's part of the record, or a victim's, has no field.
    /// </remarks>
    internal static InterfaceOutboundMessage Build(InterfaceRelease release, ArrestForBookingSource source)
    {
        release.Require(Type, RestrictableRecordTypes.Arrest, source.ArrestId);

        var sent = new SortedSet<string>(StringComparer.Ordinal);
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("message-type", Type.Key);
            json.WriteNumber("message-version", Type.Version);
            Write(json, list: null, source.Values);
            json.WriteStartArray(ChargeList);
            foreach (var charge in source.Charges)
            {
                json.WriteStartObject();
                Write(json, ChargeList, charge);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }

        // In the type's own order, whatever order they were written in.
        return new InterfaceOutboundMessage(Type, source.ArrestId, source.Version, stream.ToArray(),
            Type.Fields.Select(f => f.Key).Where(sent.Contains).ToList(), source.PeopleNameIds);

        void Write(Utf8JsonWriter json, string? list, IReadOnlyDictionary<string, object?> values)
        {
            foreach (var field in Type.Fields.Where(f => f.List == list && release.Fields.Contains(f.Key)))
            {
                var value = values.GetValueOrDefault(field.Key);
                if (value is string text && string.IsNullOrWhiteSpace(text))
                    value = null;
                if (value is null)
                {
                    if (field.Required)
                        throw new InvalidOperationException($"An {Type.Key} message cannot go without {field.Key}.");
                    continue;
                }

                json.WritePropertyName(field.Key);
                switch (value)
                {
                    case int number: json.WriteNumberValue(number); break;
                    case DateOnly date: json.WriteStringValue(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)); break;
                    case DateTimeOffset at: json.WriteStringValue(at.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture)); break;
                    case string words: json.WriteStringValue(words.Trim()); break;
                    default: throw new InvalidOperationException($"{field.Key} was read as a kind of value no message writes.");
                }
                sent.Add(field.Key);
            }
        }
    }
}

/// <summary>
/// An arrest as it is read to be sent: its values by our field keys, each charge's, and the people of the name index in it. Read by
/// <see cref="ArrestForBookingReader"/>, which keeps no field the message type does not have.
/// </summary>
internal sealed record ArrestForBookingSource(
    Guid ArrestId, long Version, IReadOnlyDictionary<string, object?> Values, IReadOnlyList<IReadOnlyDictionary<string, object?>> Charges,
    IReadOnlyList<Guid> PeopleNameIds)
{
    /// <summary>Never what it holds: a log line may quote it.</summary>
    public override string ToString() => $"Arrest {ArrestId}, version {Version}, {Charges.Count} charge(s)";
}

/// <summary>
/// One message built for another system (roadmap 1G.0 PR 12a): what it carries, in our message type's form, and what the ledger
/// says of it. Held in memory until it is sent; never logged.
/// </summary>
/// <param name="RecordVersion">The record's version it was built from (<c>AggregateRoot.Version</c>).</param>
/// <param name="Fields">The fields that have a value in it, by our keys.</param>
/// <param name="PeopleNameIds">The people of the name index in it.</param>
public sealed record InterfaceOutboundMessage(
    InterfaceMessageType Type, Guid RecordId, long RecordVersion, ReadOnlyMemory<byte> Content, IReadOnlyList<string> Fields,
    IReadOnlyList<Guid> PeopleNameIds)
{
    /// <summary>What it is about, never what it carries.</summary>
    public override string ToString() => $"{Type.Key} {Type.Version} for {Type.RecordKind} {RecordId}, version {RecordVersion}, {Content.Length} bytes";
}
