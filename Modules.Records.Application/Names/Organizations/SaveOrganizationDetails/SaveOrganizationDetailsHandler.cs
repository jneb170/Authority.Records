using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Organizations.SaveOrganizationDetails;

public sealed class SaveOrganizationDetailsHandler : IRequestHandler<SaveOrganizationDetailsCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly IAgencyWallClock _agencyClock;

    public SaveOrganizationDetailsHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        IAgencyWallClock agencyClock)
    {
        _dbContext           = dbContext;
        _tenantProvider      = tenantProvider;
        _modificationContext = modificationContext;
        _agencyClock         = agencyClock;
    }

    public async Task Handle(SaveOrganizationDetailsCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        // Its contacts are read so a type that allows fewer roles is refused while it holds another (roadmap 1.13, D12).
        var name = await _dbContext.Names
            .Include(n => n.OrganizationContacts)
            .FirstOrDefaultAsync(n => n.Id == request.NameId && n.JurisdictionId == jurisdictionId, cancellationToken)
            ?? throw new InvalidOperationException("Name record not found.");

        var held = name.OrganizationTypeCode;
        var changed = name.SetOrganizationDetails(
            request.OrganizationType, request.ClosedOn, DateOnly.FromDateTime(_agencyClock.Now), _modificationContext);

        // After the lock and the domain rules, as the details save: a save over a newer version is refused.
        name.EnsureVersion(request.ExpectedVersion, "name");

        // D18: on a save, only a required type it would clear is refused; a type that was never recorded is left to the
        // review list (D20), never forced by an unrelated save.
        if (request.CheckOrganizationFields && held is not null && name.OrganizationTypeCode is null)
        {
            var settings = await AgencySettings.ReadAsync(_dbContext, _tenantProvider.GetAgencyId(), cancellationToken);
            if (OrganizationRequiredFields.FromSetting(settings.Effective(ConfigurationKeys.OrganizationRequiredFields))
                .Contains(OrganizationRequiredFields.Type))
                throw new ValidationException([new ValidationFailure(
                    nameof(SaveOrganizationDetailsCommand.OrganizationType),
                    "This agency requires an organization's type: choose one rather than clearing it.")]);
        }

        if (changed)
            await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
