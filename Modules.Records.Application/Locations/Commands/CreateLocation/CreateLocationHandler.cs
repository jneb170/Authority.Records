using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Application.Locations.Commands.CreateLocation;

public sealed class CreateLocationHandler : IRequestHandler<CreateLocationCommand, long>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public CreateLocationHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser    = currentUser;
    }

    public async Task<long> Handle(CreateLocationCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var content = await LocationContents.OfAsync(_dbContext, jurisdictionId, request, cancellationToken);
        if (request.Kind is not null)
            await LocationContents.EnsureRequiredFieldsAsync(
                _dbContext, _tenantProvider.GetAgencyId(), content, coordinatesOnly: false, cancellationToken);

        var location = new LocationFactory().Create(jurisdictionId, content);
        location.ConfirmDifferentFrom(await LocationDuplicateCheck.EnsureConfirmedAsync(
            _dbContext, _currentUser, jurisdictionId, _tenantProvider.GetAgencyId(), request, content, locationId: null, cancellationToken));
        await LocationMatchKeyBuilder.SetAsync(_dbContext, location, cancellationToken);

        _dbContext.Locations.Add(location);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return location.RecordNumber;
    }
}
