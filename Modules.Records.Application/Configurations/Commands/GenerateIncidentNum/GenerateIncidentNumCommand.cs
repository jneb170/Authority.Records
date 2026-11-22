using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Configurations.Commands.GenerateIncidentNum;

/// <summary>
/// Atomically reserves the next IncidentNum for the current agency using the configured IncidentFormat.
/// The sequence slot is permanently consumed even if the incident is not saved (gaps are acceptable).
/// </summary>
[RequiresRole(RoleGroups.RecordWriters)]
public sealed record GenerateIncidentNumCommand : IRequest<string>;
