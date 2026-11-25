using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Configurations.Queries.GetNameIndexSettings;

/// <summary>The current jurisdiction's name index settings.</summary>
[RequiresPermission(Permissions.AdminNameIndex)]
public sealed record GetNameIndexSettingsQuery : IRequest<NameIndexSettingsDto>;

/// <param name="AutoLinkOnDefinitiveIdentifier">Whether new names are linked automatically on an exact FBI number match.</param>
public sealed record NameIndexSettingsDto(bool AutoLinkOnDefinitiveIdentifier);
