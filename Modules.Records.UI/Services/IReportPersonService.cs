using Modules.Records.Application.DTOs;

namespace Modules.Records.UI.Services;

/// <summary>The people on a report (incident persons section), as a thin wrapper over MediatR.</summary>
public interface IReportPersonService
{
    Task<ReportPersonsDto> GetAsync(string ownerType, Guid ownerId);

    /// <summary>Puts a name on the report in a role. Returns the involvement id.</summary>
    Task<Guid> AddAsync(string ownerType, Guid ownerId, Guid nameId, Guid roleId, DateTime? involvedOn);

    /// <summary>
    /// Saves the person's role and details together (all or nothing). Returns the id of the
    /// involvement that now holds the person, which is a new one after a role change. <paramref name="expectedIncidentVersion"/>
    /// is the incident's version the row was read with (<c>ReportPersonDto.IncidentVersion</c>); a save over a newer one is
    /// refused as stale, as after a victim's pseudonym is withdrawn (roadmap 1.27 follow-up).
    /// </summary>
    Task<Guid> UpdateAsync(Guid involvementId, Guid roleId, bool? statementTaken, int? estimatedAgeLow, int? estimatedAgeHigh, string? descriptionAtTime,
        Guid? expectedIncidentVersion = null);

    Task RefreshAsync(Guid involvementId);

    Task RemoveAsync(Guid involvementId);
}
