using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Names.Commands.SaveNameIdentifier;

public sealed class SaveNameIdentifierHandler : IRequestHandler<SaveNameIdentifierCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly IAgencyWallClock _agencyClock;

    public SaveNameIdentifierHandler(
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

    public async Task<Guid> Handle(SaveNameIdentifierCommand request, CancellationToken cancellationToken)
    {
        var name = await NameProfileRules.LoadAsync(_dbContext, _tenantProvider, request.NameId, NameProfileItemKinds.Identifier, cancellationToken);
        request = request with { ItemId = await NameProfileRules.OpenItemAsync(_dbContext, name, NameProfileItemKinds.Identifier, request.ItemId, cancellationToken) };
        var existing = name.Identifiers.FirstOrDefault(i => i.Id == request.ItemId);
        await NameProfileRules.EnsurePicklistItemAsync(_dbContext, _tenantProvider, PicklistTypes.NameIdentifierType,
            request.IdentifierTypeId, existing?.IdentifierTypeId, "identifier type", cancellationToken);
        await NameProfileRules.EnsureNotSocialSecurityTypeAsync(_dbContext, request.IdentifierTypeId, cancellationToken);
        await NameProfileRules.EnsureIdentifierTypeFitsNameAsync(_dbContext, name.NameType, request.IdentifierTypeId, cancellationToken);
        var source = await NameProfileRules.ResolveSourceAsync(_dbContext, request.SourceOwnerType, request.SourceOwnerId, cancellationToken);

        // The SID this row held before the change, if it was one: a correction replaces it.
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var sidTypeIds = await NameMatchKeyLoader.StateIdTypeIdsAsync(_dbContext, jurisdictionId, cancellationToken);
        var replacedSid = existing is not null && sidTypeIds.Contains(existing.IdentifierTypeId)
            ? new NameMatchStateId(existing.Value, existing.IssuingAuthority)
            : null;

        // An organization's identifiers of the four organization types (roadmap 1.13, D9), before and after the change: adding
        // or correcting one is matched on as a create is, so a FEIN given after the create meets the same check.
        var organizationTypes = OrganizationMatchInputs.IsOrganization(name.NameType)
            ? await NameMatchKeyLoader.OrganizationIdentifierTypesAsync(_dbContext, jurisdictionId, cancellationToken)
            : new Dictionary<Guid, string>();
        var touchesOrganizationIdentifier = organizationTypes.ContainsKey(request.IdentifierTypeId)
                                            || (existing is not null && organizationTypes.ContainsKey(existing.IdentifierTypeId));
        var organizationIdsBefore = OrganizationMatchInputs.IdentifiersOf(name, organizationTypes);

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

        if (replacedSid is not null || sidTypeIds.Contains(request.IdentifierTypeId) || touchesOrganizationIdentifier)
            await CheckForDuplicatesAsync(request, name, jurisdictionId, replacedSid, sidTypeIds.Contains(request.IdentifierTypeId),
                touchesOrganizationIdentifier
                    ? (organizationIdsBefore, OrganizationMatchInputs.IdentifiersOf(name, organizationTypes))
                    : null,
                cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
        return id;
    }

    /// <summary>
    /// A SID is fingerprint-backed, matched like the FBI number: one the edit gives the name that another
    /// name already holds is checked as on create (issue #128), before anything is saved. So is an
    /// organization's identifier (roadmap 1.13, D9), compared as the name's rows held them before the change
    /// and hold them after (<paramref name="organizationIds"/>).
    /// </summary>
    private async Task CheckForDuplicatesAsync(
        SaveNameIdentifierCommand request, Name name, Guid jurisdictionId, NameMatchStateId? replacedSid, bool isSid,
        (IReadOnlyList<NameMatchOrganizationIdentifier> Before, IReadOnlyList<NameMatchOrganizationIdentifier> After)? organizationIds,
        CancellationToken cancellationToken)
    {
        var duplicates = new NameEditDuplicateCheck(_dbContext, _tenantProvider, DateOnly.FromDateTime(_agencyClock.Now));
        var stored = await duplicates.StoredProfileAsync(jurisdictionId, name.Id, cancellationToken);
        var before = stored ?? NameEditDuplicateCheck.PrimaryProfileOf(name);
        if (organizationIds is { } ids)
            before = NameEditDuplicateCheck.With(before, organizationIdentifiers: ids.Before);

        var stateIds = before.StateIds.ToList();
        if (replacedSid is not null)
        {
            var key = NameEditDuplicateCheck.StateIdKey(replacedSid);
            var index = stateIds.FindIndex(s => NameEditDuplicateCheck.StateIdKey(s) == key);
            if (index >= 0)
                stateIds.RemoveAt(index);
        }
        if (isSid)
            stateIds.Add(new NameMatchStateId(request.Value, request.IssuingAuthority));

        var after = NameEditDuplicateCheck.With(before, stateIds: stateIds, organizationIdentifiers: organizationIds?.After);
        var agencyId = _tenantProvider.GetAgencyId();
        var overridden = await duplicates.CheckAsync(
            jurisdictionId, agencyId, name.Id, before, after,
            request.ReviewedMatchNameIds, request.NotDuplicateReason, cancellationToken);
        duplicates.AddOverrideAudit(jurisdictionId, agencyId, name.Id, name.Version, overridden, request.NotDuplicateReason);
    }
}
