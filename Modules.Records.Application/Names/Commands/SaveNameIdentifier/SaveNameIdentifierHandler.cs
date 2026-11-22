using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Commands.SaveNameIdentifier;

public sealed class SaveNameIdentifierHandler : IRequestHandler<SaveNameIdentifierCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;

    public SaveNameIdentifierHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext)
    {
        _dbContext           = dbContext;
        _tenantProvider      = tenantProvider;
        _modificationContext = modificationContext;
    }

    public async Task<Guid> Handle(SaveNameIdentifierCommand request, CancellationToken cancellationToken)
    {
        var name = await NameProfileRules.LoadAsync(_dbContext, _tenantProvider, request.NameId, NameProfileItemKinds.Identifier, cancellationToken);
        var existing = name.Identifiers.FirstOrDefault(i => i.Id == request.ItemId);
        await NameProfileRules.EnsurePicklistItemAsync(_dbContext, _tenantProvider, PicklistTypes.NameIdentifierType,
            request.IdentifierTypeId, existing?.IdentifierTypeId, "identifier type", cancellationToken);
        await NameProfileRules.EnsureNotSocialSecurityTypeAsync(_dbContext, request.IdentifierTypeId, cancellationToken);
        var source = await NameProfileRules.ResolveSourceAsync(_dbContext, request.SourceOwnerType, request.SourceOwnerId, cancellationToken);

        Guid id;
        if (request.ItemId is { } itemId)
        {
            name.UpdateIdentifier(itemId, request.IdentifierTypeId, request.Value, request.IssuingAuthority, source, _modificationContext);
            id = itemId;
        }
        else
        {
            id = name.AddIdentifier(request.IdentifierTypeId, request.Value, request.IssuingAuthority, source, _modificationContext).Id;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        return id;
    }
}
