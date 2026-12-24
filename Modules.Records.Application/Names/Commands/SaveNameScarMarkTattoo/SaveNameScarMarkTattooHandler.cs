using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Commands.SaveNameScarMarkTattoo;

public sealed class SaveNameScarMarkTattooHandler : IRequestHandler<SaveNameScarMarkTattooCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;

    public SaveNameScarMarkTattooHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext)
    {
        _dbContext           = dbContext;
        _tenantProvider      = tenantProvider;
        _modificationContext = modificationContext;
    }

    public async Task<Guid> Handle(SaveNameScarMarkTattooCommand request, CancellationToken cancellationToken)
    {
        var name = await NameProfileRules.LoadAsync(_dbContext, _tenantProvider, request.NameId, NameProfileItemKinds.ScarMarkTattoo, cancellationToken);
        request = request with { ItemId = await NameProfileRules.OpenItemAsync(_dbContext, name, NameProfileItemKinds.ScarMarkTattoo, request.ItemId, cancellationToken) };
        var existing = name.ScarsMarksTattoos.FirstOrDefault(i => i.Id == request.ItemId);
        await NameProfileRules.EnsurePicklistItemAsync(_dbContext, _tenantProvider, PicklistTypes.ScarMarkTattooType,
            request.TypeId, existing?.TypeId, "scar, mark or tattoo type", cancellationToken);
        await NameProfileRules.EnsurePicklistItemAsync(_dbContext, _tenantProvider, PicklistTypes.ScarMarkTattooLocation,
            request.BodyLocationId, existing?.BodyLocationId, "body location", cancellationToken);
        var source = await NameProfileRules.ResolveSourceAsync(_dbContext, request.SourceOwnerType, request.SourceOwnerId, cancellationToken);

        Guid id;
        if (request.ItemId is { } itemId)
        {
            name.UpdateScarMarkTattoo(itemId, request.TypeId, request.BodyLocationId, request.Description, source, _modificationContext);
            id = itemId;
        }
        else
        {
            id = name.AddScarMarkTattoo(request.TypeId, request.BodyLocationId, request.Description, source, _modificationContext).Id;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        return id;
    }
}
