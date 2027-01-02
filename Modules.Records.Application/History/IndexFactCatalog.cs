using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.History;

/// <summary>What a property holds, which decides how a fact writes it and how it reads.</summary>
public enum IndexFactPartKind
{
    /// <summary>Words, a number or a fixed code, as the record holds them.</summary>
    Words,

    /// <summary>A calendar date, as yyyy-MM-dd.</summary>
    Day,

    /// <summary>The id of a picklist item; the fact keeps its words of the time beside it.</summary>
    Picklist,

    /// <summary>The id of a location; the fact keeps its address of the time beside it.</summary>
    Place,

    /// <summary>The id of another name: an employer, a contact.</summary>
    OtherName,

    /// <summary>A mark that is off until somebody sets it. Off is blank: nobody has said no.</summary>
    Mark,

    /// <summary>Typed prose, kept in the fact's text and not in its value, so that a clerk reads it before an order is carried out.</summary>
    Prose,
}

/// <param name="Key">Its name in a value of several parts.</param>
/// <param name="Property">The property of the entity.</param>
public sealed record IndexFactPart(string Key, string Property, IndexFactPartKind Kind);

/// <summary>A field whose past values are kept (roadmap 1.29, D3).</summary>
/// <param name="SubjectType">The index record it is a field of, one of <see cref="MasterIndexTypes"/>.</param>
/// <param name="Entity">The record itself, or the kind of its detail rows that has it.</param>
/// <param name="Key">Stored with every fact: never renamed.</param>
/// <param name="Parts">The properties that only make sense together: a phone and its extension.</param>
public sealed record IndexFactField(string SubjectType, Type Entity, string Key, string Label, IReadOnlyList<IndexFactPart> Parts)
{
    /// <summary>True all along, whenever it was typed: a birth date (D10, rule 7).</summary>
    public bool Timeless { get; init; }

    /// <summary>A change asks whether it changed or had been wrong (D9; until PR 7 nobody is asked).</summary>
    public bool Identity { get; init; }

    /// <summary>Part of who a protected victim is (D17).</summary>
    public bool Protects { get; init; }

    /// <summary>Shown masked, as the page shows the current one: a Social Security number (D18).</summary>
    public bool Masked { get; init; }

    /// <summary>
    /// Its past values were kept before the store began, in a list of their own that is copied here. So a record without a fact of it has said the same since it
    /// was made, also where it is older than the store.
    /// </summary>
    public bool KeptBefore { get; init; }

    /// <summary>What the record or the detail row holds in one of its properties, for one that is at hand and not in a save.</summary>
    public static object? Read(object entity, string property)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return PropertyOf(entity.GetType(), property).GetValue(entity);
    }

    private static PropertyInfo PropertyOf(Type entity, string property) =>
        Properties.GetOrAdd((entity, property), key => key.Entity.GetProperty(key.Property)
            ?? throw new InvalidOperationException($"{key.Entity.Name} has no {key.Property}."));

    private static readonly ConcurrentDictionary<(Type Entity, string Property), PropertyInfo> Properties = new();

    /// <summary>A field of a detail row, so that its facts name the row.</summary>
    public bool IsOfItem => typeof(NameProfileItem).IsAssignableFrom(Entity);

    /// <summary>The value the properties hold, as a fact keeps it; blank where none of them holds anything.</summary>
    /// <param name="read">The value of a property by its name.</param>
    public IndexFactValue ValueOf(Func<string, object?> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var held = Parts.Select(p => (Part: p, Value: IndexFactCatalog.Write(p.Kind, read(p.Property)))).Where(p => p.Value is not null).ToList();
        if (held.Count == 0)
            return IndexFactValue.Blank;
        if (Parts is [{ Kind: IndexFactPartKind.Prose }])
            return new IndexFactValue(null, held[0].Value);
        var refersTo = held.Where(p => p.Part.Kind == IndexFactPartKind.OtherName).Select(p => (Guid?)Guid.Parse(p.Value!)).FirstOrDefault();
        return new IndexFactValue(
            Parts.Count == 1 ? held[0].Value : IndexFactCatalog.Json(held.Select(p => (p.Part.Key, p.Value!))), RefersToNameId: refersTo);
    }

    /// <inheritdoc cref="PartsOf(string?, string?)" />
    public IReadOnlyDictionary<string, string> PartsOf(IndexFactValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return PartsOf(value.Value, value.Text);
    }

    /// <summary>The parts of a value written by <see cref="ValueOf"/>, by the property each was read from; one that was blank is not there.</summary>
    public IReadOnlyDictionary<string, string> PartsOf(string? value, string? text)
    {
        var parts = new Dictionary<string, string>(StringComparer.Ordinal);
        if ((value ?? text) is not { } said)
            return parts;
        if (Parts.Count == 1)
        {
            parts[Parts[0].Property] = said;
            return parts;
        }
        var held = JsonNode.Parse(said)?.AsObject();
        foreach (var part in Parts)
            if (held?[part.Key]?.GetValue<string>() is { } words)
                parts[part.Property] = words;
        return parts;
    }

    /// <summary>What a property holds where a fact says <paramref name="words"/> of it, the other way round from <see cref="ValueOf"/>: null, or a mark that is off, for nothing.</summary>
    /// <param name="property">The property of one of the parts.</param>
    public object? Typed(string property, string? words)
    {
        if (Parts.First(p => p.Property == property).Kind == IndexFactPartKind.Mark)
            return words is not null;
        if (words is null)
            return null;
        var type = PropertyOf(Entity, property).PropertyType;
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type == typeof(string) ? words
            : type == typeof(Guid) ? Guid.Parse(words)
            : type == typeof(int) ? int.Parse(words, CultureInfo.InvariantCulture)
            : type == typeof(DateTime) ? DateTime.ParseExact(words, "yyyy-MM-dd", CultureInfo.InvariantCulture)
            : type == typeof(DateOnly) ? DateOnly.ParseExact(words, "yyyy-MM-dd", CultureInfo.InvariantCulture)
            : throw new InvalidOperationException($"Say how {type.Name} is read from a fact.");
    }

    /// <summary>How the picklist items and the location among the parts read, in the form of the value; null where there is none or none is known.</summary>
    /// <param name="words">The words of a picklist item or a location by its id.</param>
    public string? LabelOf(Func<string, object?> read, IReadOnlyDictionary<Guid, string> words)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(words);
        var said = Parts.Where(p => p.Kind is IndexFactPartKind.Picklist or IndexFactPartKind.Place)
            .Select(p => (p.Key, Words: read(p.Property) is Guid id ? words.GetValueOrDefault(id) : null))
            .Where(p => !string.IsNullOrWhiteSpace(p.Words)).ToList();
        return said.Count == 0 ? null
            : Parts.Count == 1 ? said[0].Words
            : IndexFactCatalog.Json(said.Select(p => (p.Key, p.Words!)));
    }

    /// <summary>The words of the location in a label written by <see cref="LabelOf"/>; null where it has none.</summary>
    public string? PlaceLabelIn(string? label) =>
        string.IsNullOrEmpty(label) || Parts.FirstOrDefault(p => p.Kind == IndexFactPartKind.Place) is not { } place ? null
        : Parts.Count == 1 ? label : JsonNode.Parse(label)?[place.Key]?.GetValue<string>();

    /// <summary>The label with other words for the location in it, or with none.</summary>
    public string? WithPlaceLabel(string? label, string? words)
    {
        if (PlaceLabelIn(label) is not { } said || said == words)
            return label;
        if (Parts.Count == 1)
            return words;
        var held = JsonNode.Parse(label!)!.AsObject();
        var left = Parts.Select(p => (p.Key, Words: p.Kind == IndexFactPartKind.Place ? words : held[p.Key]?.GetValue<string>())).Where(p => p.Words is not null).ToList();
        return left.Count == 0 ? null : IndexFactCatalog.Json(left.Select(p => (p.Key, p.Words!)));
    }

    /// <summary>The location a value written by <see cref="ValueOf"/> names, whose address is in the label beside it; null for a field of something else.</summary>
    public Guid? PlaceIn(string? value)
    {
        if (string.IsNullOrEmpty(value) || Parts.FirstOrDefault(p => p.Kind == IndexFactPartKind.Place) is not { } place)
            return null;
        var id = Parts.Count == 1 ? value : JsonNode.Parse(value)?[place.Key]?.GetValue<string>();
        return Guid.TryParse(id, out var location) ? location : null;
    }
}

/// <summary>
/// Every field of an index record whose past values are kept, and every mapped property that is not one, with the reason (roadmap 1.29, D3). A property
/// that is in neither fails <c>IndexFactCatalogTests</c>, so a field added later can't be forgotten. Vehicles, property and locations join it in PR 3.
/// </summary>
public static class IndexFactCatalog
{
    public static readonly IReadOnlyList<IndexFactField> Fields =
    [
        Of<Name>("type", "Type of name", Words(nameof(Name.NameType))),
        Of<Name>("name", "Name",
            Words("last", nameof(Name.LastOrBusinessName)), Words("first", nameof(Name.FirstName)), Words("middle", nameof(Name.MiddleName)),
            Picklist("suffix", nameof(Name.SuffixId))) with { Identity = true, Protects = true },
        Of<Name>("sex", "Sex", Picklist(nameof(Name.SexId))) with { Identity = true },
        Of<Name>("race", "Race", Picklist(nameof(Name.RaceId))) with { Identity = true },
        Of<Name>("ethnicity", "Ethnicity", Picklist(nameof(Name.EthnicityId))),
        Of<Name>("birth-date", "Date of birth", Day(nameof(Name.DateOfBirth))) with { Timeless = true, Identity = true, Protects = true },
        Of<Name>("place-of-birth", "Place of birth", Words(nameof(Name.PlaceOfBirth))) with { Timeless = true },
        Of<Name>("citizen", "US citizen", Mark(nameof(Name.IsCitizen))),
        Of<Name>("deceased-date", "Deceased date", Day(nameof(Name.DeceasedDate))) with { Timeless = true },
        Of<Name>("unidentified", "Unidentified person", Mark(nameof(Name.IsUnidentified))),
        Of<Name>("drivers-license", "Driver license",
            Words("number", nameof(Name.DriversLicenseNumber)), Picklist("state", nameof(Name.DriversLicenseStateId))) with { Identity = true },
        Of<Name>("ssn", "Social Security number", Words(nameof(Name.SocialSecurityNumber))) with { Identity = true, Masked = true },
        Of<Name>("fbi-number", "FBI number", Words(nameof(Name.FbiNumber))) with { Identity = true },
        Of<Name>("local-number", "Local number", Words(nameof(Name.LocalNumber))) with { Identity = true },
        Of<Name>("fingerprint-class", "Fingerprint classification", Words(nameof(Name.FingerprintClassification))),
        Of<Name>("modus-operandi", "Modus operandi", Prose(nameof(Name.ModusOperandi))),
        Of<Name>("primary-phone", "Primary phone", Phone(nameof(Name.PrimaryPhone), nameof(Name.PrimaryPhoneExtension))) with { Protects = true },
        Of<Name>("work-phone", "Work phone", Phone(nameof(Name.WorkPhone), nameof(Name.WorkPhoneExtension))) with { Protects = true },
        Of<Name>("other-phone", "Other phone", Phone(nameof(Name.OtherPhone), nameof(Name.OtherPhoneExtension))) with { Protects = true },
        Of<Name>("primary-address", "Primary address", Place(nameof(Name.PrimaryLocationId))) with { Protects = true },
        Of<Name>("secondary-address", "Secondary address", Place(nameof(Name.SecondaryLocationId))) with { Protects = true },
        Of<Name>("organization-type", "Organization type", Words(nameof(Name.OrganizationTypeCode))),
        Of<Name>("closed-on", "Closed on", Day(nameof(Name.ClosedOn))) with { Timeless = true },

        Of<Name>("height", "Height", Words(nameof(Name.HeightInches))) with { KeptBefore = true },
        Of<Name>("weight", "Weight", Words(nameof(Name.WeightLbs))) with { KeptBefore = true },
        Of<Name>("hair", "Hair color", Picklist(nameof(Name.HairColorId))) with { KeptBefore = true },
        Of<Name>("eyes", "Eye color", Picklist(nameof(Name.EyeColorId))) with { KeptBefore = true },
        Of<Name>("skin-tone", "Skin tone", Picklist(nameof(Name.SkinToneId))) with { KeptBefore = true },

        Of<NameAlias>("alias", "Alias",
            Picklist("type", nameof(NameAlias.AliasTypeId)),
            Words("last", nameof(NameAlias.LastOrBusinessName)), Words("first", nameof(NameAlias.FirstName)), Words("middle", nameof(NameAlias.MiddleName)),
            Day("from", nameof(NameAlias.FromDate)), Day("to", nameof(NameAlias.ToDate))) with { Protects = true },
        Of<NameAdditionalDateOfBirth>("other-birth-date", "Other date of birth",
            Day(nameof(NameAdditionalDateOfBirth.DateOfBirth))) with { Timeless = true, Protects = true },
        Of<NameIdentifier>("identifier", "Identifier",
            Picklist("type", nameof(NameIdentifier.IdentifierTypeId)), Words("value", nameof(NameIdentifier.Value)),
            Words("issuer", nameof(NameIdentifier.IssuingAuthority))),
        Of<NameScarMarkTattoo>("mark", "Scar, mark or tattoo",
            Picklist("type", nameof(NameScarMarkTattoo.TypeId)), Picklist("place", nameof(NameScarMarkTattoo.BodyLocationId))),
        Of<NameScarMarkTattoo>("mark-description", "Scar, mark or tattoo description", Prose(nameof(NameScarMarkTattoo.Description))),
        Of<NameAddress>("address", "Address",
            Place("place", nameof(NameAddress.LocationId)), Picklist("type", nameof(NameAddress.AddressTypeId)),
            Day("from", nameof(NameAddress.FromDate)), Day("to", nameof(NameAddress.ToDate))) with { Protects = true },
        Of<NameEmail>("email", "Email", Words(nameof(NameEmail.Address))) with { Protects = true },
        Of<NameEmployer>("employer", "Employer",
            Words("employer", nameof(NameEmployer.EmployerName)), OtherName("name", nameof(NameEmployer.EmployerNameId)),
            Words("occupation", nameof(NameEmployer.Occupation)),
            Day("from", nameof(NameEmployer.FromDate)), Day("to", nameof(NameEmployer.ToDate))),
        Of<NameOrganizationContact>("contact", "Contact",
            OtherName("name", nameof(NameOrganizationContact.ContactNameId)), Words("role", nameof(NameOrganizationContact.RoleCode)),
            Words("phone", nameof(NameOrganizationContact.Phone)),
            Day("from", nameof(NameOrganizationContact.FromDate)), Day("to", nameof(NameOrganizationContact.ToDate))),
    ];

    private static readonly FrozenDictionary<Type, IReadOnlyList<IndexFactField>> ByEntity =
        Fields.GroupBy(f => f.Entity).ToFrozenDictionary(g => g.Key, g => (IReadOnlyList<IndexFactField>)g.ToList());

    private static readonly FrozenDictionary<(string SubjectType, string Key), IndexFactField> ByKey =
        Fields.ToFrozenDictionary(f => (f.SubjectType, f.Key));

    /// <summary>The fields of a record or a detail row; none where its past values are not kept.</summary>
    public static IReadOnlyList<IndexFactField> Of(Type entity) => ByEntity.GetValueOrDefault(entity) ?? [];

    public static IndexFactField? Find(string subjectType, string key) => ByKey.GetValueOrDefault((subjectType, key));

    private const string WhichRecord = "Says which record it is.";
    private const string Bookkeeping = "The software's own: a version, a key or a count.";
    private const string WhoAndWhen = "Who made it, changed it or removed it, and when: the audit log says so of each time.";
    private const string OfTheLock = "Who has it open for editing.";
    private const string OfTheMerge = "The merge's own rows say what was merged into what, and when.";
    private const string AFactsOwn = "A fact says it of each value.";

    private static readonly Dictionary<string, string> NotKeptOfItems = new(StringComparer.Ordinal)
    {
        [nameof(NameProfileItem.Id)] = WhichRecord,
        [nameof(NameProfileItem.NameId)] = WhichRecord,
        [nameof(NameProfileItem.JurisdictionId)] = WhichRecord,
        [nameof(NameProfileItem.RecordedAtUtc)] = AFactsOwn,
        [nameof(NameProfileItem.RecordedByUserId)] = AFactsOwn,
        [nameof(NameProfileItem.SourceOwnerType)] = AFactsOwn,
        [nameof(NameProfileItem.SourceOwnerId)] = AFactsOwn,
        [nameof(NameProfileItem.RemovedAtUtc)] = "The row is kept, and says itself when it was removed and by whom.",
        [nameof(NameProfileItem.RemovedByUserId)] = "The row is kept, and says itself when it was removed and by whom.",
    };

    /// <summary>The mapped properties that are no field of the catalog, by their entity, and why.</summary>
    public static readonly IReadOnlyDictionary<Type, IReadOnlyDictionary<string, string>> NotKept = new Dictionary<Type, IReadOnlyDictionary<string, string>>
    {
        [typeof(Name)] = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [nameof(Name.Id)] = WhichRecord,
            [nameof(Name.JurisdictionId)] = WhichRecord,
            [nameof(Name.AgencyId)] = WhichRecord,
            [nameof(Name.RecordNumber)] = WhichRecord,
            [nameof(Name.Version)] = Bookkeeping,
            [nameof(Name.RowVersion)] = Bookkeeping,
            [nameof(Name.ContentVersion)] = Bookkeeping,
            [nameof(Name.Status)] = "A name has no life cycle: every one says the same.",
            [nameof(Name.CreatedAt)] = WhoAndWhen,
            [nameof(Name.CreatedBy)] = WhoAndWhen,
            [nameof(Name.ModifiedAt)] = WhoAndWhen,
            [nameof(Name.ModifiedBy)] = WhoAndWhen,
            [nameof(Name.IsDeleted)] = WhoAndWhen,
            [nameof(Name.DeletedBy)] = WhoAndWhen,
            [nameof(Name.DeletedAtUtc)] = WhoAndWhen,
            [nameof(Name.LockedByUserId)] = OfTheLock,
            [nameof(Name.LockedAtUtc)] = OfTheLock,
            [nameof(Name.MergedIntoNameId)] = OfTheMerge,
            [nameof(Name.MergedAtUtc)] = OfTheMerge,
        },
        [typeof(NameAlias)] = NotKeptOfItems,
        [typeof(NameAdditionalDateOfBirth)] = NotKeptOfItems,
        [typeof(NameIdentifier)] = NotKeptOfItems,
        [typeof(NameScarMarkTattoo)] = NotKeptOfItems,
        [typeof(NameAddress)] = NotKeptOfItems,
        [typeof(NameEmail)] = NotKeptOfItems,
        [typeof(NameEmployer)] = NotKeptOfItems,
        [typeof(NameOrganizationContact)] = new Dictionary<string, string>(NotKeptOfItems, StringComparer.Ordinal)
        {
            [nameof(NameOrganizationContact.ReviewedOn)] = "When somebody last confirmed the contact, which changes nothing about it.",
            [nameof(NameOrganizationContact.RecordedByAgencyId)] = AFactsOwn,
        },
    };

    /// <summary>A property's value as a fact writes it; null where it is blank.</summary>
    internal static string? Write(IndexFactPartKind kind, object? value) => value switch
    {
        null => null,
        bool mark => mark ? "true" : null,
        Guid id => id == Guid.Empty ? null : id.ToString("D"),
        DateTime day when kind == IndexFactPartKind.Day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateOnly day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        int number => number.ToString(CultureInfo.InvariantCulture),
        string words => string.IsNullOrWhiteSpace(words) ? null : words.Trim(),
        _ => throw new InvalidOperationException($"Say how a fact writes a {value.GetType().Name}."),
    };

    // Readable in the database and in what a clerk is shown: a name keeps its accents and its apostrophe.
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static string Json(IEnumerable<(string Key, string Value)> parts) =>
        new JsonObject(parts.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value)))).ToJsonString(Readable);

    private static IndexFactField Of<TEntity>(string key, string label, params IndexFactPart[] parts) =>
        new(MasterIndexTypes.Name, typeof(TEntity), key, label, parts);

    private static IndexFactPart Words(string property) => Words("value", property);
    private static IndexFactPart Words(string key, string property) => new(key, property, IndexFactPartKind.Words);
    private static IndexFactPart Day(string property) => Day("value", property);
    private static IndexFactPart Day(string key, string property) => new(key, property, IndexFactPartKind.Day);
    private static IndexFactPart Picklist(string property) => Picklist("value", property);
    private static IndexFactPart Picklist(string key, string property) => new(key, property, IndexFactPartKind.Picklist);
    private static IndexFactPart Place(string property) => Place("value", property);
    private static IndexFactPart Place(string key, string property) => new(key, property, IndexFactPartKind.Place);
    private static IndexFactPart OtherName(string key, string property) => new(key, property, IndexFactPartKind.OtherName);
    private static IndexFactPart Mark(string property) => new("value", property, IndexFactPartKind.Mark);
    private static IndexFactPart Prose(string property) => new("value", property, IndexFactPartKind.Prose);

    private static IndexFactPart[] Phone(string number, string extension) => [Words("number", number), Words("extension", extension)];
}
