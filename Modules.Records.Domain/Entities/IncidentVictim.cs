using System.ComponentModel.DataAnnotations.Schema;
using System.Globalization;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Domain.Entities;

/// <summary>What an officer enters for one victim: the NIBRS Victim Segment fields other than the sequence number.</summary>
public sealed record IncidentVictimDetails
{
    /// <summary>DE 25 Type of Victim. Required: it decides which other fields apply.</summary>
    public string VictimType { get; init; } = string.Empty;

    /// <summary>The Master Name Index entry for the victim, when there is one.</summary>
    public Guid? NameId { get; init; }

    /// <summary>DE 24: the codes of the incident's offenses this victim suffered, up to ten.</summary>
    public IReadOnlyList<string> OffenseCodes { get; init; } = [];

    /// <summary>DE 26, as reported: "34", "2530", "00", "NN" and so on.</summary>
    public string? Age { get; init; }

    public string? Sex { get; init; }
    public string? Race { get; init; }
    public string? Ethnicity { get; init; }
    public string? ResidentStatus { get; init; }

    /// <summary>DE 25A, for a law enforcement officer victim.</summary>
    public string? OfficerActivity { get; init; }

    /// <summary>DE 25B, for a law enforcement officer victim.</summary>
    public string? OfficerAssignment { get; init; }

    /// <summary>DE 25C: the officer's agency ORI when it is not this agency.</summary>
    public string? OfficerOtherOri { get; init; }

    /// <summary>DE 31: up to two aggravated assault or homicide circumstances.</summary>
    public IReadOnlyList<string> Circumstances { get; init; } = [];

    /// <summary>DE 32, for a justifiable homicide.</summary>
    public string? JustifiableHomicideCircumstance { get; init; }

    /// <summary>DE 33: up to five injuries, or N alone.</summary>
    public IReadOnlyList<string> Injuries { get; init; } = [];

    /// <summary>DE 34 and DE 35: the victim's relationship to each known offender, up to ten.</summary>
    public IReadOnlyList<NibrsRelationship> Relationships { get; init; } = [];
}

/// <summary>
/// One victim of an incident: the NIBRS Victim Segment. A victim can be a person, a law
/// enforcement officer, a business, society and so on (DE 25), is numbered 001 to 999 (DE 23),
/// is connected to the offenses they suffered (DE 24), and for a person crime records injury,
/// circumstances and the relationship to each offender.
/// <para>
/// Part of the <see cref="Incident"/> aggregate. Person descriptors are a snapshot as of the
/// incident, copied from the name record when one is linked and kept even if the name record
/// later changes.
/// </para>
/// </summary>
public sealed class IncidentVictim
{
    public const int MaxPerIncident = 999;
    public const int MaxOffenses = 10;
    public const int MaxRelationships = 10;

    public Guid Id { get; private set; }
    public Guid IncidentId { get; private set; }

    /// <summary>DE 23 Victim Sequence Number, 1 to 999. Kept when another victim is removed.</summary>
    public int SequenceNumber { get; private set; }

    public Guid? NameId { get; private set; }
    public string VictimType { get; private set; } = string.Empty;
    public string OffenseCodes { get; private set; } = string.Empty;
    public string? Age { get; private set; }
    public string? Sex { get; private set; }
    public string? Race { get; private set; }
    public string? Ethnicity { get; private set; }
    public string? ResidentStatus { get; private set; }
    public string? OfficerActivity { get; private set; }
    public string? OfficerAssignment { get; private set; }
    public string? OfficerOtherOri { get; private set; }
    public string Circumstances { get; private set; } = string.Empty;
    public string? JustifiableHomicideCircumstance { get; private set; }
    public string Injuries { get; private set; } = string.Empty;
    public string Relationships { get; private set; } = string.Empty;

    public DateTime AddedOnUtc { get; private set; }
    public Guid AddedByUserId { get; private set; }

    /// <summary>"001": the sequence number as NIBRS writes it.</summary>
    [NotMapped]
    public string SequenceLabel => SequenceNumber.ToString("000", CultureInfo.InvariantCulture);

    [NotMapped]
    public bool IsPerson => NibrsCodes.PersonVictimTypes.Contains(VictimType);
    [NotMapped]
    public NibrsAge? ParsedAge => Age is null ? null : NibrsAge.Parse(Age, allowInfantCodes: true);
    [NotMapped]
    public IReadOnlyList<string> OffenseCodeList => NibrsCodeRules.Split(OffenseCodes);
    [NotMapped]
    public IReadOnlyList<string> CircumstanceCodes => NibrsCodeRules.Split(Circumstances);
    [NotMapped]
    public IReadOnlyList<string> InjuryCodes => NibrsCodeRules.Split(Injuries);
    [NotMapped]
    public IReadOnlyList<NibrsRelationship> RelationshipList =>
        NibrsCodeRules.Split(Relationships).Select(NibrsRelationship.Parse).ToList();

    [NotMapped]
    public IncidentVictimDetails Details => new()
    {
        VictimType = VictimType,
        NameId = NameId,
        OffenseCodes = OffenseCodeList,
        Age = Age,
        Sex = Sex,
        Race = Race,
        Ethnicity = Ethnicity,
        ResidentStatus = ResidentStatus,
        OfficerActivity = OfficerActivity,
        OfficerAssignment = OfficerAssignment,
        OfficerOtherOri = OfficerOtherOri,
        Circumstances = CircumstanceCodes,
        JustifiableHomicideCircumstance = JustifiableHomicideCircumstance,
        Injuries = InjuryCodes,
        Relationships = RelationshipList,
    };

    private IncidentVictim() { } // EF

    internal IncidentVictim(Guid incidentId, int sequenceNumber, Guid userId, DateTime nowUtc)
    {
        Id = Guid.NewGuid();
        IncidentId = incidentId;
        SequenceNumber = sequenceNumber;
        AddedOnUtc = nowUtc;
        AddedByUserId = userId;
    }

    /// <summary>Points the segment at another name, for a name merge or unmerge. The descriptors stay as reported.</summary>
    internal void MoveNameLink(Guid toNameId) => NameId = toNameId;

    /// <summary>
    /// Checks every value first, so a rejected save leaves the victim unchanged. The incident has
    /// already checked that the offense codes and offender numbers exist.
    /// </summary>
    internal void Apply(IncidentVictimDetails details)
    {
        var victimType = NibrsCodeRules.Single(NibrsCodes.VictimType, details.VictimType)
            ?? throw new DomainException("nibrs.victim.type-required", "DE 25 Type of Victim is required.");

        var offenseCodes = (details.OffenseCodes ?? []).Select(c => c.Trim().ToUpperInvariant()).ToList();
        if (offenseCodes.Distinct(StringComparer.Ordinal).Count() != offenseCodes.Count)
            throw new DomainException("nibrs.value.duplicate", "DE 24: the victim is connected to the same offense twice (error 406).");
        if (offenseCodes.Count > MaxOffenses)
            throw new DomainException("nibrs.value.too-many", $"DE 24: a victim can be connected to at most {MaxOffenses} offenses.");

        string? age = null;
        if (!string.IsNullOrWhiteSpace(details.Age))
        {
            if (!NibrsAge.TryParse(details.Age, allowInfantCodes: true, out var parsed, out var error))
                throw new DomainException("nibrs.age.invalid", $"DE 26 Age of Victim: {error}");
            age = parsed!.Value;
        }

        var sex = NibrsCodeRules.Single(NibrsCodes.Sex, details.Sex);
        var race = NibrsCodeRules.Single(NibrsCodes.Race, details.Race);
        var ethnicity = NibrsCodeRules.Single(NibrsCodes.Ethnicity, details.Ethnicity);
        var resident = NibrsCodeRules.Single(NibrsCodes.ResidentStatus, details.ResidentStatus);
        var officerActivity = NibrsCodeRules.Single(NibrsCodes.OfficerActivity, details.OfficerActivity);
        var officerAssignment = NibrsCodeRules.Single(NibrsCodes.OfficerAssignment, details.OfficerAssignment);

        var otherOri = string.IsNullOrWhiteSpace(details.OfficerOtherOri) ? null : details.OfficerOtherOri.Trim().ToUpperInvariant();
        if (otherOri is not null && !NibrsSettings.IsValidOri(otherOri))
            throw new DomainException("nibrs.victim.ori-invalid", "DE 25C must be a nine-character ORI of capital letters and digits (error 952).");

        var circumstances = NibrsCodeRules.Circumstances(details.Circumstances);
        var justifiable = NibrsCodeRules.Single(NibrsCodes.JustifiableHomicideCircumstance, details.JustifiableHomicideCircumstance);
        var injuries = NibrsCodeRules.Many(NibrsCodes.Injury, details.Injuries, NibrsCodeRules.MaxInjuries);
        var relationships = CheckRelationships(details.Relationships);

        VictimType = victimType;
        NameId = details.NameId;
        OffenseCodes = NibrsCodeRules.Join(offenseCodes);
        Age = age;
        Sex = sex;
        Race = race;
        Ethnicity = ethnicity;
        ResidentStatus = resident;
        OfficerActivity = officerActivity;
        OfficerAssignment = officerAssignment;
        OfficerOtherOri = otherOri;
        Circumstances = NibrsCodeRules.Join(circumstances);
        JustifiableHomicideCircumstance = justifiable;
        Injuries = NibrsCodeRules.Join(injuries);
        Relationships = NibrsCodeRules.Join(relationships.Select(r => r.ToString()));
    }

    internal void ReplaceOffenseCode(string oldCode, string newCode) =>
        OffenseCodes = NibrsCodeRules.Join(OffenseCodeList.Select(c => c == oldCode ? newCode : c));

    /// <summary>Connects the victim to one more offense of the report, unless it is connected already.</summary>
    internal void ConnectOffenseCode(string code)
    {
        if (!OffenseCodeList.Contains(code, StringComparer.Ordinal))
            OffenseCodes = NibrsCodeRules.Join(OffenseCodeList.Append(code));
    }

    internal void RemoveOffenseCode(string code) =>
        OffenseCodes = NibrsCodeRules.Join(OffenseCodeList.Where(c => c != code));

    internal void RemoveRelationshipsTo(int offenderSequenceNumber) =>
        Relationships = NibrsCodeRules.Join(RelationshipList
            .Where(r => r.OffenderSequenceNumber != offenderSequenceNumber)
            .Select(r => r.ToString()));

    private static List<NibrsRelationship> CheckRelationships(IReadOnlyList<NibrsRelationship>? relationships)
    {
        var list = (relationships ?? [])
            .Select(r => r with { Code = r.Code.Trim().ToUpperInvariant() })
            .ToList();

        if (list.Count > MaxRelationships)
            throw new DomainException("nibrs.value.too-many", $"DE 34: relate the victim to at most {MaxRelationships} offenders.");

        if (list.Select(r => r.OffenderSequenceNumber).Distinct().Count() != list.Count)
            throw new DomainException("nibrs.value.duplicate", "DE 34: the same offender is related twice (error 406).");

        foreach (var relationship in list)
        {
            if (!NibrsCodes.Relationship.Contains(relationship.Code))
                throw new DomainException("nibrs.value.invalid", $"DE 35: \"{relationship.Code}\" is not a valid relationship.");
        }

        return list;
    }
}
