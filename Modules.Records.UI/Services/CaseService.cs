using FluentValidation;
using MediatR;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.DTOs;

namespace Modules.Records.UI.Services;

/// <summary>
/// The case as the classic incident page's case panel reads and opens it (<c>CasePanel</c>). The case page itself is the
/// React screen (<c>/app/cases</c>, classic retirement B17), which sends the case's requests over <c>/api/v1</c>.
/// </summary>
public interface ICaseService
{
    Task<CaseDetailDto?> GetByIncidentAsync(long incidentRecordNumber);

    Task<Guid> OpenAsync(Guid incidentId);
}

/// <summary>Thin wrapper over the case query and command the panel sends.</summary>
public sealed class CaseService(ISender sender) : ICaseService
{
    public Task<CaseDetailDto?> GetByIncidentAsync(long incidentRecordNumber) =>
        sender.Send(new GetCaseByIncidentQuery(incidentRecordNumber));

    public Task<Guid> OpenAsync(Guid incidentId) => sender.Send(new OpenCaseCommand(incidentId));
}

public static class UiErrors
{
    /// <summary>A message fit for the page: validation failures as plain sentences, otherwise the exception's message.</summary>
    public static string Describe(Exception ex) => ex switch
    {
        ValidationException v when v.Errors.Any() => string.Join(" ", v.Errors.Select(e => e.ErrorMessage).Distinct()),
        _ => ex.Message,
    };
}
