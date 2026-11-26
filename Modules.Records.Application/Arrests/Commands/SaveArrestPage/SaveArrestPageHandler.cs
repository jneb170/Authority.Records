using Modules.Records.Domain.Common;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Application.Names.Profile;
using MediatR;
using Modules.Records.Application.DTOs;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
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

        var arrest = await _dbContext.Arrests
            .FirstOrDefaultAsync(a => a.Id == request.ArrestId && a.JurisdictionId == jurisdictionId, cancellationToken)
            ?? throw new InvalidOperationException("Arrest not found.");
        var storedArrestTypeId = arrest.ArrestTypeId;
        var storedLocationId = arrest.LocationId;

        // A reader who cannot read incidents (roadmap 1.3) is shown none on the arrest, so the arrest keeps the primary
        // incident and the links it has, whatever the page sends, and asking to change the links is refused.
        var canReadIncidents = _dbContext.Access.CanReadIncidents;
        if (!canReadIncidents && (incidentIdsToAdd.Count > 0 || incidentIdsToRemove.Count > 0))
            throw new InvalidOperationException("One or more linked incidents were not found.");
        var primaryIncidentId = canReadIncidents ? request.PrimaryIncidentId : arrest.PrimaryIncidentId;

        // Ensure the primary incident is always linked: force it into the add-set
        // and prevent it from being removed, regardless of what the caller submitted.
        if (canReadIncidents && primaryIncidentId.HasValue)
        {
            incidentIdsToAdd.Add(primaryIncidentId.Value);
            incidentIdsToRemove.Remove(primaryIncidentId.Value);
        }

        // A retired name resolves to the record it was merged into.
        var name = await ActiveNames.FindAsync(_dbContext, request.NameId, jurisdictionId, cancellationToken)
            ?? throw new InvalidOperationException("Linked name not found.");

        // A new primary incident must be one the user can read (roadmap 1.3); an unchanged one is kept.
        if (primaryIncidentId.HasValue && primaryIncidentId != arrest.PrimaryIncidentId)
        {
            var primaryIncidentExists = await _dbContext.Incidents
                .AsNoTracking()
                .WhereVisibleTo(_dbContext.Access)
                .AnyAsync(i => i.Id == primaryIncidentId.Value && i.JurisdictionId == jurisdictionId, cancellationToken);

            if (!primaryIncidentExists)
                throw new InvalidOperationException("Primary incident not found.");
        }

        arrest.SetLocation(request.LocationId, _modificationContext);
        var nameChanged = arrest.NameId != name.Id;
        // #134: a time typed in this save is read in the zone the screen showed, under the agency's policy.
        var entryZone = EntryTimeZone.Resolve(request.EntryTimeZoneId, () => _agencyTimeZones?.GetTimeZone(arrest.AgencyId));
        // 1.25 PR 8: a date with no time of day is midnight in the zone, as on create.
        var timeUnknown = request.ArrestedAtTimeUnknown;
        var arrestedAt = timeUnknown == true ? request.ArrestedAt.Date : request.ArrestedAt;
        var choice = timeUnknown == true ? null : request.ArrestedAtChoice;
        var entered = !RecordTimeZone.IsSameWallClock(arrestedAt, arrest.ArrestedAt, arrest.ArrestedAtUtc, arrest.ArrestedAtOffsetMinutes) || choice is not null
            ? EnteredRecordTime.Read(arrestedAt, entryZone, choice, _entryPolicies, arrest.AgencyId, nameof(request.ArrestedAt))
            : null;
        arrest.UpdateDetails(
            name.Id,
            arrestedAt,
            request.ArrestTypeId,
            request.ArrestNum,
            primaryIncidentId,
            _modificationContext,
            entryZone,
            entered,
            timeUnknown);

        // 1.25 PR 5: a save made against an older version is refused, once the lock has been checked.
        arrest.EnsureVersion(request.ExpectedVersion, "arrest");

        // What the page's pickers limit, checked once the lock is (a user who lost it is told that first). A value
        // left as it was is kept even if its choice has since been deactivated.
        await NameProfileRules.EnsurePicklistItemAsync(
            _dbContext, _tenantProvider, PicklistTypes.ArrestType, request.ArrestTypeId, storedArrestTypeId, "arrest type", cancellationToken);
        if (request.LocationId is { } locationId && locationId != storedLocationId)
            await EnsureLocationAsync(locationId, null, jurisdictionId, "Linked location not found.", cancellationToken);

        var snapshot = await _dbContext.ArrestNameSnapshots
            .FirstOrDefaultAsync(s => s.ArrestId == arrest.Id && s.JurisdictionId == jurisdictionId, cancellationToken);

        // What the save keeps beside the arrest, in other tables: a change to any of it is a change to the arrest.
        var besideChanged = false;

        if (request.AtTimeOfName is not null)
        {
            await EnsureSnapshotChoicesAsync(request.AtTimeOfName, snapshot, jurisdictionId, cancellationToken);

            if (snapshot is null)
            {
                _dbContext.ArrestNameSnapshots.Add(
                    ArrestNameSnapshotBuilder.CreateFromInput(
                        arrest,
                        name.Id,
                        name.RecordNumber,
                        request.AtTimeOfName,
                        userId));
                besideChanged = true;
            }
            else
            {
                var before = Unstamped(ArrestNameSnapshotBuilder.ToDto(snapshot));
                ArrestNameSnapshotBuilder.UpdateFromInput(snapshot, name.Id, name.RecordNumber, request.AtTimeOfName, userId);
                besideChanged |= Unstamped(ArrestNameSnapshotBuilder.ToDto(snapshot)) != before;
            }
        }
        else if (nameChanged || snapshot is null || request.RefreshAtTimeOfName)
        {
            // A new name, no snapshot yet, or "Copy current Name" (1.25 PR 8): copied afresh from the linked name.
            // Copying the same name again changes the arrest only when the name has changed since.
            var before = snapshot is null ? null : Unstamped(ArrestNameSnapshotBuilder.ToDto(snapshot));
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

            besideChanged |= snapshot is null || Unstamped(ArrestNameSnapshotBuilder.ToDto(snapshot)) != before;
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
            besideChanged |= linksToRemove.Count > 0;
        }

        if (incidentIdsToAdd.Count > 0)
        {
            // Linking an incident needs its read permission (roadmap 1.3), as LinkArrestToIncident and
            // LinkCitationToIncident do.
            var incidents = await _dbContext.Incidents
                .WhereVisibleTo(_dbContext.Access)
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
                besideChanged = true;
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
            besideChanged |= linksToRemove.Count > 0;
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
                besideChanged = true;
            }
        }

        // The snapshot and the incident and charge links are saved with the arrest, in their own tables: a change to
        // them is a change to the arrest (a link-only save changes no column of the arrest's row). A save that
        // changes none of them, or nothing at all, leaves the version as it was.
        if (besideChanged)
            arrest.MarkContentChanged();

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// The arrestee snapshot's picklist values are the agency's active choices, and its addresses are locations in
    /// the jurisdiction with their own record numbers, as the page's pickers fill them. A value the snapshot already
    /// holds is kept as it is.
    /// </summary>
    private async Task EnsureSnapshotChoicesAsync(NameSnapshotInput input, ArrestNameSnapshot? stored, Guid jurisdictionId, CancellationToken cancellationToken)
    {
        foreach (var (type, value, kept, field) in new (string, Guid?, Guid?, string)[]
        {
            (PicklistTypes.Sex, input.SexId, stored?.SexId, "sex"),
            (PicklistTypes.Race, input.RaceId, stored?.RaceId, "race"),
            (PicklistTypes.HairColor, input.HairColorId, stored?.HairColorId, "hair color"),
            (PicklistTypes.EyeColor, input.EyeColorId, stored?.EyeColorId, "eye color"),
            (PicklistTypes.Suffix, input.SuffixId, stored?.SuffixId, "suffix"),
            (PicklistTypes.State, input.DriversLicenseStateId, stored?.DriversLicenseStateId, "driver's license state"),
        })
            await NameProfileRules.EnsurePicklistItemAsync(_dbContext, _tenantProvider, type, value, kept, field, cancellationToken);

        if (input.PrimaryAddress?.LocationId is { } primary && primary != stored?.PrimaryLocationId)
            await EnsureLocationAsync(primary, input.PrimaryAddress.LocationRecordNumber, jurisdictionId, "The primary address's location was not found.", cancellationToken);
        if (input.SecondaryAddress?.LocationId is { } secondary && secondary != stored?.SecondaryLocationId)
            await EnsureLocationAsync(secondary, input.SecondaryAddress.LocationRecordNumber, jurisdictionId, "The secondary address's location was not found.", cancellationToken);
    }

    /// <summary>A location in the jurisdiction, with <paramref name="recordNumber"/> when one is given.</summary>
    private async Task EnsureLocationAsync(Guid locationId, long? recordNumber, Guid jurisdictionId, string message, CancellationToken cancellationToken)
    {
        if (!await _dbContext.Locations.AsNoTracking().AnyAsync(
                l => l.Id == locationId && l.JurisdictionId == jurisdictionId && (recordNumber == null || l.RecordNumber == recordNumber),
                cancellationToken))
            throw new InvalidOperationException(message);
    }

    /// <summary>The snapshot as the arrestee was, without when and by whom it was last copied (a save always restamps that).</summary>
    private static NameSnapshotDto Unstamped(NameSnapshotDto snapshot) =>
        snapshot with { LastCopiedAtUtc = default, LastCopiedByUserId = default };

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
