using Modules.Records.Domain.Common;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Application.Names.Profile;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Charges;
using Modules.Records.Application.Arrests;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests.Commands.SaveArrestPage;

public sealed class SaveArrestPageHandler : IRequestHandler<SaveArrestPageCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly IAgencyTimeZoneProvider? _agencyTimeZones;
    private readonly ILocalTimeEntryPolicyProvider? _entryPolicies;

    public SaveArrestPageHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        IAgencyTimeZoneProvider? agencyTimeZones = null,
        ILocalTimeEntryPolicyProvider? entryPolicies = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        // #134: the agency zone, read on every save (no cache), for the UTC and zone columns.
        _agencyTimeZones = agencyTimeZones;
        _entryPolicies = entryPolicies;
    }

    public async Task Handle(SaveArrestPageCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var userId = _tenantProvider.GetUserId();

        var incidentIdsToAdd = NormalizeAdds(request.IncidentIdsToAdd, request.IncidentIdsToRemove);
        var incidentIdsToRemove = NormalizeRemoves(request.IncidentIdsToAdd, request.IncidentIdsToRemove);
        var chargeIdsToAdd = NormalizeAdds(request.ChargeIdsToAdd, request.ChargeIdsToRemove);
        var chargeIdsToRemove = NormalizeRemoves(request.ChargeIdsToAdd, request.ChargeIdsToRemove);

        // Ensure the primary incident is always linked: force it into the add-set
        // and prevent it from being removed, regardless of what the caller submitted.
        if (request.PrimaryIncidentId.HasValue)
        {
            incidentIdsToAdd.Add(request.PrimaryIncidentId.Value);
            incidentIdsToRemove.Remove(request.PrimaryIncidentId.Value);
        }

        var arrest = await _dbContext.Arrests
            .FirstOrDefaultAsync(a => a.Id == request.ArrestId && a.JurisdictionId == jurisdictionId, cancellationToken)
            ?? throw new InvalidOperationException("Arrest not found.");

        // The page offers the agency's active arrest types; a value left as it was is kept even once deactivated.
        await NameProfileRules.EnsurePicklistItemAsync(
            _dbContext, _tenantProvider, PicklistTypes.ArrestType, request.ArrestTypeId, arrest.ArrestTypeId, "arrest type", cancellationToken);

        // A retired name resolves to the record it was merged into.
        var name = await ActiveNames.FindAsync(_dbContext, request.NameId, jurisdictionId, cancellationToken)
            ?? throw new InvalidOperationException("Linked name not found.");

        // A new location must be one of the jurisdiction's, as on create; the page offers only those.
        if (request.LocationId is { } locationId && locationId != arrest.LocationId
            && !await _dbContext.Locations.AsNoTracking().AnyAsync(l => l.Id == locationId && l.JurisdictionId == jurisdictionId, cancellationToken))
            throw new InvalidOperationException("Linked location not found.");

        if (request.PrimaryIncidentId.HasValue)
        {
            var primaryIncidentExists = await _dbContext.Incidents
                .AsNoTracking()
                .AnyAsync(i => i.Id == request.PrimaryIncidentId.Value && i.JurisdictionId == jurisdictionId, cancellationToken);

            if (!primaryIncidentExists)
                throw new InvalidOperationException("Primary incident not found.");
        }

        arrest.SetLocation(request.LocationId, _modificationContext);
        var nameChanged = arrest.NameId != name.Id;
        // #134: a time typed in this save is read in the zone the screen showed, under the agency's policy.
        var entryZone = EntryTimeZone.Resolve(request.EntryTimeZoneId, () => _agencyTimeZones?.GetTimeZone(arrest.AgencyId));
        var entered = !RecordTimeZone.IsSameWallClock(request.ArrestedAt, arrest.ArrestedAt, arrest.ArrestedAtUtc, arrest.ArrestedAtOffsetMinutes) || request.ArrestedAtChoice is not null
            ? EnteredRecordTime.Read(request.ArrestedAt, entryZone, request.ArrestedAtChoice, _entryPolicies, arrest.AgencyId, nameof(request.ArrestedAt))
            : null;
        arrest.UpdateDetails(
            name.Id,
            request.ArrestedAt,
            request.ArrestTypeId,
            request.ArrestNum,
            request.PrimaryIncidentId,
            _modificationContext,
            entryZone,
            entered);

        var snapshot = await _dbContext.ArrestNameSnapshots
            .FirstOrDefaultAsync(s => s.ArrestId == arrest.Id && s.JurisdictionId == jurisdictionId, cancellationToken);

        if (request.AtTimeOfName is not null)
        {
            if (snapshot is null)
            {
                _dbContext.ArrestNameSnapshots.Add(
                    ArrestNameSnapshotBuilder.CreateFromInput(
                        arrest,
                        name.Id,
                        name.RecordNumber,
                        request.AtTimeOfName,
                        userId));
            }
            else
            {
                ArrestNameSnapshotBuilder.UpdateFromInput(snapshot, name.Id, name.RecordNumber, request.AtTimeOfName, userId);
            }
        }
        else if (nameChanged || snapshot is null)
        {
            var snapshotLocations = await ArrestNameSnapshotBuilder.LoadSnapshotLocationsAsync(_dbContext, name, cancellationToken);
            if (snapshot is null)
            {
                _dbContext.ArrestNameSnapshots.Add(
                    ArrestNameSnapshotBuilder.CreateFromName(
                        arrest,
                        name,
                        snapshotLocations.PrimaryLocation,
                        snapshotLocations.SecondaryLocation,
                        userId));
            }
            else
            {
                ArrestNameSnapshotBuilder.RefreshFromName(
                    snapshot,
                    name,
                    snapshotLocations.PrimaryLocation,
                    snapshotLocations.SecondaryLocation,
                    userId);
            }
        }

        if (incidentIdsToRemove.Count > 0)
        {
            var linksToRemove = await _dbContext.IncidentArrestLinks
                .Where(l => l.ArrestId == request.ArrestId && incidentIdsToRemove.Contains(l.IncidentId))
                .ToListAsync(cancellationToken);

            foreach (var link in linksToRemove)
            {
                link.Unlink(userId);
            }

            _dbContext.IncidentArrestLinks.RemoveRange(linksToRemove);
        }

        if (incidentIdsToAdd.Count > 0)
        {
            var incidents = await _dbContext.Incidents
                .Where(i => incidentIdsToAdd.Contains(i.Id))
                .Select(i => i.Id)
                .ToListAsync(cancellationToken);

            if (incidents.Count != incidentIdsToAdd.Count)
                throw new InvalidOperationException("One or more linked incidents were not found.");

            var existingIncidentIds = await _dbContext.IncidentArrestLinks
                .Where(l => l.ArrestId == request.ArrestId && incidentIdsToAdd.Contains(l.IncidentId))
                .Select(l => l.IncidentId)
                .ToListAsync(cancellationToken);

            foreach (var incidentId in incidentIdsToAdd.Except(existingIncidentIds))
            {
                _dbContext.IncidentArrestLinks.Add(
                    new IncidentArrestLink(jurisdictionId, incidentId, request.ArrestId, userId));
            }
        }

        if (chargeIdsToRemove.Count > 0)
        {
            var linksToRemove = await _dbContext.ArrestChargeLinks
                .Where(l => l.ArrestId == request.ArrestId && chargeIdsToRemove.Contains(l.ChargeId))
                .ToListAsync(cancellationToken);

            foreach (var link in linksToRemove)
            {
                link.Unlink(userId);
            }

            _dbContext.ArrestChargeLinks.RemoveRange(linksToRemove);
        }

        if (chargeIdsToAdd.Count > 0)
        {
            var charges = await _dbContext.Charges
                .Where(c => chargeIdsToAdd.Contains(c.Id))
                .ToListAsync(cancellationToken);

            if (charges.Count != chargeIdsToAdd.Count)
                throw new InvalidOperationException("One or more charges were not found.");

            var existingChargeIds = await _dbContext.ArrestChargeLinks
                .Where(l => l.ArrestId == request.ArrestId && chargeIdsToAdd.Contains(l.ChargeId))
                .Select(l => l.ChargeId)
                .ToListAsync(cancellationToken);

            // Re-sending a charge that is already linked is a no-op, even one since retired; only a new link must be
            // to an active charge that follows the agency's state.
            var newCharges = charges.Where(c => !existingChargeIds.Contains(c.Id)).ToList();
            if (newCharges.Any(c => !c.IsActive))
                throw new InvalidOperationException("Only active charges can be linked.");

            await ChargeAvailability.EnsureOfferedAsync(_dbContext, _tenantProvider.GetAgencyId(), newCharges, cancellationToken);

            foreach (var chargeId in chargeIdsToAdd.Except(existingChargeIds))
            {
                _dbContext.ArrestChargeLinks.Add(
                    new ArrestChargeLink(jurisdictionId, request.ArrestId, chargeId, userId));
            }
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private static HashSet<Guid> NormalizeAdds(
        IReadOnlyCollection<Guid>? idsToAdd,
        IReadOnlyCollection<Guid>? idsToRemove)
    {
        var adds = idsToAdd?.Where(id => id != Guid.Empty).ToHashSet() ?? [];
        if (idsToRemove is null)
            return adds;

        adds.ExceptWith(idsToRemove.Where(id => id != Guid.Empty));
        return adds;
    }

    private static HashSet<Guid> NormalizeRemoves(
        IReadOnlyCollection<Guid>? idsToAdd,
        IReadOnlyCollection<Guid>? idsToRemove)
    {
        var removes = idsToRemove?.Where(id => id != Guid.Empty).ToHashSet() ?? [];
        if (idsToAdd is null)
            return removes;

        removes.ExceptWith(idsToAdd.Where(id => id != Guid.Empty));
        return removes;
    }
}
