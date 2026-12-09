using MediatR;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Domain.Entities;

namespace Modules.Records.UI.Services;

public sealed class IncidentNibrsService(ISender sender) : IIncidentNibrsService
{
    public Task<IncidentNibrsDto> GetAsync(Guid incidentId) =>
        sender.Send(new GetIncidentNibrsQuery(incidentId));

    public Task<Guid> SaveOffenseAsync(Guid incidentId, Guid? offenseId, string offenseCode, IncidentOffenseDetails details) =>
        sender.Send(new SaveIncidentOffenseCommand(incidentId, offenseId, offenseCode, details));

    public Task RemoveOffenseAsync(Guid incidentId, Guid offenseId) =>
        sender.Send(new RemoveIncidentOffenseCommand(incidentId, offenseId));

    public Task<IReadOnlyList<string>> AddOffensesFromChargesAsync(Guid incidentId) =>
        sender.Send(new AddOffensesFromChargesCommand(incidentId));

    public Task<Guid> SaveVictimAsync(Guid incidentId, Guid? victimId, IncidentVictimDetails details, Guid? openedNameId = null, Guid? expectedVersion = null) =>
        sender.Send(new SaveIncidentVictimCommand(incidentId, victimId, details, openedNameId, expectedVersion));

    public Task RemoveVictimAsync(Guid incidentId, Guid victimId) =>
        sender.Send(new RemoveIncidentVictimCommand(incidentId, victimId));

    public Task<Guid> SaveOffenderAsync(Guid incidentId, Guid? offenderId, IncidentOffenderDetails details, Guid? openedNameId = null, Guid? expectedVersion = null) =>
        sender.Send(new SaveIncidentOffenderCommand(incidentId, offenderId, details, openedNameId, expectedVersion));

    public Task<Guid> AddUnknownOffenderAsync(Guid incidentId) =>
        sender.Send(new AddUnknownOffenderCommand(incidentId));

    public Task RemoveOffenderAsync(Guid incidentId, Guid offenderId) =>
        sender.Send(new RemoveIncidentOffenderCommand(incidentId, offenderId));

    public Task SetCargoTheftAsync(Guid incidentId, bool? cargoTheft) =>
        sender.Send(new SetIncidentCargoTheftCommand(incidentId, cargoTheft));

    public Task SetExceptionalClearanceAsync(Guid incidentId, string code, DateOnly date, bool conditionsConfirmed, string reason) =>
        sender.Send(new SetExceptionalClearanceCommand(incidentId, code, date, conditionsConfirmed, reason));

    public Task RemoveExceptionalClearanceAsync(Guid incidentId, string reason) =>
        sender.Send(new RemoveExceptionalClearanceCommand(incidentId, reason));

    public Task SetTexasFamilyViolenceAsync(Guid incidentId, bool? familyViolence) =>
        sender.Send(new SetTexasFamilyViolenceCommand(incidentId, familyViolence));

    public Task<Guid> AddTexasSexOffenseAsync(Guid incidentId, TexasSexOffenseLine line) =>
        sender.Send(new AddTexasSexOffenseCommand(incidentId, line));

    public Task UpdateTexasSexOffenseAsync(Guid incidentId, Guid lineId, TexasSexOffenseLine line) =>
        sender.Send(new UpdateTexasSexOffenseCommand(incidentId, lineId, line));

    public Task RemoveTexasSexOffenseAsync(Guid incidentId, Guid lineId) =>
        sender.Send(new RemoveTexasSexOffenseCommand(incidentId, lineId));

    public Task SetOffensePropertyLossAsync(Guid incidentId, Guid offenseId, string? propertyLoss, IReadOnlyList<string>? drugTypesNotSeized) =>
        sender.Send(new SetOffensePropertyLossCommand(incidentId, offenseId, propertyLoss, drugTypesNotSeized));

    public Task SetDrugPriorityAsync(Guid incidentId, IReadOnlyList<string> drugTypes) =>
        sender.Send(new SetIncidentDrugPriorityCommand(incidentId, drugTypes));

    public Task SetTexasDrugSeizureAsync(Guid incidentId, TexasDrugSeizure? seizure) =>
        sender.Send(new SetTexasDrugSeizureCommand(incidentId, seizure));
}
