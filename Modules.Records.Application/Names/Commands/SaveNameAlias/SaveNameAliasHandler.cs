using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Commands.SaveNameAlias;

public sealed class SaveNameAliasHandler : IRequestHandler<SaveNameAliasCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly IAgencyWallClock _clock;

    public SaveNameAliasHandler(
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

    public async Task<Guid> Handle(SaveNameAliasCommand request, CancellationToken cancellationToken)
    {
        var name = await NameProfileRules.LoadAsync(_dbContext, _tenantProvider, request.NameId, NameProfileItemKinds.Alias, cancellationToken);
        request = request with { ItemId = await NameProfileRules.OpenItemAsync(_dbContext, name, NameProfileItemKinds.Alias, request.ItemId, cancellationToken) };
        var existing = name.Aliases.FirstOrDefault(a => a.Id == request.ItemId);
        await NameProfileRules.EnsurePicklistItemAsync(_dbContext, _tenantProvider, PicklistTypes.AliasType,
            request.AliasTypeId, existing?.AliasTypeId, "alias type", cancellationToken);
        var source = await NameProfileRules.ResolveSourceAsync(_dbContext, request.SourceOwnerType, request.SourceOwnerId, cancellationToken);

        Guid id;
        if (request.ItemId is { } itemId)
        {
            // No dates sent keeps the stored ones (roadmap 1.13, D6): the classic profile panel never sends them.
            name.UpdateAlias(itemId, request.AliasTypeId, request.LastOrBusinessName, request.FirstName, request.MiddleName, source,
                _clock.Calendar, _modificationContext, request.Dates is { } dates ? (dates.FromDate, dates.ToDate) : null);
            id = itemId;
        }
        else
        {
            id = name.AddAlias(request.AliasTypeId, request.LastOrBusinessName, request.FirstName, request.MiddleName, source,
                _clock.Calendar, _modificationContext, request.Dates is { } sent ? (sent.FromDate, sent.ToDate) : null).Id;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        return id;
    }
}
