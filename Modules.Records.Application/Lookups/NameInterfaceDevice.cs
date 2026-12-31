using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Lookups;

/// <summary>
/// Records the name the state gave this system on its switch (roadmap 1G.1, D8), or takes it off with null. A change of the connection, so it is kept with
/// <c>interface.configure</c> as the rest of it is. Returns the new version.
/// </summary>
[RequiresPermission(Permissions.InterfaceConfigure)]
[Audited(AuditKind.Admin)]
public sealed record NameInterfaceDeviceCommand(Guid ConnectionId, [property: AuditRedact(AuditMask.FreeText)] string? DeviceName, long ExpectedVersion) : IRequest<long>;

public sealed class NameInterfaceDeviceHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider clock) : IRequestHandler<NameInterfaceDeviceCommand, long>
{
    public async Task<long> Handle(NameInterfaceDeviceCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAtVersionAsync(db, agencyId, request.ConnectionId, request.ExpectedVersion, cancellationToken);
        connection.NameDevice(request.DeviceName, tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
        return connection.Version;
    }
}
