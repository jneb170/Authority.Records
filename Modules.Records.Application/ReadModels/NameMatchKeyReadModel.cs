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
/// </list>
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

    private NameMatchKeyReadModel()
    {
    }

    /// <summary>The primary keys for a name: one row per surname form; none for a name with no letters.</summary>
    public static IReadOnlyList<NameMatchKeyReadModel> PrimaryKeysFor(Name name) =>
        KeysFor(name, []).Where(k => k.KeySource == PrimaryKeySource).ToList();

    /// <summary>
    /// Every key for a name: its primary keys, then keys for its aliases, additional dates of
    /// birth and state identification numbers. The aliases, dates and identifiers must be loaded
    /// on <paramref name="name"/>; <paramref name="stateIdTypeIds"/> are the identifier type
    /// picklist items coded <see cref="StateIdTypeCode"/>.
    /// </summary>
    public static IReadOnlyList<NameMatchKeyReadModel> KeysFor(Name name, IReadOnlyCollection<Guid> stateIdTypeIds)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(stateIdTypeIds);

        var keys = new List<NameMatchKeyReadModel>();
        var lastForms = MatchNormalizer.NameForms(name.LastOrBusinessName);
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
            var aliasForms = MatchNormalizer.NameForms(alias.LastOrBusinessName);
            // A business name is compared whole (NameMatcher), and each alias row becomes an alias
            // of the profile, so a business alias gets its joined form only: its parts ("LLC",
            // "AUTO") would otherwise match other businesses as whole names.
            foreach (var form in name.NameType == NameTypes.Business ? aliasForms.Take(1) : aliasForms)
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

        foreach (var identifier in name.Identifiers.Where(i => !i.IsRemoved && stateIdTypeIds.Contains(i.IdentifierTypeId)))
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

        return keys;
    }

    /// <summary>A value that is the same for two keys exactly when they would be stored the same way.</summary>
    public string Signature() =>
        string.Join('|', KeySource, SourceItemId, NameType, IsUnidentified, LastNameKey, LastNameSoundex, FirstNameKey,
            FirstNameSoundex, DateOfBirth?.ToString("yyyyMMdd"), DriversLicenseKey, DriversLicenseStateId, FbiNumberKey,
            StateIdKey, StateIdIssuerKey);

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
