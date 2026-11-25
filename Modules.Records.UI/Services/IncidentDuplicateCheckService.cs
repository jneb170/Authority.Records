using MediatR;
using Modules.Records.Application.Incidents.Queries.FindPossibleDuplicateIncidents;

namespace Modules.Records.UI.Services;

/// <summary>The possible-duplicate warning on incident create (roadmap 2.7).</summary>
public interface IIncidentDuplicateCheckService
{
    Task<IReadOnlyList<PossibleDuplicateIncidentDto>> FindAsync(
        string? cfsNumber, Guid? locationId = null, DateTime? occurredOnUtc = null, Guid? excludeIncidentId = null);
}

public sealed class IncidentDuplicateCheckService : IIncidentDuplicateCheckService
{
    private readonly ISender _sender;

    public IncidentDuplicateCheckService(ISender sender) => _sender = sender;

    public Task<IReadOnlyList<PossibleDuplicateIncidentDto>> FindAsync(
        string? cfsNumber, Guid? locationId = null, DateTime? occurredOnUtc = null, Guid? excludeIncidentId = null) =>
        _sender.Send(new FindPossibleDuplicateIncidentsQuery(cfsNumber, locationId, occurredOnUtc, excludeIncidentId));
}
