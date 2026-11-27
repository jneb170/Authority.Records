using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Commands.SaveNameAddress;

public sealed class SaveNameAddressHandler : IRequestHandler<SaveNameAddressCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;

    public SaveNameAddressHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext)
    {
        _dbContext           = dbContext;
        _tenantProvider      = tenantProvider;
        _modificationContext = modificationContext;
    }

    public async Task<Guid> Handle(SaveNameAddressCommand request, CancellationToken cancellationToken)
    {
        var name = await NameProfileRules.LoadAsync(_dbContext, _tenantProvider, request.NameId, NameProfileItemKinds.Address, cancellationToken);
        var existing = name.Addresses.FirstOrDefault(i => i.Id == request.ItemId);
        NameProfileRules.EnsureItemOnName(request.ItemId, existing, NameProfileItemKinds.Address);
        // A location the name already has at an address is kept without location.read (1.25 PR 12a).
        await NameProfileRules.EnsureLocationExistsAsync(_dbContext, _tenantProvider, request.LocationId, cancellationToken,
            held: name.Addresses.Where(a => !a.IsRemoved).Select(a => a.LocationId).ToHashSet());
        await NameProfileRules.EnsurePicklistItemAsync(_dbContext, _tenantProvider, PicklistTypes.NameAddressType,
            request.AddressTypeId, existing?.AddressTypeId, "address type", cancellationToken);
        var source = await NameProfileRules.ResolveSourceAsync(_dbContext, request.SourceOwnerType, request.SourceOwnerId, cancellationToken);

        Guid id;
        if (request.ItemId is { } itemId)
        {
            name.UpdateAddress(itemId, request.LocationId, request.AddressTypeId, request.FromDate, request.ToDate, source, _modificationContext);
            id = itemId;
        }
        else
        {
            id = name.AddAddress(request.LocationId, request.AddressTypeId, request.FromDate, request.ToDate, source, _modificationContext).Id;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        return id;
    }
}
