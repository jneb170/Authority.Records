using MediatR;
using Modules.Records.Application.Citations.Queries.GetCitationByRecordNumber;
using Modules.Records.Application.Citations.Queries.GetCitationChargeStatute;
using Modules.Records.Application.Citations.Queries.GetCitationIssueProblems;
using Modules.Records.Application.Citations.Queries.GetCitationPrintNotices;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Services;

public sealed class CitationService : ICitationService
{
    private readonly ISender _sender;

    public CitationService(ISender sender)
    {
        _sender = sender;
    }

    public Task<CitationDto?> GetByRecordNumberAsync(long recordNumber) =>
        _sender.Send(GetCitationByRecordNumberQuery.ForCitationForm(recordNumber));

    public Task<IReadOnlyList<CitationIssueProblem>?> GetIssueProblemsAsync(Guid id) =>
        _sender.Send(new GetCitationIssueProblemsQuery(id));

    public Task<CitationChargeStatuteDto?> GetChargeStatuteAsync(Guid id) =>
        _sender.Send(new GetCitationChargeStatuteQuery(id));

    public Task<CitationPrintNoticesDto> GetPrintNoticesAsync() =>
        _sender.Send(new GetCitationPrintNoticesQuery());
}
