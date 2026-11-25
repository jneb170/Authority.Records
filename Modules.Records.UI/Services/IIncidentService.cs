using Modules.Records.Application.Incidents.Queries.GetIncidentReadiness;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.UI.Services;

public interface IIncidentService
{
    Task<IReadOnlyList<IncidentDto>> GetByJurisdictionAsync();
    /// <summary>One page of the Incidents list, filtered and sorted in the database (issue #130).</summary>
    Task<IncidentsPage> GetPageAsync(GetIncidentsPageQuery query, CancellationToken cancellationToken = default);
    /// <summary>One page of the deleted incidents a supervisor can restore (issues #122, #130).</summary>
    Task<IncidentsPage> GetDeletedPageAsync(GetDeletedIncidentsPageQuery query, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<IncidentDto>> SearchAsync(string? term);
    Task<IncidentDto?> GetByIdAsync(Guid id);
    Task<IncidentDto?> GetByRecordNumberAsync(long recordNumber);
    Task<long> CreateAsync(IncidentDetails details);
    Task OpenAsync(Guid id);
    Task CloseAsync(Guid id);
    Task ArchiveAsync(Guid id);
    Task UpdateDetailsAsync(Guid id, IncidentDetails details, Guid? locationId = null, DateTime? occurredOn = null);
    Task SavePageAsync(
        Guid id,
        IncidentDetails details,
        Guid? locationId = null,
        DateTime? occurredOn = null,
        IReadOnlyCollection<Guid>? chargeIdsToAdd = null,
        IReadOnlyCollection<Guid>? chargeIdsToRemove = null);
    Task AcquireLockAsync(Guid id);
    Task RenewLockAsync(Guid id);
    Task ReleaseLockAsync(Guid id);
    Task SoftDeleteAsync(Guid id);
    Task RestoreAsync(Guid id);
    Task VoidAsync(Guid id, string reason);
    Task ReopenAsync(Guid id, string reason);
    Task<IncidentReadinessDto> GetReadinessAsync(Guid id);
    Task<IReadOnlyList<IncidentDto>> GetDeletedAsync();
}
