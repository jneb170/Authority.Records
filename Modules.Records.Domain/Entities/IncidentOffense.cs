using System.ComponentModel.DataAnnotations.Schema;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Domain.Entities;

/// <summary>What an officer enters for one offense: the NIBRS Offense Segment fields other than the code.</summary>
public sealed record IncidentOffenseDetails
{
    /// <summary>DE 7: A, C or U.</summary>
    public string? AttemptedCompleted { get; init; }

    /// <summary>DE 8: up to three of A, C, D, R, or N alone.</summary>
    public IReadOnlyList<string> OffenderSuspectedOfUsing { get; init; } = [];

    /// <summary>DE 8A: up to five bias codes, or 88 or 99 alone.</summary>
    public IReadOnlyList<string> BiasMotivations { get; init; } = [];

    /// <summary>DE 9: one location type.</summary>
    public string? LocationType { get; init; }

    /// <summary>DE 10: hotel rooms or storage units entered, for a burglary of a hotel or storage facility.</summary>
    public int? PremisesEntered { get; init; }

    /// <summary>DE 11: F or N, for a burglary.</summary>
    public string? MethodOfEntry { get; init; }

    /// <summary>DE 12: up to three criminal activity or gang codes.</summary>
    public IReadOnlyList<string> CriminalActivities { get; init; } = [];

    /// <summary>DE 13: up to three weapons or force, each with the automatic indicator.</summary>
    public IReadOnlyList<NibrsWeapon> Weapons { get; init; } = [];
}

/// <summary>
/// One NIBRS Group A offense on an incident: the Offense Segment. It is classified by the
/// FBI definition of what happened, so its code is chosen by the officer, usually from the
/// candidates the linked charges suggest, and need not match a charge's statute one for one.
/// Each offense code appears once per incident (error 262).
/// <para>
/// Part of the <see cref="Incident"/> aggregate: added and changed only through the incident, so
/// the incident's lock and lifecycle rules apply. Required fields may be blank while the report is
/// being written; the incident's NIBRS check lists what is missing.
/// </para>
/// </summary>
public sealed class IncidentOffense
{
    public const int MaxPerIncident = 10;

    /// <summary>DE 10 Number of Premises Entered is from 1 to this (error 202).</summary>
    public const int MaxPremisesEntered = 99;

    public Guid Id { get; private set; }
    public Guid IncidentId { get; private set; }

    /// <summary>DE 6 UCR Offense Code: a current Group A code from <see cref="NibrsOffenses"/>.</summary>
    public string OffenseCode { get; private set; } = string.Empty;

    public string? AttemptedCompleted { get; private set; }
    public string OffenderSuspectedOfUsing { get; private set; } = string.Empty;
    public string BiasMotivations { get; private set; } = string.Empty;
    public string? LocationType { get; private set; }
    public int? PremisesEntered { get; private set; }
    public string? MethodOfEntry { get; private set; }
    public string CriminalActivities { get; private set; } = string.Empty;
    public string Weapons { get; private set; } = string.Empty;

    /// <summary>
    /// The offense's property answer (roadmap 1.10N, D8): DE 14 1 = None (nothing was taken, damaged or seized) or 8 =
    /// Unknown, for an offense that uses property when no item on the report covers it; null when not answered. Set by
    /// <see cref="Incident.SetOffensePropertyLoss"/>, never by the offense save, and cleared when the offense is
    /// reclassified to a code that does not use property. Each answer adds a None or an Unknown Property Segment
    /// (<see cref="NibrsPropertySegments"/>).
    /// </summary>
    public string? PropertyLoss { get; private set; }

    /// <summary>
    /// DE 20 on the None segment (roadmap 1.10N, D10): the drug types of a 35A answered None that were not seized (flushed,
    /// swallowed, or used in an undercover buy), up to three codes joined as the offense's other multi-valued codes are,
    /// in code order; null when none. Set with <see cref="PropertyLoss"/> by <see cref="Incident.SetOffensePropertyLoss"/>
    /// and cleared when the offense is reclassified to another code.
    /// </summary>
    public string? DrugTypesNotSeized { get; private set; }

    public DateTime AddedOnUtc { get; private set; }
    public Guid AddedByUserId { get; private set; }

    [NotMapped]
    public NibrsOffense Offense => NibrsOffenses.Find(OffenseCode)!;
    [NotMapped]
    public IReadOnlyList<string> OffenderSuspectedOfUsingCodes => NibrsCodeRules.Split(OffenderSuspectedOfUsing);
    [NotMapped]
    public IReadOnlyList<string> BiasMotivationCodes => NibrsCodeRules.Split(BiasMotivations);
    [NotMapped]
    public IReadOnlyList<string> CriminalActivityCodes => NibrsCodeRules.Split(CriminalActivities);
    [NotMapped]
    public IReadOnlyList<string> DrugTypesNotSeizedCodes => NibrsCodeRules.Split(DrugTypesNotSeized);
    [NotMapped]
    public IReadOnlyList<NibrsWeapon> WeaponList => NibrsCodeRules.Split(Weapons).Select(NibrsWeapon.Parse).ToList();

    [NotMapped]
    public IncidentOffenseDetails Details => new()
    {
        AttemptedCompleted = AttemptedCompleted,
        OffenderSuspectedOfUsing = OffenderSuspectedOfUsingCodes,
        BiasMotivations = BiasMotivationCodes,
        LocationType = LocationType,
        PremisesEntered = PremisesEntered,
        MethodOfEntry = MethodOfEntry,
        CriminalActivities = CriminalActivityCodes,
        Weapons = WeaponList,
    };

    private IncidentOffense() { } // EF

    internal IncidentOffense(Guid incidentId, string offenseCode, IncidentOffenseDetails details, Guid userId, DateTime nowUtc)
    {
        Id = Guid.NewGuid();
        IncidentId = incidentId;
        OffenseCode = offenseCode;
        AddedOnUtc = nowUtc;
        AddedByUserId = userId;
        Apply(details);
    }

    /// <summary>
    /// Gives the offense a new code. A property answer the new code does not take is cleared (roadmap 1.10N, D8): no
    /// screen offers the answer on such an offense, so it could not be cleared afterwards. The drug types not seized
    /// belong to a 35A only (D10).
    /// </summary>
    internal void Reclassify(string offenseCode)
    {
        OffenseCode = offenseCode;
        if (!NibrsOffenseFields.UsesProperty(offenseCode))
            PropertyLoss = null;
        if (offenseCode != NibrsPropertySegments.DrugViolations)
            DrugTypesNotSeized = null;
    }

    /// <summary>Sets the property answer and the drug types not seized, already checked by the incident.</summary>
    internal void SetPropertyLoss(string? propertyLoss, IReadOnlyList<string> drugTypesNotSeized)
    {
        PropertyLoss = propertyLoss;
        DrugTypesNotSeized = drugTypesNotSeized.Count == 0 ? null : NibrsCodeRules.Join(drugTypesNotSeized);
    }

    /// <summary>Checks every value first, so a rejected save leaves the offense unchanged.</summary>
    internal void Apply(IncidentOffenseDetails details)
    {
        var attemptedCompleted = NibrsCodeRules.Single(NibrsCodes.AttemptedCompleted, details.AttemptedCompleted);
        var suspectedOfUsing = NibrsCodeRules.Many(NibrsCodes.OffenderSuspectedOfUsing, details.OffenderSuspectedOfUsing, NibrsCodeRules.MaxSuspectedOfUsing);
        var bias = NibrsCodeRules.Many(NibrsCodes.BiasMotivation, details.BiasMotivations, NibrsCodeRules.MaxBiasMotivations);
        var locationType = NibrsCodeRules.Single(NibrsCodes.LocationType, details.LocationType);
        var methodOfEntry = NibrsCodeRules.Single(NibrsCodes.MethodOfEntry, details.MethodOfEntry);
        var activities = NibrsCodeRules.CriminalActivities(details.CriminalActivities);
        var weapons = NibrsCodeRules.Weapons(details.Weapons);

        if (details.PremisesEntered is { } premises && (premises < 1 || premises > MaxPremisesEntered))
        {
            throw new Common.Exceptions.DomainException("nibrs.offense.premises-range",
                $"DE 10 Number of Premises Entered must be from 1 to {MaxPremisesEntered} (error 202).");
        }

        AttemptedCompleted = attemptedCompleted;
        OffenderSuspectedOfUsing = NibrsCodeRules.Join(suspectedOfUsing);
        BiasMotivations = NibrsCodeRules.Join(bias);
        LocationType = locationType;
        PremisesEntered = details.PremisesEntered;
        MethodOfEntry = methodOfEntry;
        CriminalActivities = NibrsCodeRules.Join(activities);
        Weapons = NibrsCodeRules.Join(weapons.Select(w => w.ToString()));
    }
}
