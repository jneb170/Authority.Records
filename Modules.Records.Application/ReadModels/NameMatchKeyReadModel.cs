using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.ReadModels;

/// <summary>
/// Precomputed, normalised search keys for name matching, so "search before create" can
/// narrow the index with indexed equality lookups before scoring candidates in memory.
/// A name has one row per surname form: "GARCIA-LOPEZ" gets rows for GARCIALOPEZ, GARCIA and
/// LOPEZ, so a search for either surname finds it.
/// <para>
/// <see cref="KeySource"/> says where the key came from, and <see cref="SourceItemId"/> which
/// detail row (empty for the name itself):
/// <list type="bullet">
/// <item><see cref="PrimaryKeySource"/>: the name's own name, date of birth, licence and FBI number.</item>
/// <item><see cref="AliasKeySource"/>: an alias's name with the primary date of birth.</item>
/// <item><see cref="AdditionalDateOfBirthKeySource"/>: the primary name with another date of birth.</item>
/// <item><see cref="StateIdKeySource"/>: a state identification number, on the primary name.</item>
/// <item><see cref="OrganizationIdentifierKeySource"/>: an organization's identifier of the four organization types
/// (roadmap 1.13, D8, D10), on the primary name.</item>
/// <item><see cref="PremisesKeySource"/>: an organization's premises (D7, D10): its primary and secondary location, with no
/// end date and the location's id as the source, and each address row of the premises type, with its end date. The
/// finder counts those not ended.</item>
/// </list>
/// An organization's name keys hold the organization form (<see cref="MatchNormalizer.OrganizationNameForms"/>) and, beside
/// it, the form names had before (<see cref="MatchNormalizer.NameForms"/>), so search by a word of the name as typed, and a
/// finder of either form, keep finding it.
/// Removed detail rows get no keys. No SSN is stored here: an SSN lookup uses the name read
/// model, which already holds it.
/// </para>
/// </summary>
public sealed class NameMatchKeyReadModel
{
    public const string PrimaryKeySource = "Primary";
    public const string AliasKeySource = "Alias";
    public const string AdditionalDateOfBirthKeySource = "OtherDob";
    public const string StateIdKeySource = "Sid";
    public const string OrganizationIdentifierKeySource = "OrgId";
    public const string PremisesKeySource = "Premises";

    /// <summary>The identifier type code for a state identification number (NCIC "SID").</summary>
    public const string StateIdTypeCode = "SID";

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid NameId { get; private set; }
    public string KeySource { get; private set; } = string.Empty;

    /// <summary>The alias, date of birth or identifier row the key came from; empty for primary keys.</summary>
    public Guid SourceItemId { get; private set; }

    public string NameType { get; private set; } = string.Empty;

    /// <summary>The name is flagged unidentified, so its name keys are never searched (see <see cref="NameMatcher"/>).</summary>
    public bool IsUnidentified { get; private set; }

    // Keys are never longer than the Name columns they come from (normalising only removes
    // characters), so the key columns use the same lengths and nothing is truncated.

    /// <summary>Normalised surname or business name form (letters only, upper case).</summary>
    public string LastNameKey { get; private set; } = string.Empty;
    public string LastNameSoundex { get; private set; } = string.Empty;
    public string? FirstNameKey { get; private set; }
    public string? FirstNameSoundex { get; private set; }
    public DateTime? DateOfBirth { get; private set; }

    /// <summary>Licence number, upper-case letters and digits only.</summary>
    public string? DriversLicenseKey { get; private set; }
    public Guid? DriversLicenseStateId { get; private set; }

    /// <summary>FBI number, upper-case letters and digits only.</summary>
    public string? FbiNumberKey { get; private set; }

    /// <summary>State identification number, upper-case letters and digits only.</summary>
    public string? StateIdKey { get; private set; }

    /// <summary>Who issued the SID (a state code or name as entered), upper-case letters and digits only.</summary>
    public string? StateIdIssuerKey { get; private set; }

    /// <summary>
    /// An organization's identifier (D10): its type code as <see cref="OrganizationIdentifierTypes.All"/> spells it, a colon,
    /// and the number in upper-case letters and digits only ("FEIN:123456789"). A copy of the identifier row, removed with it.
    /// </summary>
    public string? OrganizationIdentifierKey { get; private set; }

    /// <summary>Who issued the organization's identifier, upper-case letters and digits only.</summary>
    public string? OrganizationIdentifierIssuerKey { get; private set; }

    /// <summary>A location the organization operates at (D7, D10).</summary>
    public Guid? PremisesLocationId { get; private set; }

    /// <summary>The last day it operated there; null for its primary and secondary location and a row with no end.</summary>
    public DateOnly? PremisesToDate { get; private set; }

    private NameMatchKeyReadModel()
    {
    }

    /// <summary>The primary keys for a name: one row per surname form; none for a name with no letters.</summary>
    public static IReadOnlyList<NameMatchKeyReadModel> PrimaryKeysFor(Name name) =>
        KeysFor(name, NameMatchKeyTypes.None).Where(k => k.KeySource == PrimaryKeySource).ToList();

    /// <summary>
    /// The forms an organization's name is stored and looked up by (D10): its organization forms first, then the forms names
    /// had before that are not among them. The first is the organization's joined form.
    /// </summary>
    public static IReadOnlyList<string> OrganizationForms(string? value) =>
        MatchNormalizer.OrganizationNameForms(value).Concat(MatchNormalizer.NameForms(value)).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The joined forms an organization's name is matched whole by: its organization form, then the one names had before.</summary>
    public static IReadOnlyList<string> OrganizationJoinedForms(string? value) =>
        new[] { MatchNormalizer.OrganizationName(value), MatchNormalizer.Name(value) }
            .Where(f => f.Length > 0).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// Every key for a name: its primary keys, then keys for its aliases, additional dates of
    /// birth, state identification numbers and, for an organization, its identifiers and premises. The
    /// aliases, dates, identifiers and addresses must be loaded on <paramref name="name"/>;
    /// <paramref name="types"/> says which picklist items are SIDs, organization identifiers and premises.
    /// </summary>
    public static IReadOnlyList<NameMatchKeyReadModel> KeysFor(Name name, NameMatchKeyTypes types)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(types);

        var keys = new List<NameMatchKeyReadModel>();
        var isOrganization = name.NameType == NameTypes.Business;
        var lastForms = isOrganization
            ? OrganizationForms(name.LastOrBusinessName)
            : MatchNormalizer.NameForms(name.LastOrBusinessName);
        if (lastForms.Count == 0)
            return keys;

        var first = MatchNormalizer.Name(name.FirstName);
        var dl = MatchNormalizer.Identifier(name.DriversLicenseNumber);
        var fbi = MatchNormalizer.Identifier(name.FbiNumber);
        var dob = name.DateOfBirth?.Date;

        foreach (var form in lastForms)
        {
            var key = New(name, PrimaryKeySource, Guid.Empty, form, first, dob);
            key.DriversLicenseKey = dl.Length > 0 ? dl : null;
            key.DriversLicenseStateId = name.DriversLicenseStateId;
            key.FbiNumberKey = fbi.Length > 0 ? fbi : null;
            keys.Add(key);
        }

        foreach (var alias in name.Aliases.Where(a => !a.IsRemoved))
        {
            var aliasFirst = MatchNormalizer.Name(alias.FirstName);
            // A business name is compared whole (NameMatcher), and each alias row becomes an alias
            // of the profile, so a business alias gets its joined forms only: its parts ("LLC",
            // "AUTO") would otherwise match other businesses as whole names.
            var aliasForms = isOrganization
                ? OrganizationJoinedForms(alias.LastOrBusinessName)
                : MatchNormalizer.NameForms(alias.LastOrBusinessName);
            foreach (var form in aliasForms)
                keys.Add(New(name, AliasKeySource, alias.Id, form, aliasFirst, dob));
        }

        if (name.NameType == NameTypes.Person)
        {
            foreach (var other in name.AdditionalDatesOfBirth.Where(d => !d.IsRemoved && d.DateOfBirth.Date != dob))
            {
                foreach (var form in lastForms)
                    keys.Add(New(name, AdditionalDateOfBirthKeySource, other.Id, form, first, other.DateOfBirth.Date));
            }
        }

        foreach (var identifier in name.Identifiers.Where(i => !i.IsRemoved && types.StateIdTypeIds.Contains(i.IdentifierTypeId)))
        {
            var number = MatchNormalizer.Identifier(identifier.Value);
            if (number.Length == 0)
                continue;

            var issuer = MatchNormalizer.Identifier(identifier.IssuingAuthority);
            var key = New(name, StateIdKeySource, identifier.Id, lastForms[0], first, dob);
            key.StateIdKey = number;
            key.StateIdIssuerKey = issuer.Length > 0 ? issuer : null;
            keys.Add(key);
        }

        if (!isOrganization)
            return keys;

        // An organization's identifiers of the four organization types (D10). A person never gets one: the matcher compares
        // them on organizations only.
        foreach (var identifier in name.Identifiers.Where(i => !i.IsRemoved))
        {
            if (!types.OrganizationIdentifierTypes.TryGetValue(identifier.IdentifierTypeId, out var typeCode))
                continue;
            var key = OrganizationIdentifierKeyOf(typeCode, identifier.Value);
            if (key is null)
                continue;

            var issuer = MatchNormalizer.Identifier(identifier.IssuingAuthority);
            var row = New(name, OrganizationIdentifierKeySource, identifier.Id, lastForms[0], first, dob);
            row.OrganizationIdentifierKey = key;
            row.OrganizationIdentifierIssuerKey = issuer.Length > 0 ? issuer : null;
            keys.Add(row);
        }

        // Its premises (D7): the primary and secondary location, then each premises row, ended or not; the finder counts
        // those not ended on the day it reads them, so a row reaching its end date needs no rewrite.
        foreach (var locationId in new[] { name.PrimaryLocationId, name.SecondaryLocationId }.OfType<Guid>().Distinct())
        {
            var row = New(name, PremisesKeySource, locationId, lastForms[0], first, dob);
            row.PremisesLocationId = locationId;
            keys.Add(row);
        }

        foreach (var address in name.Addresses.Where(a => !a.IsRemoved && a.AddressTypeId is { } type && types.PremisesTypeIds.Contains(type)))
        {
            var row = New(name, PremisesKeySource, address.Id, lastForms[0], first, dob);
            row.PremisesLocationId = address.LocationId;
            row.PremisesToDate = address.ToDate is { } to ? DateOnly.FromDateTime(to) : null;
            keys.Add(row);
        }

        return keys;
    }

    /// <summary>
    /// The key of an organization's identifier (<see cref="OrganizationIdentifierKey"/>): its type code, a colon and its number
    /// in upper-case letters and digits; null when the type is not one of the four or the number holds no letter or digit.
    /// </summary>
    public static string? OrganizationIdentifierKeyOf(string? typeCode, string? number)
    {
        var type = OrganizationIdentifierTypes.Canonical(typeCode);
        var value = MatchNormalizer.Identifier(number);
        return type is null || value.Length == 0 ? null : $"{type}:{value}";
    }

    /// <summary>A value that is the same for two keys exactly when they would be stored the same way.</summary>
    public string Signature() =>
        string.Join('|', KeySource, SourceItemId, NameType, IsUnidentified, LastNameKey, LastNameSoundex, FirstNameKey,
            FirstNameSoundex, DateOfBirth?.ToString("yyyyMMdd"), DriversLicenseKey, DriversLicenseStateId, FbiNumberKey,
            StateIdKey, StateIdIssuerKey, OrganizationIdentifierKey, OrganizationIdentifierIssuerKey, PremisesLocationId,
            PremisesToDate?.ToString("yyyyMMdd"));

    private static NameMatchKeyReadModel New(Name name, string source, Guid itemId, string lastForm, string first, DateTime? dob) => new()
    {
        Id = Guid.NewGuid(),
        JurisdictionId = name.JurisdictionId,
        NameId = name.Id,
        KeySource = source,
        SourceItemId = itemId,
        NameType = name.NameType,
        IsUnidentified = name.IsUnidentified,
        LastNameKey = lastForm,
        LastNameSoundex = Soundex.Encode(lastForm),
        FirstNameKey = first.Length > 0 ? first : null,
        FirstNameSoundex = first.Length > 0 ? Soundex.Encode(first) : null,
        DateOfBirth = dob
    };
}

/// <summary>
/// Which picklist items the keys of a jurisdiction's names read (<see cref="NameMatchKeyReadModel.KeysFor"/>): the identifier
/// types coded SID, the organization identifier types by their code (roadmap 1.13, D8), and the address types that are
/// premises (D7). Items of any agency in the jurisdiction, since a name's rows are shared.
/// </summary>
public sealed record NameMatchKeyTypes(
    IReadOnlyCollection<Guid> StateIdTypeIds,
    IReadOnlyDictionary<Guid, string> OrganizationIdentifierTypes,
    IReadOnlyCollection<Guid> PremisesTypeIds)
{
    /// <summary>No SID, organization identifier or premises type: only the name, alias and date of birth keys.</summary>
    public static NameMatchKeyTypes None { get; } = new([], new Dictionary<Guid, string>(), []);
}
