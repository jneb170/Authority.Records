using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Commands.SaveNameAdditionalDateOfBirth;

public sealed class SaveNameAdditionalDateOfBirthHandler : IRequestHandler<SaveNameAdditionalDateOfBirthCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly IAgencyWallClock _clock;

    public SaveNameAdditionalDateOfBirthHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        IAgencyWallClock clock)
    {
        _clock = clock;
        _dbContext           = dbContext;
        _tenantProvider      = tenantProvider;
        _modificationContext = modificationContext;
    }

    public async Task<Guid> Handle(SaveNameAdditionalDateOfBirthCommand request, CancellationToken cancellationToken)
    {
        var name = await NameProfileRules.LoadAsync(_dbContext, _tenantProvider, request.NameId, NameProfileItemKinds.AdditionalDateOfBirth, cancellationToken);
        request = request with { ItemId = await NameProfileRules.OpenItemAsync(_dbContext, name, NameProfileItemKinds.AdditionalDateOfBirth, request.ItemId, cancellationToken) };
        var source = await NameProfileRules.ResolveSourceAsync(_dbContext, request.SourceOwnerType, request.SourceOwnerId, cancellationToken);

        Guid id;
        if (request.ItemId is { } itemId)
        {
            name.UpdateAdditionalDateOfBirth(itemId, request.DateOfBirth, source, _clock.Calendar, _modificationContext);
            id = itemId;
        }
        else
        {
            id = name.AddAdditionalDateOfBirth(request.DateOfBirth, source, _clock.Calendar, _modificationContext).Id;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        return id;
    }
}
