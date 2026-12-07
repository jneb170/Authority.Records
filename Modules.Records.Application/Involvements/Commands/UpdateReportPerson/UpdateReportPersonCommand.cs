using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.UpdateReportPerson;

/// <summary>
/// Saves a person's row on a report in one go: the role, whether a statement was taken, an
/// estimated age (for someone whose date of birth is not known) and the description and clothing
/// as seen at the time. A role change unlinks the involvement and links the person again in the
/// new role with the next number, taking the rest along; the new details are applied to that
/// involvement in the same save, so either everything is saved or nothing is. Returns the id of
/// the involvement that now holds the person. Like the other report links, it does not need the
/// report's lock. <paramref name="ExpectedIncidentVersion"/> is the incident's version the row was read with
/// (<c>ReportPersonDto.IncidentVersion</c>): a save over a newer one is refused as stale, as after a victim's pseudonym is
/// withdrawn (roadmap 1.27 follow-up, <c>IncidentEntryVersions</c>); null is not checked.
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Involvement, SubjectKey = nameof(InvolvementId))]
public sealed record UpdateReportPersonCommand(
    Guid InvolvementId,
    Guid RoleId,
    bool? StatementTaken,
    int? EstimatedAgeLow,
    int? EstimatedAgeHigh,
    string? DescriptionAtTime,
    Guid? ExpectedIncidentVersion = null) : IRequest<Guid>, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Involvement(InvolvementId)];

    /// <summary>The description is free text about a person; keep it out of logs.</summary>
    public override string ToString() =>
        $"{nameof(UpdateReportPersonCommand)} {{ InvolvementId = {InvolvementId}, RoleId = {RoleId}, StatementTaken = {StatementTaken}, EstimatedAgeLow = {EstimatedAgeLow}, EstimatedAgeHigh = {EstimatedAgeHigh} }}";
}
