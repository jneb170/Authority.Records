using MediatR;
using Modules.Records.Application.Charges.Commands.UnlinkChargeFromArrest;
using Modules.Records.Application.Charges.Commands.UnlinkChargeFromCitation;
using Modules.Records.Application.Charges.Commands.UnlinkChargeFromIncident;
using Modules.Records.Application.Charges.Queries.GetChargesByArrest;
using Modules.Records.Application.Charges.Queries.GetChargesByCitation;
using Modules.Records.Application.Charges.Queries.GetChargesByIncident;
using Modules.Records.Application.Charges.Queries.SearchCharges;
using Modules.Records.Application.DTOs;

namespace Modules.Records.UI.Services;

public sealed class ChargeService : IChargeService
{
    private readonly ISender _sender;

    public ChargeService(ISender sender)
    {
        _sender = sender;
    }

    // The picker's search: the agency's own state's rows in effect, statute-citing rows first. The whole catalog is the
    // React Charges screen's (GET /api/v1/admin/charges).
    public Task<IReadOnlyList<ChargeDto>> SearchAsync(string? term = null, bool includeInactive = false, bool citationEligibleOnly = false, DateOnly? effectiveOn = null, bool statuteFirst = true) =>
        _sender.Send(new SearchChargesQuery(term, includeInactive, citationEligibleOnly, effectiveOn, StatuteFirst: statuteFirst));

    public Task<IReadOnlyList<RecordChargeDto>> GetByIncidentAsync(Guid incidentId) =>
        _sender.Send(new GetChargesByIncidentQuery(incidentId));

    public Task<IReadOnlyList<RecordChargeDto>> GetByArrestAsync(Guid arrestId) =>
        _sender.Send(new GetChargesByArrestQuery(arrestId));

    public Task<IReadOnlyList<RecordChargeDto>> GetByCitationAsync(Guid citationId) =>
        _sender.Send(new GetChargesByCitationQuery(citationId));

    public Task UnlinkFromIncidentAsync(Guid incidentId, Guid chargeId) =>
        _sender.Send(new UnlinkChargeFromIncidentCommand(incidentId, chargeId));

    public Task UnlinkFromArrestAsync(Guid arrestId, Guid chargeId) =>
        _sender.Send(new UnlinkChargeFromArrestCommand(arrestId, chargeId));

    public Task UnlinkFromCitationAsync(Guid citationId, Guid chargeId) =>
        _sender.Send(new UnlinkChargeFromCitationCommand(citationId, chargeId));
}
