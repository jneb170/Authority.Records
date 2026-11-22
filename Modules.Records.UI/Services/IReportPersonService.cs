using Modules.Records.Application.DTOs;

namespace Modules.Records.UI.Services;

/// <summary>The people on a report (incident persons section), as a thin wrapper over MediatR.</summary>
public interface IReportPersonService
{
    Task<ReportPersonsDto> GetAsync(string ownerType, Guid ownerId);

    /// <summary>Puts a name on the report in a role. Returns the involvement id.</summary>
    Task<Guid> AddAsync(string ownerType, Guid ownerId, Guid nameId, Guid roleId, DateTime? involvedOn);

    /// <summary>Moves the person to another role; returns the id of the involvement that now holds them.</summary>
    Task<Guid> ChangeRoleAsync(Guid involvementId, Guid roleId, DateTime? involvedOn);

    Task UpdateDetailsAsync(Guid involvementId, bool? statementTaken, int? estimatedAgeLow, int? estimatedAgeHigh, string? descriptionAtTime);

    Task RefreshAsync(Guid involvementId);

    Task RemoveAsync(Guid involvementId);
}
