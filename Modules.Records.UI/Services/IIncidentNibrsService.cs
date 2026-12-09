using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Domain.Entities;

namespace Modules.Records.UI.Services;

/// <summary>The incident's NIBRS offense, victim and offender segments: thin wrappers over MediatR.</summary>
public interface IIncidentNibrsService
{
    Task<IncidentNibrsDto> GetAsync(Guid incidentId);

    Task<Guid> SaveOffenseAsync(Guid incidentId, Guid? offenseId, string offenseCode, IncidentOffenseDetails details);
    Task RemoveOffenseAsync(Guid incidentId, Guid offenseId);
    Task<IReadOnlyList<string>> AddOffensesFromChargesAsync(Guid incidentId);

    /// <param name="openedNameId">The name the victim was linked to when the form was opened; the save is refused if it has since moved.</param>
    /// <param name="expectedVersion">
    /// The incident's version the victim was read with (<c>IncidentVictimDto.IncidentVersion</c>); a change saved over a newer
    /// one is refused as stale, as after a victim's pseudonym is withdrawn (roadmap 1.27 follow-up).
    /// </param>
    Task<Guid> SaveVictimAsync(Guid incidentId, Guid? victimId, IncidentVictimDetails details, Guid? openedNameId = null, Guid? expectedVersion = null);
    Task RemoveVictimAsync(Guid incidentId, Guid victimId);

    /// <param name="openedNameId">The name the offender was linked to when the form was opened; the save is refused if it has since moved.</param>
    /// <param name="expectedVersion">As for a victim: the offender's <c>IncidentVersion</c>.</param>
    Task<Guid> SaveOffenderAsync(Guid incidentId, Guid? offenderId, IncidentOffenderDetails details, Guid? openedNameId = null, Guid? expectedVersion = null);
    Task<Guid> AddUnknownOffenderAsync(Guid incidentId);
    Task RemoveOffenderAsync(Guid incidentId, Guid offenderId);

    /// <summary>DE 2A Cargo Theft: true, false, or null to clear the answer.</summary>
    Task SetCargoTheftAsync(Guid incidentId, bool? cargoTheft);

    /// <summary>Clears the incident by exceptional means (DE 4, DE 5), or replaces its clearance, with the reason.</summary>
    Task SetExceptionalClearanceAsync(Guid incidentId, string code, DateOnly date, bool conditionsConfirmed, string reason);

    /// <summary>Removes the incident's exceptional clearance (DE 4 back to N), with the reason.</summary>
    Task RemoveExceptionalClearanceAsync(Guid incidentId, string reason);

    /// <summary>The Texas family violence override (DPS T2): true, false, or null to report the derived value. Texas agencies only.</summary>
    Task SetTexasFamilyViolenceAsync(Guid incidentId, bool? familyViolence);

    /// <summary>Adds a Texas sexual assault (DPS Segment 9) line. Texas agencies only. Returns the line's id.</summary>
    Task<Guid> AddTexasSexOffenseAsync(Guid incidentId, TexasSexOffenseLine line);

    Task UpdateTexasSexOffenseAsync(Guid incidentId, Guid lineId, TexasSexOffenseLine line);

    Task RemoveTexasSexOffenseAsync(Guid incidentId, Guid lineId);

    /// <summary>
    /// An offense's property answer (roadmap 1.10N, D8): 1 = None, 8 = Unknown, or null to clear it; for a 35A answered None,
    /// the drug types not seized (D10), replacing those stored (null or none clears them).
    /// </summary>
    Task SetOffensePropertyLossAsync(Guid incidentId, Guid offenseId, string? propertyLoss, IReadOnlyList<string>? drugTypesNotSeized);

    /// <summary>The incident's choice of the drug types reported first past three drug entries (D7): up to two DE 20 codes, none to follow the agency.</summary>
    Task SetDrugPriorityAsync(Guid incidentId, IReadOnlyList<string> drugTypes);

    /// <summary>The Texas drug seizure (DPS Segment 8: fields and gardens, labs, precursors; D17), or null to clear it. Texas agencies only.</summary>
    Task SetTexasDrugSeizureAsync(Guid incidentId, TexasDrugSeizure? seizure);
}
