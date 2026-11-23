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

    Task<Guid> SaveVictimAsync(Guid incidentId, Guid? victimId, IncidentVictimDetails details);
    Task RemoveVictimAsync(Guid incidentId, Guid victimId);

    Task<Guid> SaveOffenderAsync(Guid incidentId, Guid? offenderId, IncidentOffenderDetails details);
    Task<Guid> AddUnknownOffenderAsync(Guid incidentId);
    Task RemoveOffenderAsync(Guid incidentId, Guid offenderId);
}
