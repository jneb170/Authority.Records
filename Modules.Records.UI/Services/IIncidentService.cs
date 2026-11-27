using Modules.Records.Application.Common.Paging;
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
    /// <summary>
    /// One page of the incidents matching <paramref name="term"/>, newest first. An empty term lists the newest
    /// incidents. The page size is capped by the query's validator, as for the API.
    /// </summary>
    Task<IncidentsPage> SearchAsync(string? term, int pageNumber = 1, int pageSize = ListPaging.DefaultPageSize, CancellationToken cancellationToken = default,
        bool excludeVoidedAndArchived = false);
    Task<IncidentDto?> GetByIdAsync(Guid id);
    Task<IncidentDto?> GetByRecordNumberAsync(long recordNumber);
    Task<long> CreateAsync(IncidentDetails details);
    /// <summary>
    /// The page's Open action. Where the agency reviews incident reports (roadmap 1.1) and allows self-approval, and the
    /// user may approve their own report, it submits and approves the report in one step, recorded in its review
    /// history and audit trail as a self-approval; returns true then. Otherwise it opens the report as before, which
    /// an agency that reviews reports refuses until the report is approved.
    /// </summary>
    Task<bool> OpenAsync(Guid id);
    Task CloseAsync(Guid id);
    Task ArchiveAsync(Guid id);
    /// <param name="occurredOnTimeZoneId">The zone <paramref name="occurredOn"/> was converted to UTC with (#134).</param>
    Task UpdateDetailsAsync(Guid id, IncidentDetails details, Guid? locationId = null, DateTime? occurredOn = null, string? occurredOnTimeZoneId = null);
    Task SavePageAsync(
        Guid id,
        IncidentDetails details,
        Guid? locationId = null,
        DateTime? occurredOn = null,
        IReadOnlyCollection<Guid>? chargeIdsToAdd = null,
        IReadOnlyCollection<Guid>? chargeIdsToRemove = null,
        string? occurredOnTimeZoneId = null,
        // 1.25 PR 5: the version the page loaded the record with; a save over a newer one is refused.
        Guid? expectedVersion = null);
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
