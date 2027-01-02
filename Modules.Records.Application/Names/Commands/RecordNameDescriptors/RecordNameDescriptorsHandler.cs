using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.History;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Commands.RecordNameDescriptors;

public sealed class RecordNameDescriptorsHandler : IRequestHandler<RecordNameDescriptorsCommand, Guid?>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly IAgencyWallClock _agencyClock;

    public RecordNameDescriptorsHandler(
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

    public async Task<Guid?> Handle(RecordNameDescriptorsCommand request, CancellationToken cancellationToken)
    {
        var name = await NameProfileRules.LoadAsync(_dbContext, _tenantProvider, request.NameId, kind: null, cancellationToken);

        await NameProfileRules.EnsurePicklistItemAsync(_dbContext, _tenantProvider, PicklistTypes.HairColor,
            request.HairColorId, name.HairColorId, "hair color", cancellationToken);
        await NameProfileRules.EnsurePicklistItemAsync(_dbContext, _tenantProvider, PicklistTypes.EyeColor,
            request.EyeColorId, name.EyeColorId, "eye color", cancellationToken);
        await NameProfileRules.EnsurePicklistItemAsync(_dbContext, _tenantProvider, PicklistTypes.SkinTone,
            request.SkinToneId, name.SkinToneId, "skin tone", cancellationToken);
        var source = await NameProfileRules.ResolveSourceAsync(_dbContext, request.SourceOwnerType, request.SourceOwnerId, cancellationToken);
        await _dbContext.CopyOldDescriptionsAsync(name.JurisdictionId, [name.Id], cancellationToken);

        var given = name.RecordDescriptors(
            request.EffectiveDate,
            new NameDescriptors(request.HeightInches, request.WeightLbs, request.HairColorId, request.EyeColorId, request.SkinToneId),
            source,
            await NameDescriptorFacts.ReadPastAsync(_dbContext, name, source, cancellationToken),
            _agencyClock.Calendar,
            _modificationContext);

        await _dbContext.SaveChangesAsync(cancellationToken);
        return given.Count == 0 ? null : given[0].FactId;
    }
}
