using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Services;

/// <summary>
/// What the Texas citation PDF (<c>CitationTexasPrintModelBuilder</c>) reads, over MediatR. The classic citation page that
/// used the rest went in classic retirement B6b; the React citation sends its requests through <c>/api/v1</c>.
/// </summary>
public interface ICitationService
{
    Task<CitationDto?> GetByRecordNumberAsync(long recordNumber);

    /// <summary>What keeps the citation from being issued (empty when it can be); null when not found.</summary>
    Task<IReadOnlyList<CitationIssueProblem>?> GetIssueProblemsAsync(Guid id);
    /// <summary>The statute and section the citation's linked charges give, printed when its own section is blank; null when none.</summary>
    Task<CitationChargeStatuteDto?> GetChargeStatuteAsync(Guid id);
    /// <summary>The legal notices the active agency's printed citation carries (none outside Texas).</summary>
    Task<Modules.Records.Application.Citations.Queries.GetCitationPrintNotices.CitationPrintNoticesDto> GetPrintNoticesAsync();
}
