using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.History;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Names.Commands.UpdateNameDetails;

public sealed class UpdateNameDetailsHandler : IRequestHandler<UpdateNameDetailsCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly IAgencyWallClock _agencyClock;
    private readonly ICurrentUserContext _currentUser;

    public UpdateNameDetailsHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        IAgencyWallClock agencyClock,
        ICurrentUserContext currentUser)
    {
        _dbContext           = dbContext;
        _tenantProvider      = tenantProvider;
        _modificationContext = modificationContext;
        _agencyClock         = agencyClock;
        _currentUser         = currentUser;
    }

    public async Task Handle(UpdateNameDetailsCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var query = _dbContext.Names.Where(n => n.Id == request.NameId && n.JurisdictionId == jurisdictionId);

        // The other dates of birth are loaded so that the primary one cannot repeat one of them.
        var currentType = await query.Select(n => n.NameType).FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Name record not found.");
        query = query.Include(n => n.AdditionalDatesOfBirth);

        // A person becoming a business must hold no detail only a person can have, and an organization becoming a person no
        // organization identifier or contact (roadmap 1.13, D2, D8, D11); the NIBRS links are checked after the lock (D17).
        if (currentType == NameTypes.Person && request.NameType != NameTypes.Person)
            query = query.Include(n => n.ScarsMarksTattoos).Include(n => n.Employers);
        var becomesPerson = currentType == NameTypes.Business && request.NameType != NameTypes.Business;
        if (becomesPerson)
            query = query.Include(n => n.Identifiers).Include(n => n.OrganizationContacts);
        // An organization's earlier name is kept as an alias in the same save (D6), so its aliases are read.
        if (request.KeepPriorNameUntil is not null)
            query = query.Include(n => n.Aliases);

        var name = await query.FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Name record not found.");

        var organizationIdentifierTypeIds = becomesPerson
            ? await NameProfileRules.OrganizationIdentifierTypeIdsAsync(
                _dbContext, name.Identifiers.Where(i => !i.IsRemoved).Select(i => i.IdentifierTypeId), cancellationToken)
            : null;
        var priorNameTypeId = request.KeepPriorNameUntil is null
            ? null
            : await NameProfileRules.ActiveItemIdAsync(
                _dbContext, _tenantProvider, PicklistTypes.AliasType, AliasTypes.PriorName, cancellationToken);

        if (name.CurrentDescriptors != new NameDescriptors(request.HeightInches, request.WeightLbs, request.HairColorId, request.EyeColorId, request.SkinToneId))
            await _dbContext.CopyOldDescriptionsAsync(jurisdictionId, [name.Id], cancellationToken);

        // The name as it is before this edit, for when the match index has no entry for it yet.
        var unedited = NameEditDuplicateCheck.PrimaryProfileOf(name);
        var heldLocationIds = new[] { name.PrimaryLocationId, name.SecondaryLocationId };

        name.SetLocations(request.PrimaryLocationId, request.SecondaryLocationId, _modificationContext);
        name.UpdateDetails(
            request.NameType,
            request.LastOrBusinessName,
            request.FirstName,
            request.MiddleName,
            request.SexId,
            request.RaceId,
            request.DateOfBirth,
            request.DriversLicenseNumber,
            request.DriversLicenseStateId,
            request.HeightInches,
            request.WeightLbs,
            request.HairColorId,
            request.EyeColorId,
            request.SuffixId,
            request.PlaceOfBirth,
            request.FbiNumber,
            request.LocalNumber,
            request.SocialSecurityNumber,
            request.IsCitizen,
            request.DeceasedDate,
            _agencyClock.Calendar,
            _modificationContext,
            request.PrimaryPhone,
            request.PrimaryPhoneExtension,
            request.WorkPhone,
            request.WorkPhoneExtension,
            request.OtherPhone,
            request.OtherPhoneExtension,
            request.EthnicityId,
            request.SkinToneId,
            request.IsUnidentified,
            request.FingerprintClassification,
            request.ModusOperandi,
            request.KeepPriorNameUntil?.ToDateTime(TimeOnly.MinValue),
            priorNameTypeId,
            organizationIdentifierTypeIds);

        // 1.25 PR 5: a save made against an older version is refused once the lock has been checked, before the
        // duplicate check, so a stale save is not first sent to review matches it then cannot save.
        name.EnsureVersion(request.ExpectedVersion, "name");

        // A NIBRS segment's link keeps the kind of name the segment takes (roadmap 1.13, D2, D17): read here, as the name
        // cannot see the incidents.
        await NibrsNameLinkKinds.EnsureTypeChangeKeepsLinksAsync(
            _dbContext, _currentUser, jurisdictionId, name.Id, currentType, request.NameType, cancellationToken);

        // After the domain rules (lock, lifecycle) have accepted the edit, before anything is saved.
        await EnsureNewAddressesExistAsync(request, heldLocationIds, jurisdictionId, cancellationToken);

        var duplicates = new NameEditDuplicateCheck(_dbContext, _tenantProvider, DateOnly.FromDateTime(_agencyClock.Now));
        var stored = await duplicates.StoredProfileAsync(jurisdictionId, name.Id, cancellationToken);
        var agencyId = _tenantProvider.GetAgencyId();
        // Compared with the stored profile, or the name's own fields when the index has no entry, so
        // only matches the edit makes are raised, never ones the name already had.
        var overridden = await duplicates.CheckAsync(
            jurisdictionId, agencyId, name.Id, stored ?? unedited, EditedProfile(stored, request),
            request.ReviewedMatchNameIds, request.NotDuplicateReason, cancellationToken);
        duplicates.AddOverrideAudit(jurisdictionId, agencyId, name.Id, name.Version, overridden, request.NotDuplicateReason);
        await NameProposalOrigins.SayAsync(_dbContext, name, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// A newly chosen address must be a location in this jurisdiction's index: the page's picker only offers those,
    /// but the HTTP API takes any id. An address the name already had is kept as it is, even if since deleted, so
    /// such a name can still be edited. Refused as a validation error on the field.
    /// </summary>
    private async Task EnsureNewAddressesExistAsync(
        UpdateNameDetailsCommand request, Guid?[] heldLocationIds, Guid jurisdictionId, CancellationToken cancellationToken)
    {
        var failures = new List<ValidationFailure>();
        foreach (var (field, locationId) in new[]
                 {
                     (nameof(UpdateNameDetailsCommand.PrimaryLocationId), request.PrimaryLocationId),
                     (nameof(UpdateNameDetailsCommand.SecondaryLocationId), request.SecondaryLocationId),
                 })
        {
            if (locationId is not { } id || heldLocationIds.Contains(id))
                continue;

            if (!await _dbContext.Locations.AnyAsync(l => l.Id == id && l.JurisdictionId == jurisdictionId, cancellationToken))
                failures.Add(new ValidationFailure(field, "The address chosen is not a location in your jurisdiction's Master Location Index."));
        }

        if (failures.Count > 0)
            throw new ValidationException(failures);
    }

    /// <summary>
    /// What the name will be matched on after this edit: the edited fields, as a create would probe
    /// them, with the aliases, other dates of birth and SIDs the record already has, and an organization's
    /// premises rows and identifiers (this command does not change them). An organization's primary and
    /// secondary location are its premises too (roadmap 1.13, D7), so moving them is matched on (D9).
    /// </summary>
    private static NameMatchProfile EditedProfile(NameMatchProfile? stored, UpdateNameDetailsCommand r)
    {
        var isPerson = r.NameType == NameTypes.Person;
        return new NameMatchProfile
        {
            NameType = r.NameType,
            LastOrBusinessName = r.LastOrBusinessName,
            FirstName = isPerson ? r.FirstName : null,
            DateOfBirth = isPerson ? r.DateOfBirth : null,
            SexId = isPerson ? r.SexId : null,
            DriversLicenseNumber = isPerson ? r.DriversLicenseNumber : null,
            DriversLicenseStateId = isPerson ? r.DriversLicenseStateId : null,
            FbiNumber = isPerson ? r.FbiNumber : null,
            SocialSecurityNumber = isPerson ? r.SocialSecurityNumber : null,
            Phones = [r.PrimaryPhone, r.WorkPhone, r.OtherPhone],
            LocationIds = new[] { r.PrimaryLocationId, r.SecondaryLocationId }
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .ToList(),
            IsUnidentified = isPerson && r.IsUnidentified,
            Aliases = stored?.Aliases ?? [],
            AdditionalDatesOfBirth = isPerson ? stored?.AdditionalDatesOfBirth ?? [] : [],
            StateIds = stored?.StateIds ?? [],
            PremisesLocationIds = isPerson ? [] : stored?.PremisesLocationIds ?? [],
            OrganizationIdentifiers = isPerson ? [] : stored?.OrganizationIdentifiers ?? []
        };
    }
}
