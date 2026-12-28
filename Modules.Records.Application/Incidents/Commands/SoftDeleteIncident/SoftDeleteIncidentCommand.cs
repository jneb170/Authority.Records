using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;

[RequiresPermission(Permissions.IncidentDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record SoftDeleteIncidentCommand(Guid IncidentId) : IRequest, ITargetsRecords
{
    /// <summary>
    /// The suggestion whose accept made this draft, when deleting it undoes that (roadmap 1G.0, D16): marked undone in the same
    /// save. Set by <c>UndoSuggestionHandler</c> alone.
    /// </summary>
    internal Guid? UndoesSuggestionId { get; init; }

    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}
