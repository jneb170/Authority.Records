using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.UpdateReportPerson;

/// <summary>
/// Records what a report says about a person on it: whether a statement was taken, an
/// estimated age (for someone whose date of birth is not known) and the description and
/// clothing as seen at the time. Like the other report links, it does not need the report's lock.
/// </summary>
[RequiresRole(RoleGroups.RecordWriters)]
public sealed record UpdateReportPersonCommand(
    Guid InvolvementId,
    bool? StatementTaken,
    int? EstimatedAgeLow,
    int? EstimatedAgeHigh,
    string? DescriptionAtTime) : IRequest
{
    /// <summary>The description is free text about a person; keep it out of logs.</summary>
    public override string ToString() =>
        $"{nameof(UpdateReportPersonCommand)} {{ InvolvementId = {InvolvementId}, StatementTaken = {StatementTaken}, EstimatedAgeLow = {EstimatedAgeLow}, EstimatedAgeHigh = {EstimatedAgeHigh} }}";
}
