using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.Incidents;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Application.Names.Profile;
using MediatR;
using Modules.Records.Application.DTOs;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Numbering;
using Modules.Records.Application.Charges;
using Modules.Records.Application.Arrests;
using Modules.Records.Application.Common;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests.Commands.SaveArrestPage;

public sealed class SaveArrestPageHandler : IRequestHandler<SaveArrestPageCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly EvidenceLinkHolds? _linkHolds;
    private readonly IAgencyTimeZoneProvider? _agencyTimeZones;
    private readonly ILocalTimeEntryPolicyProvider? _entryPolicies;
    private readonly Officers.OfficersOfRecordWriter? _officers;
    private readonly ICurrentUserContext? _currentUser;

    public SaveArrestPageHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        IAgencyTimeZoneProvider? agencyTimeZones = null,
        ILocalTimeEntryPolicyProvider? entryPolicies = null,
        Officers.OfficersOfRecordWriter? officers = null,
        EvidenceLinkHolds? linkHolds = null,
        ICurrentUserContext? currentUser = null)
    {
        _currentUser = currentUser;
        _officers = officers;
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _linkHolds = linkHolds;
        // #134: the agency zone, read on every save (no cache), for the UTC and zone columns.
        _agencyTimeZones = agencyTimeZones;
        _entryPolicies = entryPolicies;
    }

    public async Task Handle(SaveArrestPageCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var userId = _tenantProvider.GetUserId();

        // The whole list of charges takes away what it does not name, so it is only for a user who can read what is there.
        if (request.Charges is not null && _currentUser?.HasPermission(Permissions.ChargeRead) == false)
            throw new UnauthorizedAccessException("Changing the arrest's list of charges needs permission to look up charges.");

        var incidentIdsToAdd = NormalizeAdds(request.IncidentIdsToAdd, request.IncidentIdsToRemove);
        var incidentIdsToRemove = NormalizeRemoves(request.IncidentIdsToAdd, request.IncidentIdsToRemove);
        var chargeIdsToAdd = NormalizeAdds(request.ChargeIdsToAdd, request.ChargeIdsToRemove);
        var chargeIdsToRemove = NormalizeRemoves(request.ChargeIdsToAdd, request.ChargeIdsToRemove);

        var arrest = await _dbContext.Arrests
            .FirstOrDefaultAsync(a => a.Id == request.ArrestId && a.JurisdictionId == jurisdictionId, cancellationToken)
            ?? throw new InvalidOperationException("Arrest not found.");
        var storedArrestTypeId = arrest.ArrestTypeId;
        var storedLocationId = arrest.LocationId;
        var storedPrimaryIncidentId = arrest.PrimaryIncidentId;

        // A reader who cannot read incidents (roadmap 1.3) is shown none on the arrest, so the arrest keeps the primary
        // incident and the links it has, whatever the page sends, and asking to change the links is refused.
        var canReadIncidents = _dbContext.Access.CanReadIncidents;
        if (!canReadIncidents && (incidentIdsToAdd.Count > 0 || incidentIdsToRemove.Count > 0))
            throw new InvalidOperationException("One or more linked incidents were not found.");

        // Which primary incident the arrest has after this save: kept for a reader who cannot see the one it has and
        // sends none, as the page shows them (ArrestPrimaryIncident).
        var (primaryIncidentId, primaryChosen, storedPrimaryHidden) =
            await ArrestPrimaryIncident.ResolveAsync(_dbContext, arrest, request.PrimaryIncidentId, cancellationToken);
        // Unlinking touches the incident, so each must be one the user can see (roadmap 1.3), as for linking and as
        // UnlinkArrestFromIncident asks: an incident hidden by a restriction or deleted is not found, linked or not.
        // Asked before the primary incident is taken out of the set, so a hidden one named here is answered the same.
        await IncidentLinkRules.EnsureVisibleAsync(_dbContext, incidentIdsToRemove, cancellationToken);

        // The primary incident is always linked: one chosen in this save is forced into the add-set, and none is
        // removed, regardless of what the caller submitted. An unchanged one has its link, and is not looked up again
        // (it may be deleted, or hidden from this user).
        if (canReadIncidents && primaryIncidentId.HasValue)
        {
            if (primaryChosen)
                incidentIdsToAdd.Add(primaryIncidentId.Value);
            incidentIdsToRemove.Remove(primaryIncidentId.Value);
        }

        // Roadmap 1.2: the NIBRS arrestee fields follow this save's person, type and charges.
        var nibrsRefill = await NibrsArresteeRefill.CaptureAsync(_dbContext, arrest, cancellationToken);

        // A retired name resolves to the record it was merged into.
        var name = await ActiveNames.FindAsync(_dbContext, request.NameId, jurisdictionId, cancellationToken)
            ?? throw new InvalidOperationException("Linked name not found.");

        // Linking another name, or copying the linked one afresh, needs its read permission, as linking an incident
        // does (roadmap 1.3): the page's name picker and its "Copy current Name" read the name, and the save copies its
        // details into the snapshot the arrest then shows. Refused as a name not found, the answer for an unknown id.
        var canReadNames = _dbContext.Access.CanReadNames;
        if ((name.Id != arrest.NameId || request.RefreshAtTimeOfName) && !canReadNames)
            throw new InvalidOperationException("Linked name not found.");

        // A new primary incident must be one the user can read (roadmap 1.3); an unchanged one is kept. Reading it is enough:
        // arrest.write's scope covers the arrest, not the incidents it is linked to (the owner's decision of 8 December 2026).
        if (primaryChosen && primaryIncidentId.HasValue)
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
        // The day the juvenile rule measures the arrestee's age on (post-MVP item 1, PR 2: a save that moves it names no
        // other arresting officer).
        var arrestDayBefore = arrest.ArrestedAt.Date;
        // #134: a time typed in this save is read in the zone the screen showed, under the agency's policy.
        var entryZone = EntryTimeZone.Resolve(request.EntryTimeZoneId, () => _agencyTimeZones?.GetTimeZone(arrest.AgencyId));
        // 1.25 PR 8: a date with no time of day is midnight in the zone, as on create.
        var timeUnknown = request.ArrestedAtTimeUnknown;
        var arrestedAt = timeUnknown == true ? request.ArrestedAt.Date : request.ArrestedAt;
        var choice = timeUnknown == true ? null : request.ArrestedAtChoice;
        var entered = !RecordTimeZone.IsSameWallClock(arrestedAt, arrest.ArrestedAt, arrest.ArrestedAtUtc, arrest.ArrestedAtOffsetMinutes) || choice is not null
            ? EnteredRecordTime.Read(arrestedAt, entryZone, choice, _entryPolicies, arrest.AgencyId, nameof(request.ArrestedAt))
            : null;
        var numberBefore = arrest.ArrestNum;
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

        var snapshot = await _dbContext.ArrestNameSnapshots
            .FirstOrDefaultAsync(s => s.ArrestId == arrest.Id && s.JurisdictionId == jurisdictionId, cancellationToken);
        // The page sends the arrestee's addresses back as it showed them, which can be without a protected person's name (roadmap 1.12).
        var addresses = await CopiedAddressWords.SaveOfAsync(
            _dbContext, _currentUser, snapshot is null ? null : ArrestNameSnapshotBuilder.ToDto(snapshot), cancellationToken);

        // 1.25 PR 5: a save made against an older version is refused, once the lock has been checked.
        arrest.EnsureVersion(addresses.Version(arrest.ContentVersion, request.ExpectedVersion), "arrest");
        await RecordNumbers.EnsureFreeAsync(_dbContext, jurisdictionId, arrest.AgencyId, InvolvementOwnerTypes.Arrest,
            arrest.ArrestNum, numberBefore, arrest.Id, nameof(request.ArrestNum), cancellationToken);

        // What the page's pickers limit, checked once the lock is (a user who lost it is told that first). A value
        // left as it was is kept even if its choice has since been deactivated.
        await NameProfileRules.EnsurePicklistItemAsync(
            _dbContext, _tenantProvider, PicklistTypes.ArrestType, request.ArrestTypeId, storedArrestTypeId, "arrest type", cancellationToken);
        if (request.LocationId is { } locationId && locationId != storedLocationId)
            await EnsureLocationAsync(locationId, null, jurisdictionId, "Linked location not found.", cancellationToken);

        var birthBefore = snapshot?.DateOfBirth;
        ArrestNameSnapshot? createdSnapshot = null;
        var linksChanged = false;

        // What the save keeps beside the arrest, in other tables: a change to any of it is a change to the arrest.
        var besideChanged = false;

        if (request.AtTimeOfName is { } sent)
        {
            var atTimeOfName = addresses.Kept(sent);
            addresses.EnsureNoneRefused();
            // The linked name's own values are kept only for a user who could read them: otherwise sending one would
            // tell them what the name holds (found by the access review).
            await EnsureSnapshotChoicesAsync(atTimeOfName, snapshot, canReadNames ? name : null, jurisdictionId, cancellationToken);

            if (snapshot is null)
            {
                _dbContext.ArrestNameSnapshots.Add(createdSnapshot =
                    ArrestNameSnapshotBuilder.CreateFromInput(
                        arrest,
                        name.Id,
                        name.RecordNumber,
                        atTimeOfName,
                        userId));
                besideChanged = true;
            }
            else
            {
                var before = Unstamped(ArrestNameSnapshotBuilder.ToDto(snapshot));
                ArrestNameSnapshotBuilder.UpdateFromInput(snapshot, name.Id, name.RecordNumber, atTimeOfName, userId);
                besideChanged |= Unstamped(ArrestNameSnapshotBuilder.ToDto(snapshot)) != before;
            }
        }
        // A reader without name.read reaches here only for the arrest's own name, not refreshed (refused above). An arrest
        // with no snapshot yet (an older or imported row) gets none from them: the copy would be the index's details,
        // which the answer would then show them (1.25 review of the arrests' name.read change).
        else if (nameChanged || (snapshot is null && canReadNames) || request.RefreshAtTimeOfName)
        {
            // A new name, no snapshot yet, or "Copy current Name" (1.25 PR 8): copied afresh from the linked name.
            // Copying the same name again changes the arrest only when the name has changed since.
            var before = snapshot is null ? null : Unstamped(ArrestNameSnapshotBuilder.ToDto(snapshot));
            var snapshotLocations = await ArrestNameSnapshotBuilder.LoadSnapshotLocationsAsync(_dbContext, name, cancellationToken);
            if (snapshot is null)
            {
                _dbContext.ArrestNameSnapshots.Add(createdSnapshot =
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

        // The incidents the arrest is no longer on after this save. The primary one counts without a link too, which unlinking it leaves behind.
        var incidentsLeft = new List<Guid>();
        if (storedPrimaryIncidentId is { } was && was != primaryIncidentId && !incidentIdsToAdd.Contains(was)
            && !await _dbContext.IncidentArrestLinks.AnyAsync(l => l.ArrestId == arrest.Id && l.IncidentId == was, cancellationToken))
        {
            if (storedPrimaryHidden)
            {
                // One hidden from the user is not theirs to take the arrest off, and a refusal would tell them of it, and here that it
                // protects a victim (roadmap 1.27). So the arrest stays on it by a link, whatever the incident is, as when it has one already.
                _dbContext.IncidentArrestLinks.Add(IncidentArrestLink.KeptOnHiddenIncident(jurisdictionId, was, arrest.Id, userId));
                besideChanged = true;
                linksChanged = true;
            }
            else
            {
                incidentsLeft.Add(was);
            }
        }

        if (incidentIdsToRemove.Count > 0)
        {
            var linksToRemove = await _dbContext.IncidentArrestLinks
                .Where(l => l.ArrestId == request.ArrestId && incidentIdsToRemove.Contains(l.IncidentId))
                .ToListAsync(cancellationToken);

            // Not from a voided or archived incident (1.25 PR 8).
            await IncidentLinkRules.EndLinksAsync(_dbContext, _linkHolds, InvolvementOwnerTypes.Arrest, arrest.Id,
                linksToRemove.Select(l => l.IncidentId).ToList(), cancellationToken);
            incidentsLeft.AddRange(linksToRemove.Select(l => l.IncidentId));

            foreach (var link in linksToRemove)
            {
                link.Unlink(userId);
            }

            _dbContext.IncidentArrestLinks.RemoveRange(linksToRemove);
            besideChanged |= linksToRemove.Count > 0;
            linksChanged |= linksToRemove.Count > 0;
        }

        await ArrestPseudonyms.LeaveIncidentsAsync(_dbContext, _currentUser, arrest, incidentsLeft, cancellationToken);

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

            // Not to a voided or archived incident (1.25 PR 8); a link the arrest already has is kept.
            var newIncidentIds = incidentIdsToAdd.Except(existingIncidentIds).ToList();
            await IncidentLinkRules.EnsureLinksMayChangeAsync(_dbContext, newIncidentIds, cancellationToken);

            foreach (var incidentId in newIncidentIds)
            {
                _dbContext.IncidentArrestLinks.Add(
                    new IncidentArrestLink(jurisdictionId, incidentId, request.ArrestId, userId));
                besideChanged = true;
                linksChanged = true;
            }
        }

        // Post-MVP item 5: the whole ordered list, or the charges to add and remove. The charge picker offers the agency's
        // own active charges in effect on the offense's date; a charge already on the arrest is kept, even one since retired.
        var charges = ArrestChargeLines.Change.None;
        var arrestDayMoved = arrestDayBefore != arrest.ArrestedAt.Date;
        if (request.Charges is not null || chargeIdsToAdd.Count > 0 || chargeIdsToRemove.Count > 0 || arrestDayMoved)
        {
            var lines = await ArrestChargeLines.LoadAsync(_dbContext, arrest, _tenantProvider.GetAgencyId(), userId, cancellationToken);
            if (request.Charges is not null)
            {
                charges = await lines.SetAsync(request.Charges, cancellationToken);
            }
            else
            {
                charges = await lines.AddAndRemoveAsync(chargeIdsToAdd, chargeIdsToRemove, cancellationToken);
                if (arrestDayMoved)
                    lines.EnsureOffensesNotAfterArrest();
            }
            besideChanged |= charges.Any;
        }

        await nibrsRefill.ApplyAsync(_dbContext, arrest, _modificationContext, cancellationToken, charges.Added, charges.Removed);

        // Post-MVP item 1, PR 2: the officers of record, under the same lock and version as the rest of the page.
        if (request.Officers is { } officers)
        {
            if (_officers is null)
                throw new InvalidOperationException("Naming officers of record needs the officers service.");
            // What the juvenile rule reads (the arrest's day, its arrestee, the copy's date of birth, the linked reports'
            // occurrences, the charges' offense dates) can make the arrest Juvenile once saved, so the officers are checked as if it might be. A copy
            // made now of the same arrestee adds a date of birth only when it differs from the name's, which the rule reads
            // already (an arrest with no copy yet, saved with officers alone, is not refused for it: round 2 review). Asked
            // only for a user who may read the name, so the answer tells no one else what the name's date of birth is.
            var copiedBirthChanged = createdSnapshot is { DateOfBirth: { } copied }
                ? !canReadNames || copied != name.DateOfBirth
                : birthBefore != snapshot?.DateOfBirth;
            // Another primary incident counts though its link is there already: this save may keep the arrest on a hidden one by a new link,
            // and a refusal for that alone would tell of it.
            var juvenileFactsChanged = arrestDayMoved || nameChanged || linksChanged || primaryChosen
                                       || charges.EarliestOffenseMoved || copiedBirthChanged;
            await _officers.SetAsync(_dbContext, arrest, officers, cancellationToken, mayBecomeJuvenile: juvenileFactsChanged);
        }

        await StopRecords.EnsureMayAnswerAsync(_dbContext, arrest.AgencyId, request.FromMotorVehicleStop, arrest.FromMotorVehicleStop,
            InvolvementOwnerTypes.Arrest, arrest.Id, cancellationToken);
        if (request.FromMotorVehicleStop is { } fromStop)
            arrest.AnswerFromMotorVehicleStop(fromStop, _modificationContext);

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
    /// holds is kept as it is, and so is one the linked name holds: the page's "Copy current Name" fills the snapshot
    /// from the name, which the jurisdiction's agencies share, so its values may be another agency's items or since
    /// deactivated, and its address locations ones the user's roles may not search for; the save copies them unchecked
    /// when no snapshot is sent.
    /// </summary>
    private async Task EnsureSnapshotChoicesAsync(NameSnapshotInput input, ArrestNameSnapshot? stored, Name? name, Guid jurisdictionId, CancellationToken cancellationToken)
    {
        static Guid? Kept(Guid? sent, Guid? stored, Guid? fromName) => sent is not null && sent == fromName ? sent : stored;

        foreach (var (type, value, kept, field) in new (string, Guid?, Guid?, string)[]
        {
            (PicklistTypes.Sex, input.SexId, Kept(input.SexId, stored?.SexId, name?.SexId), "sex"),
            (PicklistTypes.Race, input.RaceId, Kept(input.RaceId, stored?.RaceId, name?.RaceId), "race"),
            (PicklistTypes.Ethnicity, input.EthnicityId, Kept(input.EthnicityId, stored?.EthnicityId, name?.EthnicityId), "ethnicity"),
            (PicklistTypes.HairColor, input.HairColorId, Kept(input.HairColorId, stored?.HairColorId, name?.HairColorId), "hair color"),
            (PicklistTypes.EyeColor, input.EyeColorId, Kept(input.EyeColorId, stored?.EyeColorId, name?.EyeColorId), "eye color"),
            (PicklistTypes.Suffix, input.SuffixId, Kept(input.SuffixId, stored?.SuffixId, name?.SuffixId), "suffix"),
            (PicklistTypes.State, input.DriversLicenseStateId, Kept(input.DriversLicenseStateId, stored?.DriversLicenseStateId, name?.DriversLicenseStateId), "driver's license state"),
        })
            await NameProfileRules.EnsurePicklistItemAsync(_dbContext, _tenantProvider, type, value, kept, field, cancellationToken);

        Guid?[] namesOwn = name is null ? [] : [name.PrimaryLocationId, name.SecondaryLocationId];
        await EnsureAddressAsync(input.PrimaryAddress, stored?.PrimaryLocationId, stored?.PrimaryLocationRecordNumber, namesOwn, "primary", jurisdictionId, cancellationToken);
        await EnsureAddressAsync(input.SecondaryAddress, stored?.SecondaryLocationId, stored?.SecondaryLocationRecordNumber, namesOwn, "secondary", jurisdictionId, cancellationToken);
    }

    /// <summary>
    /// An address's location and its record number, checked together whenever either differs from what the snapshot
    /// holds: a location in the jurisdiction with that record number, and no record number without a location. A
    /// location the linked name itself has is not a new choice of the user's, so it needs no location read permission.
    /// </summary>
    private async Task EnsureAddressAsync(
        NameSnapshotAddressDto? address, Guid? storedLocationId, long? storedRecordNumber, IReadOnlyCollection<Guid?> namesOwn, string which,
        Guid jurisdictionId, CancellationToken cancellationToken)
    {
        if (address is null || (address.LocationId == storedLocationId && address.LocationRecordNumber == storedRecordNumber))
            return;

        if (address.LocationId is { } locationId)
            await EnsureLocationAsync(locationId, address.LocationRecordNumber, jurisdictionId, $"The {which} address's location was not found.", cancellationToken,
                newlyChosen: !namesOwn.Contains(locationId));
        else if (address.LocationRecordNumber is not null)
            throw new InvalidOperationException($"The {which} address's location record number was sent without the location.");
    }

    /// <summary>
    /// A location in the jurisdiction, with <paramref name="recordNumber"/> when one is given. One the user chose needs
    /// the location read permission the page's location picker asks for (roadmap 1.3), refused as not found.
    /// </summary>
    private async Task EnsureLocationAsync(Guid locationId, long? recordNumber, Guid jurisdictionId, string message, CancellationToken cancellationToken,
        bool newlyChosen = true)
    {
        if ((newlyChosen && !_dbContext.Access.CanReadLocations) || !await _dbContext.Locations.AsNoTracking().AnyAsync(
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
