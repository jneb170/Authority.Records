using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Commands.UpdateNameAutoLinking;

public sealed class UpdateNameAutoLinkingHandler : IRequestHandler<UpdateNameAutoLinkingCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public UpdateNameAutoLinkingHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task Handle(UpdateNameAutoLinkingCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();

        var config = await _dbContext.JurisdictionConfigurations
            .FirstOrDefaultAsync(c => c.JurisdictionId == jurisdictionId, cancellationToken);

        if (config is null)
        {
            // No row yet means the default, off: switching off changes nothing to record.
            if (!request.Enabled)
                return;

            config = new JurisdictionConfiguration(jurisdictionId, false, false);
            _dbContext.JurisdictionConfigurations.Add(config);
        }
        else if (config.AutoLinkNamesOnDefinitiveIdentifier == request.Enabled)
        {
            return;
        }

        config.SetNameAutoLinking(request.Enabled);

        // A policy change that affects every agency's name entry, so it goes in the audit log.
        var userId = _tenantProvider.GetUserId();
        _dbContext.AuditLogReadModels.Add(AuditLogReadModel.Create(
            id: Guid.NewGuid(),
            eventId: Guid.NewGuid(),
            eventType: "NameAutoLinkingChanged",
            severity: "Warning",
            occurredOnUtc: DateTime.UtcNow,
            jurisdictionId: jurisdictionId,
            aggregateId: config.Id,
            aggregateVersion: 0,
            recordType: "Configuration",
            actionType: "Updated",
            userId: userId == Guid.Empty ? null : userId,
            message: request.Enabled
                ? "Automatic linking of names switched on: a new person with an FBI number matching one existing person is linked to that person."
                : "Automatic linking of names switched off: every new name entry creates a record, and a person decides each link.",
            payload: JsonSerializer.Serialize(new { AutoLinkNamesOnDefinitiveIdentifier = request.Enabled }),
            agencyId: _tenantProvider.GetAgencyId()));

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
