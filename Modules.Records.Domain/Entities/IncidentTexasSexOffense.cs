using System.Globalization;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A Segment 9 line's own victim and offender data, for a line with 03, 06 or 08 (an offense that
/// NIBRS segments 1 to 7 do not describe as a crime against a person: 370 or 90C). DPS Segment 9
/// layout; values from the NIBRS lists.
/// </summary>
public sealed record TexasSexOffenseDetails
{
    /// <summary>01–98, NN, NB, BB, 99, 00, or a range, as entered; the report uses the youngest age of a range.</summary>
    public string? VictimAge { get; init; }
    public string? VictimSex { get; init; }
    public string? VictimRace { get; init; }
    public string? VictimEthnicity { get; init; }

    /// <summary>01–98, 99, 00, or a range; no infant codes.</summary>
    public string? OffenderAge { get; init; }
    public string? OffenderSex { get; init; }
    public string? OffenderRace { get; init; }
    public string? OffenderEthnicity { get; init; }

    /// <summary>The victim's relationship to the offender (DE 35 list).</summary>
    public string? Relationship { get; init; }

    /// <summary>Up to three weapons (DE 13 list), A after a firearm for automatic.</summary>
    public IReadOnlyList<NibrsWeapon> Weapons { get; init; } = [];

    /// <summary>Up to five injuries (DE 33 list), N alone.</summary>
    public IReadOnlyList<string> Injuries { get; init; } = [];

    /// <summary>DE 9 location type.</summary>
    public string? LocationType { get; init; }

    /// <summary>Up to three (DE 8 list), N alone.</summary>
    public IReadOnlyList<string> OffenderSuspectedOfUsing { get; init; } = [];

    /// <summary>Up to five (DE 8A list), 88 or 99 alone.</summary>
    public IReadOnlyList<string> BiasMotivations { get; init; } = [];

    /// <summary>
    /// The block in canonical form, refusing values the DPS layout cannot hold: a code outside its
    /// list (T-908, T-910, T-911, T-918 to T-927, T-956), a duplicate (T-909, T-912, T-945, T-957),
    /// N, 88 or 99 with another value (T-913, T-946, T-959), A after a weapon that is not a firearm
    /// (T-949, T-950), a list longer than the layout, or an age that is not a NIBRS age.
    /// Blank fields are the check's to report (T-939 and on).
    /// </summary>
    public TexasSexOffenseDetails Normalized()
    {
        string? Age(string? value, bool infant, string who)
        {
            var text = Code(value);
            if (text is null)
                return null;
            if (!NibrsAge.TryParse(text, infant, out var age, out var error))
                throw new DomainException("nibrs.texas.age", $"Segment 9 {who} age: {error}");
            return age!.Value;
        }

        // DE 13's rules: up to three, no duplicates, A only after a firearm (T-949, T-950).
        var weapons = NibrsCodeRules.Weapons(Weapons);

        return new TexasSexOffenseDetails
        {
            VictimAge = Age(VictimAge, infant: true, "victim"),
            VictimSex = NibrsCodeRules.Single(NibrsCodes.Sex, VictimSex),
            VictimRace = NibrsCodeRules.Single(NibrsCodes.Race, VictimRace),
            VictimEthnicity = NibrsCodeRules.Single(NibrsCodes.Ethnicity, VictimEthnicity),
            OffenderAge = Age(OffenderAge, infant: false, "offender"),
            OffenderSex = NibrsCodeRules.Single(NibrsCodes.Sex, OffenderSex),
            OffenderRace = NibrsCodeRules.Single(NibrsCodes.Race, OffenderRace),
            OffenderEthnicity = NibrsCodeRules.Single(NibrsCodes.Ethnicity, OffenderEthnicity),
            Relationship = NibrsCodeRules.Single(NibrsCodes.Relationship, Relationship),
            Weapons = weapons,
            Injuries = NibrsCodeRules.Many(NibrsCodes.Injury, Injuries, TexasNibrsCodes.MaxExtendedInjuries),
            LocationType = NibrsCodeRules.Single(NibrsCodes.LocationType, LocationType),
            OffenderSuspectedOfUsing = NibrsCodeRules.Many(NibrsCodes.OffenderSuspectedOfUsing, OffenderSuspectedOfUsing, TexasNibrsCodes.MaxExtendedSuspectedOfUsing),
            BiasMotivations = NibrsCodeRules.Many(NibrsCodes.BiasMotivation, BiasMotivations, TexasNibrsCodes.MaxExtendedBias),
        };
    }

    private static string? Code(string? value)
    {
        var text = value?.Trim().ToUpperInvariant();
        return string.IsNullOrEmpty(text) ? null : text;
    }
}

/// <summary>What an officer enters for one Segment 9 line.</summary>
/// <param name="VictimSequenceNumber">1–999: a NIBRS victim of this incident, or the line's own victim.</param>
/// <param name="OffenderSequenceNumber">0–99 (00 = unknown): a NIBRS offender, or the line's own.</param>
/// <param name="Codes">1 to 10 Texas sex offense codes, 01 to 09.</param>
/// <param name="Extended">Required with 03, 06 or 08; empty otherwise (T-935).</param>
public sealed record TexasSexOffenseLine(int VictimSequenceNumber, int OffenderSequenceNumber, IReadOnlyList<string> Codes, TexasSexOffenseDetails? Extended)
{
    public bool IsExtended => Codes.Any(TexasNibrsCodes.ExtendedCodes.Contains);
}

/// <summary>
/// One line of the Texas DPS Segment 9 (sexual assault) on an incident: the Texas sex offense codes
/// for one victim and offender combination (T-930). Part of the <see cref="Incident"/> aggregate,
/// edited under the incident's NIBRS rules, and reported only for an agency whose state has the
/// Texas addendum.
/// </summary>
public sealed class IncidentTexasSexOffense
{
    public Guid Id { get; private set; }
    public Guid IncidentId { get; private set; }
    public int VictimSequenceNumber { get; private set; }
    public int OffenderSequenceNumber { get; private set; }

    /// <summary>The codes as stored: "02,07".</summary>
    public string Codes { get; private set; } = string.Empty;

    public bool HasExtended { get; private set; }
    public string? VictimAge { get; private set; }
    public string? VictimSex { get; private set; }
    public string? VictimRace { get; private set; }
    public string? VictimEthnicity { get; private set; }
    public string? OffenderAge { get; private set; }
    public string? OffenderSex { get; private set; }
    public string? OffenderRace { get; private set; }
    public string? OffenderEthnicity { get; private set; }
    public string? Relationship { get; private set; }
    public string Weapons { get; private set; } = string.Empty;
    public string Injuries { get; private set; } = string.Empty;
    public string? LocationType { get; private set; }
    public string OffenderSuspectedOfUsing { get; private set; } = string.Empty;
    public string BiasMotivations { get; private set; } = string.Empty;

    public DateTime AddedOnUtc { get; private set; }
    public Guid AddedByUserId { get; private set; }

    private IncidentTexasSexOffense() { } // EF

    internal IncidentTexasSexOffense(Guid incidentId, Guid userId, DateTime nowUtc)
    {
        Id = Guid.NewGuid();
        IncidentId = incidentId;
        AddedByUserId = userId;
        AddedOnUtc = nowUtc;
    }

    public IReadOnlyList<string> CodeList => NibrsCodeRules.Split(Codes);

    public TexasSexOffenseDetails? Extended => HasExtended
        ? new TexasSexOffenseDetails
        {
            VictimAge = VictimAge, VictimSex = VictimSex, VictimRace = VictimRace, VictimEthnicity = VictimEthnicity,
            OffenderAge = OffenderAge, OffenderSex = OffenderSex, OffenderRace = OffenderRace, OffenderEthnicity = OffenderEthnicity,
            Relationship = Relationship,
            Weapons = NibrsCodeRules.Split(Weapons).Select(NibrsWeapon.Parse).ToList(),
            Injuries = NibrsCodeRules.Split(Injuries),
            LocationType = LocationType,
            OffenderSuspectedOfUsing = NibrsCodeRules.Split(OffenderSuspectedOfUsing),
            BiasMotivations = NibrsCodeRules.Split(BiasMotivations),
        }
        : null;

    public TexasSexOffenseLine Line => new(VictimSequenceNumber, OffenderSequenceNumber, CodeList, Extended);

    public string Label => string.Create(CultureInfo.InvariantCulture,
        $"Texas sexual assault, victim {VictimSequenceNumber:000} and offender {OffenderSequenceNumber:00}");

    /// <summary>
    /// The line in canonical form, refusing what the DPS layout cannot hold: sequence numbers
    /// outside 1–999 and 0–99 (T-904, T-905), codes outside 01–09, duplicated or more than ten
    /// (T-948), and an extended block that does not match the codes (T-935).
    /// </summary>
    internal static TexasSexOffenseLine Normalize(TexasSexOffenseLine line)
    {
        if (line.VictimSequenceNumber is < 1 or > TexasNibrsCodes.MaxVictimSequence)
            throw new DomainException("nibrs.texas.victim-sequence", "A Segment 9 victim is numbered 001 to 999 (T-904).");
        if (line.OffenderSequenceNumber is < 0 or > TexasNibrsCodes.MaxOffenderSequence)
            throw new DomainException("nibrs.texas.offender-sequence", "A Segment 9 offender is numbered 00 (unknown) to 99 (T-905).");

        var codes = NibrsCodeRules.Many(TexasNibrsCodes.SexOffense, line.Codes, TexasNibrsCodes.MaxSexOffenseCodes);
        if (codes.Count == 0)
            throw new DomainException("nibrs.texas.codes-required", "Choose at least one Texas sex offense code for the line.");
        var ordered = codes.Order(StringComparer.Ordinal).ToList();

        var extended = ordered.Any(TexasNibrsCodes.ExtendedCodes.Contains);
        if (extended && line.Extended is null)
        {
            throw new DomainException("nibrs.texas.extended-required",
                "With 03, 06 or 08 the line carries its own victim and offender data (T-935). Enter it.");
        }

        if (!extended && line.Extended is not null)
        {
            throw new DomainException("nibrs.texas.extended-not-allowed",
                "Only a line with 03, 06 or 08 carries its own victim and offender data (T-935); the others take it from the NIBRS segments.");
        }

        return new TexasSexOffenseLine(line.VictimSequenceNumber, line.OffenderSequenceNumber, ordered, line.Extended?.Normalized());
    }

    internal void Apply(TexasSexOffenseLine normalized)
    {
        VictimSequenceNumber = normalized.VictimSequenceNumber;
        OffenderSequenceNumber = normalized.OffenderSequenceNumber;
        Codes = string.Join(',', normalized.Codes);

        var e = normalized.Extended;
        HasExtended = e is not null;
        VictimAge = e?.VictimAge;
        VictimSex = e?.VictimSex;
        VictimRace = e?.VictimRace;
        VictimEthnicity = e?.VictimEthnicity;
        OffenderAge = e?.OffenderAge;
        OffenderSex = e?.OffenderSex;
        OffenderRace = e?.OffenderRace;
        OffenderEthnicity = e?.OffenderEthnicity;
        Relationship = e?.Relationship;
        Weapons = e is null ? string.Empty : string.Join(',', e.Weapons.Select(w => w.ToString()));
        Injuries = e is null ? string.Empty : string.Join(',', e.Injuries);
        LocationType = e?.LocationType;
        OffenderSuspectedOfUsing = e is null ? string.Empty : string.Join(',', e.OffenderSuspectedOfUsing);
        BiasMotivations = e is null ? string.Empty : string.Join(',', e.BiasMotivations);
    }
}
