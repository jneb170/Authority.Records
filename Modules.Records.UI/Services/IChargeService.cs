using Modules.Records.Application.DTOs;

namespace Modules.Records.UI.Services;

public interface IChargeService
{
    Task<IReadOnlyList<ChargeDto>> SearchAsync(string? term = null, bool includeInactive = false, bool citationEligibleOnly = false, DateOnly? effectiveOn = null, bool includeHistorical = false, bool includeOtherStates = false, bool statuteFirst = true);
    Task<IReadOnlyList<RecordChargeDto>> GetByIncidentAsync(Guid incidentId);
    Task<IReadOnlyList<RecordChargeDto>> GetByArrestAsync(Guid arrestId);
    Task<IReadOnlyList<RecordChargeDto>> GetByCitationAsync(Guid citationId);
    Task UnlinkFromIncidentAsync(Guid incidentId, Guid chargeId);
    Task UnlinkFromArrestAsync(Guid arrestId, Guid chargeId);
    Task UnlinkFromCitationAsync(Guid citationId, Guid chargeId);
}
