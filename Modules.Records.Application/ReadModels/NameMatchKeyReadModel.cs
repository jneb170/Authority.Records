using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.ReadModels;

/// <summary>
/// Precomputed, normalised search keys for name matching, so "search before create" can
/// narrow the index with indexed equality lookups before scoring candidates in memory.
/// A name has one row per surname form: "GARCIA-LOPEZ" gets rows for GARCIALOPEZ, GARCIA and
/// LOPEZ, so a search for either surname finds it.
/// <para>
/// <see cref="KeySource"/> says where the key came from. Phase 1 builds "Primary" keys from the
/// name itself; phase 2 adds alias and additional-date-of-birth keys to the same table, so
/// aliases are searched with no change to the query. No SSN is stored here: an SSN lookup uses
/// the name read model, which already holds it.
/// </para>
/// </summary>
public sealed class NameMatchKeyReadModel
{
    public const string PrimaryKeySource = "Primary";

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid NameId { get; private set; }
    public string KeySource { get; private set; } = string.Empty;
    public string NameType { get; private set; } = string.Empty;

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

    private NameMatchKeyReadModel()
    {
    }

    /// <summary>The primary keys for a name: one row per surname form; none for a name with no letters.</summary>
    public static IReadOnlyList<NameMatchKeyReadModel> PrimaryKeysFor(Name name)
    {
        ArgumentNullException.ThrowIfNull(name);

        var first = MatchNormalizer.Name(name.FirstName);
        var dl = MatchNormalizer.Identifier(name.DriversLicenseNumber);
        var fbi = MatchNormalizer.Identifier(name.FbiNumber);

        return MatchNormalizer.NameForms(name.LastOrBusinessName)
            .Select(form => new NameMatchKeyReadModel
            {
                Id = Guid.NewGuid(),
                JurisdictionId = name.JurisdictionId,
                NameId = name.Id,
                KeySource = PrimaryKeySource,
                NameType = name.NameType,
                LastNameKey = form,
                LastNameSoundex = Soundex.Encode(form),
                FirstNameKey = first.Length > 0 ? first : null,
                FirstNameSoundex = first.Length > 0 ? Soundex.Encode(first) : null,
                DateOfBirth = name.DateOfBirth?.Date,
                DriversLicenseKey = dl.Length > 0 ? dl : null,
                DriversLicenseStateId = name.DriversLicenseStateId,
                FbiNumberKey = fbi.Length > 0 ? fbi : null
            })
            .ToList();
    }

}
