using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Commands.SaveNameAddress;

public sealed class SaveNameAddressHandler : IRequestHandler<SaveNameAddressCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly IAgencyWallClock _agencyClock;

    public SaveNameAddressHandler(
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

    public async Task<Guid> Handle(SaveNameAddressCommand request, CancellationToken cancellationToken)
    {
        var name = await NameProfileRules.LoadAsync(_dbContext, _tenantProvider, request.NameId, NameProfileItemKinds.Address, cancellationToken);
        request = request with { ItemId = await NameProfileRules.OpenItemAsync(_dbContext, name, NameProfileItemKinds.Address, request.ItemId, cancellationToken) };
        var existing = name.Addresses.FirstOrDefault(i => i.Id == request.ItemId);
        NameProfileRules.EnsureItemOnName(request.ItemId, existing, NameProfileItemKinds.Address);
        // A location the name already has at an address is kept without location.read (1.25 PR 12a).
        await NameProfileRules.EnsureLocationExistsAsync(_dbContext, _tenantProvider, request.LocationId, cancellationToken,
            held: name.Addresses.Where(a => !a.IsRemoved).Select(a => a.LocationId).ToHashSet());
        await NameProfileRules.EnsurePicklistItemAsync(_dbContext, _tenantProvider, PicklistTypes.NameAddressType,
            request.AddressTypeId, existing?.AddressTypeId, "address type", cancellationToken);
        var source = await NameProfileRules.ResolveSourceAsync(_dbContext, request.SourceOwnerType, request.SourceOwnerId, cancellationToken);

        // An organization's premises rows not ended, before the change (roadmap 1.13, D7, D9).
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var today = DateOnly.FromDateTime(_agencyClock.Now);
        var premisesTypeIds = OrganizationMatchInputs.IsOrganization(name.NameType)
            ? await NameMatchKeyLoader.PremisesTypeIdsAsync(_dbContext, jurisdictionId, cancellationToken)
            : [];
        var premisesBefore = OrganizationMatchInputs.CurrentPremisesRowsOf(name, premisesTypeIds, today);

        Guid id;
        if (request.ItemId is { } itemId)
        {
            name.UpdateAddress(itemId, request.LocationId, request.AddressTypeId, request.FromDate, request.ToDate, source, _agencyClock.Calendar, _modificationContext);
            id = itemId;
        }
        else
        {
            id = name.AddAddress(request.LocationId, request.AddressTypeId, request.FromDate, request.ToDate, source, _agencyClock.Calendar, _modificationContext).Id;
        }

        var premisesAfter = OrganizationMatchInputs.CurrentPremisesRowsOf(name, premisesTypeIds, today);
        if (!premisesBefore.ToHashSet().SetEquals(premisesAfter))
            await CheckForDuplicatesAsync(request, name, jurisdictionId, today, premisesBefore, premisesAfter, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
        return id;
    }

    /// <summary>
    /// An organization's premises are matched on (D9): a premises row this change adds, moves or brings back makes the same
    /// name or company-wide number at those premises a strong match, checked as on create (issue #128) before anything is
    /// saved, so giving the premises after the create meets the same check. Only matches the change makes are raised.
    /// </summary>
    private async Task CheckForDuplicatesAsync(
        SaveNameAddressCommand request, Name name, Guid jurisdictionId, DateOnly today,
        IReadOnlyCollection<Guid> premisesBefore, IReadOnlyCollection<Guid> premisesAfter, CancellationToken cancellationToken)
    {
        var duplicates = new NameEditDuplicateCheck(_dbContext, _tenantProvider, today);
        var stored = await duplicates.StoredProfileAsync(jurisdictionId, name.Id, cancellationToken);
        var before = NameEditDuplicateCheck.With(stored ?? NameEditDuplicateCheck.PrimaryProfileOf(name), premisesLocationIds: premisesBefore);
        var after = NameEditDuplicateCheck.With(before, premisesLocationIds: premisesAfter);
        var agencyId = _tenantProvider.GetAgencyId();
        var overridden = await duplicates.CheckAsync(
            jurisdictionId, agencyId, name.Id, before, after,
            request.ReviewedMatchNameIds, request.NotDuplicateReason, cancellationToken);
        duplicates.AddOverrideAudit(jurisdictionId, agencyId, name.Id, name.Version, overridden, request.NotDuplicateReason);
    }
}
