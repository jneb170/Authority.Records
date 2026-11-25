using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.RefreshReportPerson;

/// <summary>
/// Replaces a report's copy of a person with the name record as it is now, for when the record
/// was corrected while the report was being written. Refused on a closed, archived or voided
/// incident, which keep what they said.
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
public sealed record RefreshReportPersonCommand(Guid InvolvementId) : IRequest;
