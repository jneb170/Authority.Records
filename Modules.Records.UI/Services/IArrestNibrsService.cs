using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.UI.Services;

/// <summary>
/// An arrest's or citation's NIBRS arrestee data (roadmap 1.2 PR 8): thin wrappers over MediatR, chosen by the record's
/// kind, so one section serves both pages.
/// </summary>
public interface IArrestNibrsService
{
    Task<NibrsArrestReportDto> GetAsync(NibrsArrestSourceKind kind, Guid recordId);

    /// <summary>DE 43 (arrests only; a citation's is always S) and DE 45 to DE 52. Blank fields take the record's suggestions.</summary>
    Task UpdateAsync(NibrsArrestSourceKind kind, Guid recordId, NibrsArresteeDetails details);

    /// <summary>Whether the record is reported as a linked incident's arrestee.</summary>
    Task SetLinkReportingAsync(NibrsArrestSourceKind kind, Guid recordId, Guid incidentId, bool reportAsArrestee);
}
