using Modules.Records.Application.DTOs;
using Modules.Records.UI.Services;

namespace Modules.Records.UI.Tests.Charges;

/// <summary>A charge search that answers <see cref="Answer"/> and records how each page asked for it.</summary>
internal sealed class FakeChargeService : IChargeService
{
    public IReadOnlyList<ChargeDto> Answer { get; set; } = [];

    public List<(string? Term, bool IncludeOtherStates, bool StatuteFirst)> Searches { get; } = [];

    public Task<IReadOnlyList<ChargeDto>> SearchAsync(string? term = null, bool includeInactive = false, bool citationEligibleOnly = false,
        DateOnly? effectiveOn = null, bool includeHistorical = false, bool includeOtherStates = false, bool statuteFirst = true)
    {
        Searches.Add((term, includeOtherStates, statuteFirst));
        return Task.FromResult(Answer);
    }

    public Task<IReadOnlyList<RecordChargeDto>> GetByIncidentAsync(Guid incidentId) => throw new NotSupportedException();
    public Task<IReadOnlyList<RecordChargeDto>> GetByArrestAsync(Guid arrestId) => throw new NotSupportedException();
    public Task<IReadOnlyList<RecordChargeDto>> GetByCitationAsync(Guid citationId) => throw new NotSupportedException();
    public Task UnlinkFromIncidentAsync(Guid incidentId, Guid chargeId) => throw new NotSupportedException();
    public Task UnlinkFromArrestAsync(Guid arrestId, Guid chargeId) => throw new NotSupportedException();
    public Task UnlinkFromCitationAsync(Guid citationId, Guid chargeId) => throw new NotSupportedException();
}
