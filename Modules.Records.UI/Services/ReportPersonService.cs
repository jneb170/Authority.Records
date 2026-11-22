using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.RefreshReportPerson;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateReportPerson;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Services;

public sealed class ReportPersonService : IReportPersonService
{
    private readonly ISender _sender;

    public ReportPersonService(ISender sender)
    {
        _sender = sender;
    }

    public Task<ReportPersonsDto> GetAsync(string ownerType, Guid ownerId) =>
        _sender.Send(new GetReportPersonsQuery(ownerType, ownerId));

    public Task<Guid> AddAsync(string ownerType, Guid ownerId, Guid nameId, Guid roleId, DateTime? involvedOn) =>
        _sender.Send(new LinkNameInvolvementCommand(ownerType, ownerId, nameId, roleId, involvedOn));

    public Task<Guid> ChangeRoleAsync(Guid involvementId, Guid roleId, DateTime? involvedOn) =>
        _sender.Send(new UpdateInvolvementCommand(MasterIndexTypes.Name, involvementId, roleId, involvedOn));

    public Task UpdateDetailsAsync(Guid involvementId, bool? statementTaken, int? estimatedAgeLow, int? estimatedAgeHigh, string? descriptionAtTime) =>
        _sender.Send(new UpdateReportPersonCommand(involvementId, statementTaken, estimatedAgeLow, estimatedAgeHigh, descriptionAtTime));

    public Task RefreshAsync(Guid involvementId) =>
        _sender.Send(new RefreshReportPersonCommand(involvementId));

    public Task RemoveAsync(Guid involvementId) =>
        _sender.Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, involvementId));
}
