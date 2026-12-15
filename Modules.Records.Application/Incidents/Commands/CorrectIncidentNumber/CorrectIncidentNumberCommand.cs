using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Incidents.Commands.CorrectIncidentNumber;

/// <summary>
/// Corrects the incident's number, with a reason (the owner's rulings of 14 December 2026, "Correct incident number" in
/// <c>Documents/rulings/web-incidents.md</c>). The number is read only on every edit after the report is created, so this
/// is the one way to change it: a separate permission (<see cref="Permissions.IncidentCorrectNumber"/>, the records unit's
/// and Admin's by default), the reason kept on the record, and the audit trail's entry naming the number before and after.
/// </summary>
/// <param name="IncidentNumber">The corrected number: trimmed and put in capitals, and one NIBRS can report.</param>
[RequiresPermission(Permissions.IncidentCorrectNumber)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record CorrectIncidentNumberCommand(Guid IncidentId, string IncidentNumber, string Reason) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}
