using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Names.Commands.RemoveNameProfileItem;

public sealed class RemoveNameProfileItemHandler : IRequestHandler<RemoveNameProfileItemCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;

    public RemoveNameProfileItemHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext)
    {
        _dbContext           = dbContext;
        _tenantProvider      = tenantProvider;
        _modificationContext = modificationContext;
    }

    public async Task Handle(RemoveNameProfileItemCommand request, CancellationToken cancellationToken)
    {
        var name = await NameProfileRules.LoadAsync(_dbContext, _tenantProvider, request.NameId, request.Kind, cancellationToken);
        var itemId = await NameProfileRules.OpenItemAsync(_dbContext, name, request.Kind, request.ItemId, cancellationToken);
        name.RemoveProfileItem(request.Kind, itemId ?? Guid.Empty, _modificationContext);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
