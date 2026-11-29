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
    Task<Guid> SaveVictimAsync(Guid incidentId, Guid? victimId, IncidentVictimDetails details, Guid? openedNameId = null);
    Task RemoveVictimAsync(Guid incidentId, Guid victimId);

    /// <param name="openedNameId">The name the offender was linked to when the form was opened; the save is refused if it has since moved.</param>
    Task<Guid> SaveOffenderAsync(Guid incidentId, Guid? offenderId, IncidentOffenderDetails details, Guid? openedNameId = null);
    Task<Guid> AddUnknownOffenderAsync(Guid incidentId);
    Task RemoveOffenderAsync(Guid incidentId, Guid offenderId);

    /// <summary>DE 2A Cargo Theft: true, false, or null to clear the answer.</summary>
    Task SetCargoTheftAsync(Guid incidentId, bool? cargoTheft);

    /// <summary>Clears the incident by exceptional means (DE 4, DE 5), or replaces its clearance, with the reason.</summary>
    Task SetExceptionalClearanceAsync(Guid incidentId, string code, DateOnly date, bool conditionsConfirmed, string reason);

    /// <summary>Removes the incident's exceptional clearance (DE 4 back to N), with the reason.</summary>
    Task RemoveExceptionalClearanceAsync(Guid incidentId, string reason);
}
