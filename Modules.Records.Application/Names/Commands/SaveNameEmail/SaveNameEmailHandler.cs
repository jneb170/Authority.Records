using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Commands.SaveNameEmail;

public sealed class SaveNameEmailHandler : IRequestHandler<SaveNameEmailCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;

    public SaveNameEmailHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext)
    {
        _dbContext           = dbContext;
        _tenantProvider      = tenantProvider;
        _modificationContext = modificationContext;
    }

    public async Task<Guid> Handle(SaveNameEmailCommand request, CancellationToken cancellationToken)
    {
        var name = await NameProfileRules.LoadAsync(_dbContext, _tenantProvider, request.NameId, NameProfileItemKinds.Email, cancellationToken);
        request = request with { ItemId = await NameProfileRules.OpenItemAsync(_dbContext, name, NameProfileItemKinds.Email, request.ItemId, cancellationToken) };
        var source = await NameProfileRules.ResolveSourceAsync(_dbContext, request.SourceOwnerType, request.SourceOwnerId, cancellationToken);

        Guid id;
        if (request.ItemId is { } itemId)
        {
            name.UpdateEmail(itemId, request.Address, source, _modificationContext);
            id = itemId;
        }
        else
        {
            id = name.AddEmail(request.Address, source, _modificationContext).Id;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        return id;
    }
}
