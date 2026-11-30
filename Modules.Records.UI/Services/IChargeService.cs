using Modules.Records.Application.Charges.Commands.CreateCharge;
using Modules.Records.Application.Charges.Commands.ImportDpsNibrsMapping;
using Modules.Records.Application.Charges.Commands.ImportDpsOffenseCodes;
using Modules.Records.Application.Charges.Commands.SeedCharges;
using Modules.Records.Application.Charges.Commands.UpdateCharge;
using Modules.Records.Application.DTOs;

namespace Modules.Records.UI.Services;

public interface IChargeService
{
    Task<IReadOnlyList<ChargeDto>> SearchAsync(string? term = null, bool includeInactive = false, bool citationEligibleOnly = false, DateOnly? effectiveOn = null, bool includeHistorical = false, bool includeOtherStates = false, bool statuteFirst = true);
    Task<int> CountAsync(bool includeInactive = false);
    Task<Guid> CreateAsync(CreateChargeCommand command);
    Task UpdateAsync(UpdateChargeCommand command);
    Task<DpsOffenseCodeImportResult> ImportDpsOffenseCodesAsync(byte[] content, DateOnly? effectiveFrom = null);
    Task<DpsNibrsMappingImportResult> ImportDpsNibrsMappingAsync(byte[] content);
    Task ActivateAsync(Guid chargeId);
    Task DeactivateAsync(Guid chargeId);
    Task DeleteAsync(Guid chargeId);
    Task<ChargeSeedResult> SeedFromJsonAsync(string jsonContent);
    Task<IReadOnlyList<RecordChargeDto>> GetByIncidentAsync(Guid incidentId);
    Task<IReadOnlyList<RecordChargeDto>> GetByArrestAsync(Guid arrestId);
    Task<IReadOnlyList<RecordChargeDto>> GetByCitationAsync(Guid citationId);
    Task LinkToIncidentAsync(Guid incidentId, Guid chargeId);
    Task UnlinkFromIncidentAsync(Guid incidentId, Guid chargeId);
    Task LinkToArrestAsync(Guid arrestId, Guid chargeId);
    Task UnlinkFromArrestAsync(Guid arrestId, Guid chargeId);
    Task LinkToCitationAsync(Guid citationId, Guid chargeId);
    Task UnlinkFromCitationAsync(Guid citationId, Guid chargeId);
}
