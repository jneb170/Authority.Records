using MediatR;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.UI.Services;

public sealed class ArrestNibrsService(ISender sender) : IArrestNibrsService
{
    public Task<NibrsArrestReportDto> GetAsync(NibrsArrestSourceKind kind, Guid recordId) =>
        kind == NibrsArrestSourceKind.Arrest
            ? sender.Send(new GetArrestNibrsQuery(recordId))
            : sender.Send(new GetCitationNibrsQuery(recordId));

    public Task UpdateAsync(NibrsArrestSourceKind kind, Guid recordId, NibrsArresteeDetails details) =>
        kind == NibrsArrestSourceKind.Arrest
            ? sender.Send(new UpdateArrestNibrsCommand(recordId, details))
            : sender.Send(new UpdateCitationNibrsCommand(recordId, details));

    public Task SetLinkReportingAsync(NibrsArrestSourceKind kind, Guid recordId, Guid incidentId, bool reportAsArrestee) =>
        kind == NibrsArrestSourceKind.Arrest
            ? sender.Send(new SetArrestLinkReportingCommand(recordId, incidentId, reportAsArrestee))
            : sender.Send(new SetCitationLinkReportingCommand(recordId, incidentId, reportAsArrestee));
}
