using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.UI.Services;

/// <summary>
/// Recording by hand what the state answered about a NIBRS report (roadmap 1.2, section 5): that it accepted the report
/// as shown, or deleted it. The pages of the report's source record (the incident's NIBRS section, and from PR 8 the
/// arrest's and citation's) send these; the rules are the commands'.
/// </summary>
public interface INibrsReportService
{
    /// <param name="expectedFingerprint">The report's current fingerprint as the page showed it: a report changed since is refused.</param>
    /// <param name="reference">The state's confirmation number, optional.</param>
    Task RecordAcceptanceAsync(NibrsReportSourceKind sourceKind, Guid sourceId, string expectedFingerprint, DateOnly acceptedOn, string? reference);

    Task RecordDeletionAsync(NibrsReportSourceKind sourceKind, Guid sourceId, DateOnly deletedOn);
}
