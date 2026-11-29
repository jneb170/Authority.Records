using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Picklists.Commands.ConvertLegacyDescriptorCodes;

/// <summary>
/// The name rows are changed with set-based updates: this is a code conversion, not an edit of
/// the record, so it takes no lock and adds no history. Deleted names are converted too.
/// </summary>
public sealed class ConvertLegacyDescriptorCodesHandler : IRequestHandler<ConvertLegacyDescriptorCodesCommand, int>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ISender _sender;

    public ConvertLegacyDescriptorCodesHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ISender sender)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
        _sender         = sender;
    }

    public async Task<int> Handle(ConvertLegacyDescriptorCodesCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var types = LegacyDescriptorCodes.All.Select(c => c.PicklistType).Distinct().ToList();

        var legacy = (await ItemsAsync(types, cancellationToken))
            .Where(i => !i.IsSystemDefault)
            .Select(i => (Item: i, Code: LegacyDescriptorCodes.All.FirstOrDefault(c =>
                c.PicklistType == i.PicklistType && c.Value == i.Value && c.Label == i.Label)))
            .Where(x => x.Code is not null)
            .ToList();
        if (legacy.Count == 0)
            return 0;

        // The NCIC items that replace the retired ones. A code NCIC shares with the legacy list
        // (U, for example) was not seeded again, so the item already there is the replacement.
        // Codes are unique within an agency's picklist type.
        var withEthnicity = types.Append(PicklistTypes.Ethnicity).ToList();
        foreach (var type in withEthnicity)
            await _sender.Send(new SeedDefaultPicklistItemsCommand(type), cancellationToken);
        var ncic = (await ItemsAsync(withEthnicity, cancellationToken))
            .Where(i => i.IsActive)
            .ToDictionary(i => (i.PicklistType, i.Value), i => i.Id);

        var changedNames = new HashSet<Guid>();
        foreach (var (item, code) in legacy)
        {
            if (code!.ReplacedBy is null)
            {
                var label = PicklistDefaults.For(code.PicklistType).FirstOrDefault(d => d.Value == code.Value).Label;
                if (label is not null)
                    item.UpdateLabel(label);
                continue;
            }

            if (!ncic.TryGetValue((code.PicklistType, code.ReplacedBy), out var replacement))
                continue;

            var oldId = item.Id;
            var names = _dbContext.Names.IgnoreQueryFilters().Where(n => n.JurisdictionId == jurisdictionId);
            var readModels = _dbContext.NameReadModels.IgnoreQueryFilters().Where(n => n.JurisdictionId == jurisdictionId);
            var history = names.SelectMany(n => n.DescriptorHistory);

            // A bulk update bypasses SaveChanges: the converted names get a new content version here (1.25 PR 5), so a
            // screen holding one from before cannot save the legacy code back over the conversion. Their read-model
            // rows take the same version with the same change, since no projection runs for a bulk update.
            var version = Guid.NewGuid();
            switch (code.PicklistType)
            {
                case PicklistTypes.Race:
                    changedNames.UnionWith(await names.Where(n => n.RaceId == oldId).Select(n => n.Id).ToListAsync(cancellationToken));
                    if (code.Value == LegacyDescriptorCodes.HispanicRace &&
                        ncic.TryGetValue((PicklistTypes.Ethnicity, LegacyDescriptorCodes.HispanicEthnicity), out var hispanic))
                    {
                        await names.Where(n => n.RaceId == oldId && n.EthnicityId == null)
                            .ExecuteUpdateAsync(s => s.SetProperty(n => n.EthnicityId, hispanic).SetProperty(n => n.ContentVersion, version), cancellationToken);
                        await readModels.Where(n => n.RaceId == oldId && n.EthnicityId == null)
                            .ExecuteUpdateAsync(s => s.SetProperty(n => n.EthnicityId, hispanic).SetProperty(n => n.ContentVersion, version), cancellationToken);
                    }
                    await names.Where(n => n.RaceId == oldId)
                        .ExecuteUpdateAsync(s => s.SetProperty(n => n.RaceId, replacement).SetProperty(n => n.ContentVersion, version), cancellationToken);
                    await readModels.Where(n => n.RaceId == oldId)
                        .ExecuteUpdateAsync(s => s.SetProperty(n => n.RaceId, replacement).SetProperty(n => n.ContentVersion, version), cancellationToken);
                    break;

                case PicklistTypes.HairColor:
                    changedNames.UnionWith(await names.Where(n => n.HairColorId == oldId).Select(n => n.Id).ToListAsync(cancellationToken));
                    await names.Where(n => n.HairColorId == oldId)
                        .ExecuteUpdateAsync(s => s.SetProperty(n => n.HairColorId, replacement).SetProperty(n => n.ContentVersion, version), cancellationToken);
                    await readModels.Where(n => n.HairColorId == oldId)
                        .ExecuteUpdateAsync(s => s.SetProperty(n => n.HairColorId, replacement).SetProperty(n => n.ContentVersion, version), cancellationToken);
                    await history.Where(e => e.HairColorId == oldId)
                        .ExecuteUpdateAsync(s => s.SetProperty(e => e.HairColorId, replacement), cancellationToken);
                    break;

                case PicklistTypes.EyeColor:
                    changedNames.UnionWith(await names.Where(n => n.EyeColorId == oldId).Select(n => n.Id).ToListAsync(cancellationToken));
                    await names.Where(n => n.EyeColorId == oldId)
                        .ExecuteUpdateAsync(s => s.SetProperty(n => n.EyeColorId, replacement).SetProperty(n => n.ContentVersion, version), cancellationToken);
                    await readModels.Where(n => n.EyeColorId == oldId)
                        .ExecuteUpdateAsync(s => s.SetProperty(n => n.EyeColorId, replacement).SetProperty(n => n.ContentVersion, version), cancellationToken);
                    await history.Where(e => e.EyeColorId == oldId)
                        .ExecuteUpdateAsync(s => s.SetProperty(e => e.EyeColorId, replacement), cancellationToken);
                    break;
            }

            if (item.IsActive)
                item.Deactivate();
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        return changedNames.Count;
    }

    private Task<List<PicklistItem>> ItemsAsync(List<string> types, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        return _dbContext.PicklistItems
            .Where(p => p.JurisdictionId == jurisdictionId && p.AgencyId == agencyId && types.Contains(p.PicklistType))
            .ToListAsync(cancellationToken);
    }
}
