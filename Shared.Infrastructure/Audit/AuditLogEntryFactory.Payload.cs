using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json.Nodes;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Shared.Infrastructure.Audit;

/// <summary>
/// What a change row's payload keeps of its event (CJIS AU-3(3); the 1.4 specification, "Identifiers on change rows"): a
/// person's identifiers as their tokens or as "provided", typed text scrubbed, and everything else as it is.
/// </summary>
internal static partial class AuditLogEntryFactory
{
    /// <summary>
    /// The properties an event's row keeps readable although their names read as an identifier's
    /// (<see cref="AuditIdentifierNames"/>), each because it names a thing or a place and no person:
    /// <list type="bullet">
    /// <item>an evidence tag is the agency's label on a package, not a licence plate;</item>
    /// <item>a location's own row is the history of a place. Who lives there is on the name, which gives the location's id.</item>
    /// </list>
    /// A new event is not on this list, so whatever it carries under such a name is masked until someone puts it here.
    /// </summary>
    private static readonly Dictionary<Type, string[]> KeptThoughNamedAsIdentifiers = new()
    {
        [typeof(EvidenceItemTakenInDomainEvent)] = [nameof(EvidenceItemTakenInDomainEvent.TagNumber)],
        [typeof(EvidenceCustodyEventRecordedDomainEvent)] = [nameof(EvidenceCustodyEventRecordedDomainEvent.TagNumber)],
        [typeof(EvidenceItemNotesUpdatedDomainEvent)] = [nameof(EvidenceItemNotesUpdatedDomainEvent.TagNumber)],
        [typeof(EvidenceHoldPlacedDomainEvent)] = [nameof(EvidenceHoldPlacedDomainEvent.TagNumber)],
        [typeof(EvidenceHoldLiftedDomainEvent)] = [nameof(EvidenceHoldLiftedDomainEvent.TagNumber)],
        [typeof(LocationCreatedDomainEvent)] = [nameof(LocationCreatedDomainEvent.StreetAddress), nameof(LocationCreatedDomainEvent.CrossStreetName)],
        [typeof(LocationDetailsUpdatedDomainEvent)] =
        [
            nameof(LocationDetailsUpdatedDomainEvent.StreetNumber), nameof(LocationDetailsUpdatedDomainEvent.StreetAddress),
            nameof(LocationDetailsUpdatedDomainEvent.Address), nameof(LocationDetailsUpdatedDomainEvent.CrossStreetName),
        ],
    };

    /// <summary>What a row does to one property of an event before it is kept.</summary>
    private enum PayloadMask
    {
        /// <summary>Replaced by its token, or by "provided" (<see cref="AuditIdentifierNames.KindOf"/>).</summary>
        Identifier,

        /// <summary>Kept readable, each SSN- or phone-shaped run in it replaced; each text of a list of them (a location's names).</summary>
        TypedText,

        /// <summary>A record of the Domain (an incident's details), or a list of them: masked inside by the same rules.</summary>
        Nested,

        /// <summary>Said to have been given, and nothing of what it was.</summary>
        Withheld,
    }

    private static readonly ConcurrentDictionary<Type, (PropertyInfo Property, PayloadMask Mask)[]> MasksByType = new();

    /// <summary>The properties of an event type, or of a record it carries, that its row does not keep as they are.</summary>
    private static (PropertyInfo Property, PayloadMask Mask)[] MasksOf(Type type) => MasksByType.GetOrAdd(type, static t =>
    [
        .. from property in t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
           where property.CanRead && property.GetIndexParameters().Length == 0
           let mask = MaskOf(t, property)
           where mask is not null
           select (property, mask.Value)
    ]);

    private static PayloadMask? MaskOf(Type owner, PropertyInfo property)
    {
        // Why two names were thought the same can rest on a detail learned from a report that is closed to whoever reads the row (roadmap 1.20;
        // 3.3 D18). The names' history of merges says it, to those who may know.
        if (owner == typeof(NameMergedDomainEvent) && property.Name == nameof(NameMergedDomainEvent.EvidenceCodes))
            return PayloadMask.Withheld;
        if (AuditCriteria.MaskedByName(property))
            return KeptThoughNamedAsIdentifiers.TryGetValue(owner, out var kept) && kept.Contains(property.Name) ? null : PayloadMask.Identifier;
        if (property.PropertyType == typeof(string) || ItemType(property.PropertyType) == typeof(string))
            return TypedTextName().IsMatch(property.Name) ? PayloadMask.TypedText : null;
        return IsDomainRecord(property.PropertyType) || ItemType(property.PropertyType) is { } item && IsDomainRecord(item) ? PayloadMask.Nested : null;

        static bool IsDomainRecord(Type type) =>
            (Nullable.GetUnderlyingType(type) ?? type) is { IsEnum: false } record && record.Assembly == typeof(IDomainEvent).Assembly;

        static Type? ItemType(Type type) => type.IsArray ? type.GetElementType()
            : type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type) ? type.GetGenericArguments()[^1]
            : null;
    }

    /// <summary>The identifiers an event's row masks, by name: <see cref="AuditIdentifierNames"/> less the few kept on purpose.</summary>
    internal static IReadOnlyList<string> MaskedIdentifiers(Type eventType) =>
        [.. MasksOf(eventType).Where(m => m.Mask == PayloadMask.Identifier).Select(m => m.Property.Name)];

    private static void MaskProperties(JsonObject properties, object source, IAuditIdentifierTokenizer tokenizer)
    {
        foreach (var (property, mask) in MasksOf(source.GetType()))
        {
            // Nothing given stays nothing: an empty value holds no identifier, and says that the record holds none.
            if (property.GetValue(source) is not { } value || value is string { Length: 0 })
                continue;

            switch (mask)
            {
                case PayloadMask.Identifier:
                    properties[property.Name] = AuditCriteria.MaskIdentifier(AuditIdentifierNames.KindOf(property.Name), value, tokenizer);
                    break;
                case PayloadMask.Withheld:
                    properties[property.Name] = AuditCriteria.Provided;
                    break;
                case PayloadMask.TypedText when value is IEnumerable<string> texts:
                    properties[property.Name] = new JsonArray([.. texts.Select(text => (JsonNode?)Scrubbed(text, tokenizer))]);
                    break;
                case PayloadMask.TypedText:
                    properties[property.Name] = Scrubbed(value, tokenizer);
                    break;
                case PayloadMask.Nested when properties[property.Name] is JsonObject nested:
                    MaskProperties(nested, value, tokenizer);
                    break;
                case PayloadMask.Nested when properties[property.Name] is JsonArray items:
                    foreach (var (item, itemSource) in items.Zip(((IEnumerable)value).Cast<object?>()))
                    {
                        if (item is JsonObject nestedItem && itemSource is not null)
                            MaskProperties(nestedItem, itemSource, tokenizer);
                    }
                    break;
            }
        }
    }
}
