using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Configurations.Commands.UpdateJurisdictionGoogleMapsApiKey;

/// <summary>
/// Saves the Google Maps API key for the current jurisdiction. Null or empty clears the key. Every agency's maps use it, so it
/// is the region's to change, not one agency's (roadmap 3.11, D15).
/// </summary>
[RequiresPermission(Permissions.JurisdictionSettings)]
[Audited(AuditKind.Admin)]
public sealed record UpdateJurisdictionGoogleMapsApiKeyCommand([property: AuditRedact(AuditMask.Omit)] string? ApiKey) : IRequest;
