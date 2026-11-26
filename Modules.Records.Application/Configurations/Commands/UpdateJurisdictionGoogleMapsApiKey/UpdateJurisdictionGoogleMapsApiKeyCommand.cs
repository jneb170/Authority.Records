using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Configurations.Commands.UpdateJurisdictionGoogleMapsApiKey;

/// <summary>Saves the Google Maps API key for the current jurisdiction. Null or empty clears the key.</summary>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record UpdateJurisdictionGoogleMapsApiKeyCommand([property: AuditRedact(AuditMask.Omit)] string? ApiKey) : IRequest;
