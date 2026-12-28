using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Common;
using Modules.Records.Domain.ValueObjects;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.CreateIncident;

[CreatesRecord]
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change)]
/// <param name="ReportedOn">
/// When the incident was reported (post-MVP item 2), a UTC instant; null for the minute the report is started. The report
/// keeps the agency's zone, as it does for every time entered on it.
/// </param>
/// <param name="FromCallId">
/// The call for service the report is started from (roadmap 1G.0, D12), one the user may see: the report is linked to it, its
/// call number fills a <c>CFSNum</c> left blank, and when dispatch received it is when the report was made, unless
/// <paramref name="ReportedOn"/> says. Nothing else of the call goes into the report: never its remarks or its caller (D11).
/// </param>
/// <param name="LocationId">The report's place in the location index, chosen by the user; it takes their permission to read locations.</param>
/// <param name="EntryTypeId">
/// The type the report begins from (roadmap 4.13, entry by type, E5): one of the agency's that is on. The report keeps it and
/// its pattern as an aid to entry while it is a draft; nothing else of the report follows from it.
/// </param>
public sealed record CreateIncidentCommand(
    IncidentDetails Details, DateTime? ReportedOn = null, Guid? FromCallId = null, Guid? LocationId = null, Guid? EntryTypeId = null)
    : IRequest<long>, IRateLimitedCommand, IAuditSubjectSource
{
    /// <summary>
    /// The suggestion the user is accepting (roadmap 1G.0, D15), of a report of <see cref="FromCallId"/>: accepted, and the report's
    /// source kept, in the save that makes the report. Set by <c>AcceptSuggestionHandler</c> alone.
    /// </summary>
    internal Guid? AcceptsSuggestionId { get; init; }

    /// <summary>
    /// The key and digest of the one request that saves a whole new report (roadmap 4.13, entry by type, E22), kept on the
    /// report in the save that makes it, so the request sent twice saves once. Set by <c>StartReportHandler</c> alone: not a
    /// field of the HTTP create.
    /// </summary>
    internal (Guid Key, string Digest)? StartedBy { get; init; }

    /// <summary>The incident is new, so a refused one names the call it was to be started from, as sent, or nothing.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => AuditSubjects.ByIds((AuditSubjects.CallForService, FromCallId));
}
