using System.ComponentModel.DataAnnotations.Schema;
using System.Globalization;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Domain.Entities;

/// <summary>What an officer knows about one offender: the NIBRS Offender Segment fields.</summary>
public sealed record IncidentOffenderDetails
{
    /// <summary>The Master Name Index entry, once the offender is identified.</summary>
    public Guid? NameId { get; init; }

    /// <summary>DE 37, as reported: "34", "2530" or "00" for unknown.</summary>
    public string? Age { get; init; }

    public string? Sex { get; init; }
    public string? Race { get; init; }
    public string? Ethnicity { get; init; }
}

/// <summary>
/// One offender in an incident: the NIBRS Offender Segment. Offenders are numbered 01 to 99
/// (DE 36). When nothing at all is known, not even how many there were, the incident has a single
/// unknown offender numbered 00 with no descriptors (errors 552, 555). When witnesses saw three
/// people but cannot describe them, there are three offenders with unknown age, sex and race.
/// <para>Part of the <see cref="Incident"/> aggregate.</para>
/// </summary>
public sealed class IncidentOffender
{
    public const int MaxPerIncident = 99;
    public const int UnknownSequenceNumber = 0;

    public Guid Id { get; private set; }
    public Guid IncidentId { get; private set; }

    /// <summary>DE 36 Offender Sequence Number: 1 to 99, or 0 for the unknown offender.</summary>
    public int SequenceNumber { get; private set; }

    public Guid? NameId { get; private set; }
    public string? Age { get; private set; }
    public string? Sex { get; private set; }
    public string? Race { get; private set; }
    public string? Ethnicity { get; private set; }

    public DateTime AddedOnUtc { get; private set; }
    public Guid AddedByUserId { get; private set; }

    /// <summary>The 00 offender: nothing is known about the offenders, not even their number.</summary>
    [NotMapped]
    public bool IsUnknown => SequenceNumber == UnknownSequenceNumber;

    [NotMapped]
    public string SequenceLabel => SequenceNumber.ToString("00", CultureInfo.InvariantCulture);
    [NotMapped]
    public NibrsAge? ParsedAge => Age is null ? null : NibrsAge.Parse(Age, allowInfantCodes: false);

    /// <summary>Age, sex and race are all known (errors 558 and 559 look for one such offender).</summary>
    [NotMapped]
    public bool HasKnownAgeSexAndRace =>
        !IsUnknown && ParsedAge is { IsUnknown: false } && Sex is "M" or "F" && Race is not null and not "U";

    /// <summary>Age, sex and race are all reported as unknown (error 472: the relationship must then be RU).</summary>
    [NotMapped]
    public bool HasAllUnknownDescriptors =>
        !IsUnknown && ParsedAge is { IsUnknown: true } && Sex == "U" && Race == "U";

    [NotMapped]
    public IncidentOffenderDetails Details => new()
    {
        NameId = NameId,
        Age = Age,
        Sex = Sex,
        Race = Race,
        Ethnicity = Ethnicity,
    };

    private IncidentOffender() { } // EF

    internal IncidentOffender(Guid incidentId, int sequenceNumber, Guid userId, DateTime nowUtc)
    {
        Id = Guid.NewGuid();
        IncidentId = incidentId;
        SequenceNumber = sequenceNumber;
        AddedOnUtc = nowUtc;
        AddedByUserId = userId;
    }

    /// <summary>Points the segment at another name, for a name merge or unmerge. The descriptors stay as reported.</summary>
    internal void MoveNameLink(Guid toNameId) => NameId = toNameId;

    internal void Apply(IncidentOffenderDetails details)
    {
        if (IsUnknown)
        {
            if (details.NameId is not null || !string.IsNullOrWhiteSpace(details.Age) || !string.IsNullOrWhiteSpace(details.Sex)
                || !string.IsNullOrWhiteSpace(details.Race) || !string.IsNullOrWhiteSpace(details.Ethnicity))
            {
                throw new DomainException("nibrs.offender.unknown-has-data",
                    "The unknown offender (00) has no age, sex, race, ethnicity or name (error 552). "
                    + "Remove it and add a numbered offender instead.");
            }

            return;
        }

        string? age = null;
        if (!string.IsNullOrWhiteSpace(details.Age))
        {
            if (!NibrsAge.TryParse(details.Age, allowInfantCodes: false, out var parsed, out var error))
                throw new DomainException("nibrs.age.invalid", $"DE 37 Age of Offender: {error}");
            age = parsed!.Value;
        }

        var sex = NibrsCodeRules.Single(NibrsCodes.Sex, details.Sex);
        var race = NibrsCodeRules.Single(NibrsCodes.Race, details.Race);
        var ethnicity = NibrsCodeRules.Single(NibrsCodes.Ethnicity, details.Ethnicity);

        NameId = details.NameId;
        Age = age;
        Sex = sex;
        Race = race;
        Ethnicity = ethnicity;
    }
}
