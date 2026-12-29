using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Audit;

namespace Infrastructure.IntegrationTests.Audit;

/// <summary>
/// CJIS AU-3(3), roadmap 1.4 ("Identifiers on change rows"): a change row's payload is its event, and an event may carry a
/// person's identifiers for the read models. The row keeps each as its token, or as "provided", never the value.
/// </summary>
public sealed class ChangeRowIdentifierTests
{
    private static readonly DateTime Born = new(1985, 4, 2);

    private static readonly KindTokenizer Tokens = new();

    /// <summary>Writes the kind and the value's length, so a test sees which kind a value was masked under and never its value.</summary>
    private sealed class KindTokenizer : IAuditIdentifierTokenizer
    {
        public string? Tokenize(AuditIdentifier identifier, string value) => $"token:{identifier}:{value.Length}";
    }

    private static NameDetailsUpdatedDomainEvent NameEdit() => new(
        Guid.NewGuid(), "Person", "Carter", "Marcus", "Dale", null, null, Born, "TX77310042", Guid.NewGuid(), 71, 180, null, null, null,
        "Lubbock, Texas", "661773AB4", "J-88213", "806-555-0142", "4410", "806-555-0177", "4411", "806-555-0193", "4412",
        true, true, null, null, null, Guid.NewGuid(), FingerprintClassification: "12TTCI14159TTCI1415");

    [Fact]
    public void A_name_edits_row_holds_tokens_in_place_of_its_identifiers_and_the_name_as_it_is()
    {
        var row = AuditLogEntryFactory.CreateFromDomainEvent(NameEdit(), Guid.NewGuid(), Guid.NewGuid(), tokenizer: Tokens);

        var payload = JsonDocument.Parse(row.Payload).RootElement;
        Assert.Equal("token:DateOfBirth:10", payload.GetProperty("DateOfBirth").GetString()); // yyyy-MM-dd, as a search's is
        Assert.Equal("token:DriversLicenseNumber:10", payload.GetProperty("DriversLicenseNumber").GetString());
        Assert.Equal("token:FbiNumber:9", payload.GetProperty("FbiNumber").GetString());
        Assert.Equal("token:MiscellaneousNumber:7", payload.GetProperty("LocalNumber").GetString());
        foreach (var phone in new[] { "PrimaryPhone", "WorkPhone", "OtherPhone" })
        {
            Assert.Equal("token:Phone:12", payload.GetProperty(phone).GetString());
            Assert.Equal("provided", payload.GetProperty(phone + "Extension").GetString());
        }
        Assert.Equal("provided", payload.GetProperty("PlaceOfBirth").GetString());
        Assert.Equal("provided", payload.GetProperty("FingerprintClassification").GetString());

        // What was changed, and about whom, stays readable.
        Assert.Equal("Carter", payload.GetProperty("LastOrBusinessName").GetString());
        Assert.Equal("Marcus", payload.GetProperty("FirstName").GetString());
        Assert.Equal(71, payload.GetProperty("HeightInches").GetInt32());
        Assert.True(payload.GetProperty("SocialSecurityNumberChanged").GetBoolean());
        Assert.Equal("Name updated.", row.Message);
    }

    [Fact]
    public void Without_a_key_the_row_says_only_that_a_value_was_given_and_an_empty_one_stays_empty()
    {
        var edit = NameEdit() with { FbiNumber = null, LocalNumber = "" };

        var payload = JsonDocument.Parse(AuditLogEntryFactory.Payload(edit)).RootElement;

        Assert.Equal("provided", payload.GetProperty("DateOfBirth").GetString());
        Assert.Equal("provided", payload.GetProperty("DriversLicenseNumber").GetString());
        Assert.Equal(JsonValueKind.Null, payload.GetProperty("FbiNumber").ValueKind);
        Assert.Equal("", payload.GetProperty("LocalNumber").GetString());
    }

    [Fact]
    public void A_name_edits_row_masks_what_the_command_masks_under_the_same_kind()
    {
        // The command's criteria are kept when the edit is refused, the event's when it is saved: one number, one token.
        var command = typeof(UpdateNameDetailsCommand).GetProperties()
            .Select(p => (p.Name, Mask: p.GetCustomAttribute<AuditRedactAttribute>()))
            .Where(p => p.Mask is not null && typeof(NameDetailsUpdatedDomainEvent).GetProperty(p.Name) is not null)
            .ToDictionary(p => p.Name, p => p.Mask!.Mask == AuditMask.Token ? p.Mask.Identifier : AuditIdentifier.None);

        var row = AuditLogEntryFactory.MaskedIdentifiers(typeof(NameDetailsUpdatedDomainEvent))
            .ToDictionary(name => name, AuditIdentifierNames.KindOf);

        Assert.Equal(command.OrderBy(p => p.Key), row.OrderBy(p => p.Key));
    }

    private static IEnumerable<Type> EventTypes() => typeof(DomainEvent).Assembly.GetTypes()
        .Where(t => typeof(IDomainEvent).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false })
        .Select(t => t.IsGenericTypeDefinition ? t.MakeGenericType(typeof(Incident)) : t);

    public static TheoryData<Type> Events() => new(EventTypes());

    /// <summary>
    /// What an event may keep readable under a name that reads as an identifier's, each because it names a thing or a place
    /// and no person. An event with another one is masked; to keep it, add it to the factory's list and here, with why.
    /// </summary>
    private static readonly string[] KeptOnPurpose =
    [
        // The agency's label on a package of evidence, not a licence plate.
        "EvidenceItemTakenInDomainEvent.TagNumber", "EvidenceCustodyEventRecordedDomainEvent.TagNumber",
        "EvidenceItemNotesUpdatedDomainEvent.TagNumber", "EvidenceHoldPlacedDomainEvent.TagNumber", "EvidenceHoldLiftedDomainEvent.TagNumber",
        // The history of a place: who lives there is on the name.
        "LocationCreatedDomainEvent.StreetAddress", "LocationDetailsUpdatedDomainEvent.StreetNumber",
        "LocationDetailsUpdatedDomainEvent.StreetAddress", "LocationDetailsUpdatedDomainEvent.Address",
        "LocationCreatedDomainEvent.CrossStreetName", "LocationDetailsUpdatedDomainEvent.CrossStreetName",
    ];

    [Theory]
    [MemberData(nameof(Events))]
    public void No_event_puts_an_identifier_in_its_row(Type eventType)
    {
        // Every text and date of the event, at any depth, holds a value that says which property it is.
        var filler = new Filler();
        var domainEvent = (IDomainEvent)filler.Filled(eventType, eventType.Name);

        var row = AuditLogEntryFactory.CreateFromDomainEvent(domainEvent, Guid.NewGuid(), Guid.NewGuid(), tokenizer: Tokens);

        var leaked = filler.Identifiers.Where(i => row.Payload.Contains(i.Value) || row.Message.Contains(i.Value)).Select(i => i.Path);
        Assert.Equal(KeptOnPurpose.Where(k => k.StartsWith(eventType.Name + ".", StringComparison.Ordinal)).Order(), leaked.Order());
    }

    [Fact]
    public void The_check_finds_the_identifiers_of_a_name_edit_and_a_kept_name_is_a_real_property()
    {
        var filler = new Filler();
        filler.Filled(typeof(NameDetailsUpdatedDomainEvent), "Edit");
        Assert.Contains(filler.Identifiers, i => i.Path == "Edit.DriversLicenseNumber");
        Assert.Contains(filler.Identifiers, i => i.Path == "Edit.DateOfBirth");

        var events = EventTypes().SelectMany(t => t.GetProperties().Select(p => $"{t.Name}.{p.Name}")).ToHashSet();
        Assert.All(KeptOnPurpose, kept => Assert.Contains(kept, events));
    }

    [Fact]
    public void An_incidents_description_is_readable_but_masked()
    {
        // The details travel as one record inside the event.
        var edit = new IncidentDetailsUpdatedDomainEvent(Guid.NewGuid(), new IncidentDetails
        {
            IncidentNum = "26-00107",
            LocalNum = "L-12",
            Description = "Caller gave 123-45-6789, call back on 512-555-0147",
        });

        var details = JsonDocument.Parse(AuditLogEntryFactory.Payload(edit)).RootElement.GetProperty("Details");

        Assert.Equal("Caller gave [SSN], call back on [PHONE]", details.GetProperty("Description").GetString());
        Assert.Equal("26-00107", details.GetProperty("IncidentNum").GetString());
        Assert.Equal("L-12", details.GetProperty("LocalNum").GetString());
    }

    [Fact]
    public void A_citations_description_a_narratives_title_a_photos_file_name_and_a_places_name_are_typed_text()
    {
        Assert.Contains("Description", AuditLogEntryFactory.TypedTextProperties(typeof(CitationCreatedDomainEvent)));
        Assert.Contains("Description", AuditLogEntryFactory.TypedTextProperties(typeof(CitationDetailsUpdatedDomainEvent)));
        Assert.Contains("Title", AuditLogEntryFactory.TypedTextProperties(typeof(NarrativeCreatedDomainEvent)));
        Assert.Contains("Title", AuditLogEntryFactory.TypedTextProperties(typeof(NarrativeContentUpdatedDomainEvent)));
        Assert.Contains("FileName", AuditLogEntryFactory.TypedTextProperties(typeof(MugshotCreatedDomainEvent)));
        Assert.Contains("CommonPlaceName", AuditLogEntryFactory.TypedTextProperties(typeof(LocationCreatedDomainEvent)));
        Assert.Contains("CommonPlaceName", AuditLogEntryFactory.TypedTextProperties(typeof(LocationDetailsUpdatedDomainEvent)));
        Assert.Contains("AptSuite", AuditLogEntryFactory.TypedTextProperties(typeof(LocationDetailsUpdatedDomainEvent)));
        Assert.Contains("PlaceDescription", AuditLogEntryFactory.TypedTextProperties(typeof(LocationCreatedDomainEvent)));
        Assert.Contains("PlaceDescription", AuditLogEntryFactory.TypedTextProperties(typeof(LocationDetailsUpdatedDomainEvent)));
    }

    /// <summary>
    /// Each of a location's names is typed text (roadmap 1.12, D6): an identifier in the third is masked as one in the first is. So is one in
    /// coordinate text nobody could read.
    /// </summary>
    [Fact]
    public void Every_name_and_the_description_of_a_place_are_readable_but_masked()
    {
        var edit = new LocationDetailsUpdatedDomainEvent(
            Guid.NewGuid(), null, null, "", null, null, "Plano", null, null, null, null,
            CommonPlaceName: "Haggard Park", Comments: null, Address: null,
            Kind: LocationKinds.NamedPlace,
            PlaceDescription: "Tent of the man who gave 123-45-6789",
            PlaceNames: ["Haggard Park", "Old City Park", "Call 512-555-0147"],
            LegacyCoordinatesText: "gate code from 512-555-0148");

        var row = JsonDocument.Parse(AuditLogEntryFactory.Payload(edit)).RootElement;

        Assert.Equal("Tent of the man who gave [SSN]", row.GetProperty("PlaceDescription").GetString());
        Assert.Equal(["Haggard Park", "Old City Park", "Call [PHONE]"], row.GetProperty("PlaceNames").EnumerateArray().Select(n => n.GetString()));
        Assert.Equal("gate code from [PHONE]", row.GetProperty("LegacyCoordinatesText").GetString());
        Assert.Equal(LocationKinds.NamedPlace, row.GetProperty("Kind").GetString());
    }

    /// <summary>
    /// Taking a person out of a record that stays (roadmap 1.20 PR 9) empties the record's earlier change rows, and leaves the
    /// messages this list names. An event whose message holds any text of the event cannot be on it.
    /// </summary>
    [Fact]
    public void A_message_an_order_leaves_holds_no_text_of_its_event()
    {
        var types = EventTypes().ToLookup(AuditEventTypeFormatter.FromType);
        var gone = CourtOrderStoreCatalog.PlainAuditMessages.Where(e => !types.Contains(e)).ToList();
        Assert.True(gone.Count == 0, "PlainAuditMessages names no event of the application: " + string.Join(", ", gone));

        var quoting = (
            from name in CourtOrderStoreCatalog.PlainAuditMessages
            from type in types[name]
            from flags in new[] { false, true }
            let row = AuditLogEntryFactory.CreateFromDomainEvent(
                (IDomainEvent)new Filler(flags).Filled(type, type.Name), Guid.NewGuid(), Guid.NewGuid(), tokenizer: Tokens)
            where row.Message.Contains("value-", StringComparison.Ordinal)
            select $"{name}: {row.Message}").Distinct().ToList();
        Assert.True(quoting.Count == 0, "These messages quote their event, so an order must replace them (take them off PlainAuditMessages): " + string.Join("; ", quoting));
    }

    /// <summary>
    /// Makes objects whose texts and dates, and those of the Domain's records in them, each hold a value of their own, and
    /// lists the ones named like an identifier.
    /// </summary>
    /// <param name="flags">What every yes or no is, for an event whose message reads one way or the other by it.</param>
    private sealed class Filler(bool flags = false)
    {
        private int _next;

        public List<(string Path, string Value)> Identifiers { get; } = [];

        public object Filled(Type type, string path)
        {
            var instance = RuntimeHelpers.GetUninitializedObject(type);
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                var field = property.DeclaringType!.GetField($"<{property.Name}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
                if (field is null || ValueFor(property.PropertyType, $"{path}.{property.Name}") is not var (value, marker))
                    continue;

                field.SetValue(instance, value);
                if (marker is not null && AuditCriteria.MaskedByName(property))
                    Identifiers.Add(($"{path}.{property.Name}", marker));
            }
            return instance;
        }

        /// <summary>A value of its own for a property of this type, and how it would read in a payload; null for a type that holds no text.</summary>
        private (object Value, string? Marker)? ValueFor(Type declared, string path)
        {
            var type = Nullable.GetUnderlyingType(declared) ?? declared;
            _next++;
            var date = Born.AddDays(_next);
            var written = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (type == typeof(string))
                return ($"value-{_next}-end", $"value-{_next}-end");
            if (type == typeof(DateTime))
                return (date, written);
            if (type == typeof(DateOnly))
                return (DateOnly.FromDateTime(date), written);
            // A reporting year and month are written as a date, so a number is never zero.
            if (type == typeof(int))
                return (1, null);
            if (type == typeof(bool))
                return (flags, null);
            if (!type.IsEnum && type.Assembly == typeof(IDomainEvent).Assembly)
                return (Filled(type, path), null);

            var itemType = type.IsArray ? type.GetElementType()!
                : type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type) ? type.GetGenericArguments()[^1]
                : null;
            if (itemType is null)
                return null;
            var item = ValueFor(itemType, path);
            var items = Array.CreateInstance(itemType, item is null ? 0 : 1);
            if (item is not null)
                items.SetValue(item.Value.Value, 0);
            return type.IsInstanceOfType(items) ? (items, item?.Marker) : null;
        }
    }
}
