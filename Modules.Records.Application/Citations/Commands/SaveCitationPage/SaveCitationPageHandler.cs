using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.Incidents;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Application.DTOs;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Charges;
using Modules.Records.Application.Citations;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Numbering;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Citations.Commands.SaveCitationPage;

public sealed class SaveCitationPageHandler : IRequestHandler<SaveCitationPageCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly EvidenceLinkHolds? _linkHolds;
    private readonly IAgencyTimeZoneProvider? _agencyTimeZones;
    private readonly ILocalTimeEntryPolicyProvider? _entryPolicies;
    private readonly ICurrentUserContext? _currentUser;

    public SaveCitationPageHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        IAgencyTimeZoneProvider? agencyTimeZones = null,
        ILocalTimeEntryPolicyProvider? entryPolicies = null,
        EvidenceLinkHolds? linkHolds = null,
        ICurrentUserContext? currentUser = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _linkHolds = linkHolds;
        _currentUser = currentUser;
        // #134: the agency zone, read on every save (no cache), for the UTC and zone columns.
        _agencyTimeZones = agencyTimeZones;
        _entryPolicies = entryPolicies;
    }

    public async Task Handle(SaveCitationPageCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var userId = _tenantProvider.GetUserId();

        var incidentIdsToAdd = NormalizeAdds(request.IncidentIdsToAdd, request.IncidentIdsToRemove);
        var incidentIdsToRemove = NormalizeRemoves(request.IncidentIdsToAdd, request.IncidentIdsToRemove);
        var chargeIdsToAdd = NormalizeAdds(request.ChargeIdsToAdd, request.ChargeIdsToRemove);
        var chargeIdsToRemove = NormalizeRemoves(request.ChargeIdsToAdd, request.ChargeIdsToRemove);

        var citation = await _dbContext.Citations
            .FirstOrDefaultAsync(c => c.Id == request.CitationId && c.JurisdictionId == jurisdictionId, cancellationToken)
            ?? throw new InvalidOperationException("Citation not found.");
        var storedCourtId = citation.CourtId;
        var storedLocationId = citation.LocationId;
        // An issued citation changed by this save is corrected: the change is kept in its history (Citation.RecordCorrection).
        var wasIssued = citation.IsIssued;

        // A reader who cannot read incidents (roadmap 1.3) is shown none on the citation, so asking to change its
        // incident links is refused.
        if (!_dbContext.Access.CanReadIncidents && (incidentIdsToAdd.Count > 0 || incidentIdsToRemove.Count > 0))
            throw new InvalidOperationException("One or more linked incidents were not found.");

        // Unlinking touches the incident, so each must be one the user can see (roadmap 1.3), as for linking and as
        // UnlinkCitationFromIncident asks: an incident hidden by a restriction or deleted is not found, linked or not.
        await IncidentLinkRules.EnsureVisibleAsync(_dbContext, incidentIdsToRemove, cancellationToken);

        // Linking a name needs its read permission, as linking an incident does (roadmap 1.3): the page's name picker
        // asks for it, and the save copies the name's details into the snapshot the citation then shows.
        // Copying the linked name afresh ("Copy current Name") reads it too.
        if ((request.DefendantNameId is { } newDefendant && newDefendant != citation.DefendantNameId || request.RefreshAtTimeOfName)
            && !_dbContext.Access.CanReadNames)
            throw new InvalidOperationException("Linked name not found.");

        // Roadmap 1.2: the NIBRS arrestee fields follow this save's person, type and charges.
        var nibrsRefill = await NibrsArresteeRefill.CaptureAsync(_dbContext, citation, cancellationToken);

        Name? name = null;
        if (request.DefendantNameId.HasValue)
        {
            // A retired name resolves to the record it was merged into.
            name = await ActiveNames.FindAsync(_dbContext, request.DefendantNameId.Value, jurisdictionId, cancellationToken)
                ?? throw new InvalidOperationException("Linked name not found.");
        }

        // #134: whether this save enters or changes the court appearance time, which then takes the zone the
        // screen showed it in. Read before UpdateDetails so the details-updated event carries the court zone it
        // ends with.
        var storedOffense = await _dbContext.CitationOffenseDetails
            .AsNoTracking()
            .Where(d => d.CitationId == citation.Id)
            .Select(d => new { d.CourtAppearanceDateTime, d.CourtAppearanceLocationId, d.ViolationSourceTypeId, d.ViolationGroupId, d.SpeedBandId })
            .FirstOrDefaultAsync(cancellationToken);
        var storedCourtAppearance = storedOffense?.CourtAppearanceDateTime;
        var enteredCourtAppearance = request.OffenseDetails?.CourtAppearanceDateTime;
        var courtAppearanceTimeEntered = enteredCourtAppearance is not null && enteredCourtAppearance != storedCourtAppearance;
        // The zone the stored appearance is read in, before UpdateDetails may move it to this save's entry zone, so the
        // audit entry shows the old time in the zone it was in (#219).
        var previousCourtAppearanceZone = citation.CourtAppearanceTimeZoneId ?? citation.TimeZoneId;

        citation.SetLocation(request.LocationId, _modificationContext);
        var defendantNameId = name?.Id;
        var nameChanged = citation.DefendantNameId != defendantNameId;
        // #134: a time typed in this save is read in the zone the screen showed, under the agency's policy.
        var entryZone = EntryTimeZone.Resolve(request.EntryTimeZoneId, () => _agencyTimeZones?.GetTimeZone(citation.AgencyId));
        // A date with no time of day is midnight in the zone, as on create (and as an arrest's save).
        var timeUnknown = request.IssueTimeUnknown;
        var issueDate = timeUnknown == true ? request.IssueDate.Date : request.IssueDate;
        var choice = timeUnknown == true ? null : request.IssueDateChoice;
        var entered = !RecordTimeZone.IsSameWallClock(issueDate, citation.IssueDate, citation.IssuedAtUtc, citation.IssuedAtOffsetMinutes) || choice is not null
            ? EnteredRecordTime.Read(issueDate, entryZone, choice, _entryPolicies, citation.AgencyId, nameof(request.IssueDate))
            : null;
        var numberBefore = citation.CitationNum;
        var detailsChanged = citation.UpdateDetails(
            request.Description,
            issueDate,
            request.CourtId,
            request.CitationNum,
            defendantNameId,
            _modificationContext,
            entryZone,
            courtAppearanceTimeEntered,
            entered,
            timeUnknown);
        await RecordNumbers.EnsureFreeAsync(_dbContext, jurisdictionId, citation.AgencyId, InvolvementOwnerTypes.Citation,
            citation.CitationNum, numberBefore, citation.Id, nameof(request.CitationNum), cancellationToken);

        var snapshot = await _dbContext.CitationNameSnapshots
            .FirstOrDefaultAsync(s => s.CitationId == citation.Id && s.JurisdictionId == jurisdictionId, cancellationToken);
        // The page sends the defendant's addresses back as it showed them, which can be without a protected person's name (roadmap 1.12).
        var addresses = await CopiedAddressWords.SaveOfAsync(
            _dbContext, _currentUser, snapshot is null ? null : CitationNameSnapshotBuilder.ToDto(snapshot), cancellationToken);

        // 1.25 slice C: a save made against an older version is refused, once the lock has been checked.
        citation.EnsureVersion(addresses.Version(citation.ContentVersion, request.ExpectedVersion), "citation");

        // What the page's pickers limit, checked once the lock is (a user who lost it is told that first). A value
        // left as it was is kept even if its choice has since been deactivated.
        await EnsureChoicesAsync(request, citation, storedCourtId, storedLocationId,
            storedOffense?.ViolationSourceTypeId, storedOffense?.ViolationGroupId, storedOffense?.SpeedBandId, storedOffense?.CourtAppearanceLocationId,
            jurisdictionId, cancellationToken);

        // What the save keeps beside the citation, in other tables: a change to any of it is a change to the citation.
        var besideChanged = false;

        if (request.AtTimeOfName is { } sent)
        {
            var atTimeOfName = addresses.Kept(sent);
            addresses.EnsureNoneRefused();
            await EnsureSnapshotChoicesAsync(atTimeOfName, snapshot, name, jurisdictionId, cancellationToken);

            if (snapshot is null)
            {
                _dbContext.CitationNameSnapshots.Add(
                    CitationNameSnapshotBuilder.CreateFromInput(
                        citation,
                        name?.Id,
                        name?.RecordNumber,
                        atTimeOfName,
                        userId));
                besideChanged = true;
            }
            else
            {
                var before = Unstamped(CitationNameSnapshotBuilder.ToDto(snapshot));
                CitationNameSnapshotBuilder.UpdateFromInput(snapshot, name?.Id, name?.RecordNumber, atTimeOfName, userId);
                besideChanged |= Unstamped(CitationNameSnapshotBuilder.ToDto(snapshot)) != before;
            }
        }
        else if (name is not null && (nameChanged || snapshot is null || request.RefreshAtTimeOfName))
        {
            // A new name, no snapshot yet, or "Copy current Name": copied afresh from the linked name. Copying the same
            // name again changes the citation only when the name has changed since.
            var before = snapshot is null || nameChanged ? null : Unstamped(CitationNameSnapshotBuilder.ToDto(snapshot));
            var snapshotLocations = await CitationNameSnapshotBuilder.LoadSnapshotLocationsAsync(_dbContext, name, cancellationToken);
            if (snapshot is null)
            {
                _dbContext.CitationNameSnapshots.Add(
                    CitationNameSnapshotBuilder.CreateFromName(
                        citation,
                        name,
                        snapshotLocations.PrimaryLocation,
                        snapshotLocations.SecondaryLocation,
                        userId));
            }
            else
            {
                CitationNameSnapshotBuilder.RefreshFromName(
                    snapshot,
                    name,
                    snapshotLocations.PrimaryLocation,
                    snapshotLocations.SecondaryLocation,
                    userId);
            }
            besideChanged |= before is null || Unstamped(CitationNameSnapshotBuilder.ToDto(snapshot!)) != before;
        }
        else if (name is null && nameChanged && snapshot is not null)
        {
            // The defendant removed with no details sent: the details recorded stay, but no longer name the record they
            // came from (the report's persons list and the API's sourceNameId would still link that person).
            besideChanged |= snapshot.UnlinkSource();
        }

        besideChanged |= await CitationSupplementalDataWriter.ApplyOfficerProfileAsync(
            _dbContext,
            citation,
            request.OfficerProfile,
            cancellationToken);

        besideChanged |= await CitationSupplementalDataWriter.ApplyTexasDetailsAsync(
            _dbContext,
            citation,
            request.TexasDetails,
            cancellationToken);

        besideChanged |= await CitationSupplementalDataWriter.ApplyOffenseDetailsAsync(
            _dbContext,
            citation,
            request.OffenseDetails,
            previousCourtAppearanceZone,
            cancellationToken);

        besideChanged |= await CitationSupplementalDataWriter.ApplyViolationFlagsAsync(
            _dbContext,
            citation,
            request.ViolationFlags,
            cancellationToken);

        besideChanged |= await CitationSupplementalDataWriter.ApplyVehicleAsync(
            _dbContext,
            citation,
            request.Vehicle,
            cancellationToken);

        if (incidentIdsToRemove.Count > 0)
        {
            var linksToRemove = await _dbContext.IncidentCitationLinks
                .Where(l => l.CitationId == request.CitationId && incidentIdsToRemove.Contains(l.IncidentId))
                .ToListAsync(cancellationToken);

            // A link to a voided or archived incident stays (the conductor's ruling, IncidentLinkRules); only the links
            // this save removes are asked about.
            var incidentsLeft = linksToRemove.Select(l => l.IncidentId).ToList();
            await IncidentLinkRules.EndLinksAsync(
                _dbContext, _linkHolds, InvolvementOwnerTypes.Citation, citation.Id, incidentsLeft, cancellationToken);
            await CitationPseudonyms.LeaveIncidentsAsync(_dbContext, _currentUser, citation.Id, incidentsLeft, cancellationToken);

            foreach (var link in linksToRemove)
            {
                link.Unlink(userId);
            }

            _dbContext.IncidentCitationLinks.RemoveRange(linksToRemove);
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

            var existingIncidentIds = await _dbContext.IncidentCitationLinks
                .Where(l => l.CitationId == request.CitationId && incidentIdsToAdd.Contains(l.IncidentId))
                .Select(l => l.IncidentId)
                .ToListAsync(cancellationToken);

            // Only the links this save adds: one already there to a voided or archived incident stays as it is.
            var newIncidentIds = incidentIdsToAdd.Except(existingIncidentIds).ToList();
            await IncidentLinkRules.EnsureLinksMayChangeAsync(_dbContext, newIncidentIds, cancellationToken);

            foreach (var incidentId in newIncidentIds)
            {
                _dbContext.IncidentCitationLinks.Add(
                    new IncidentCitationLink(jurisdictionId, incidentId, request.CitationId, userId));
                besideChanged = true;
            }
        }

        if (chargeIdsToRemove.Count > 0)
        {
            var linksToRemove = await _dbContext.CitationChargeLinks
                .Where(l => l.CitationId == request.CitationId && chargeIdsToRemove.Contains(l.ChargeId))
                .ToListAsync(cancellationToken);

            foreach (var link in linksToRemove)
            {
                link.Unlink(userId);
            }

            _dbContext.CitationChargeLinks.RemoveRange(linksToRemove);
            besideChanged |= linksToRemove.Count > 0;
        }

        if (chargeIdsToAdd.Count > 0)
        {
            // The agency's own catalog only (roadmap 1.3, D32): another agency's charge counts as not found.
            var chargeAgencyId = _tenantProvider.GetAgencyId();
            var charges = await _dbContext.Charges
                .Where(c => chargeIdsToAdd.Contains(c.Id) && c.AgencyId == chargeAgencyId)
                .ToListAsync(cancellationToken);

            if (charges.Count != chargeIdsToAdd.Count)
                throw new InvalidOperationException("One or more charges were not found.");

            var existingChargeIds = await _dbContext.CitationChargeLinks
                .Where(l => l.CitationId == request.CitationId && chargeIdsToAdd.Contains(l.ChargeId))
                .Select(l => l.ChargeId)
                .ToListAsync(cancellationToken);

            // Re-sending a charge that is already linked is a no-op, even one since retired or no longer citation
            // eligible; only a new link must be to an active, citation-eligible charge that follows the agency's state.
            var newCharges = charges.Where(c => !existingChargeIds.Contains(c.Id)).ToList();
            // A new link is to a charge of the agency's own catalogue, the one the page's charge search offers.
            if (newCharges.Any(c => c.AgencyId != _tenantProvider.GetAgencyId()))
                throw new InvalidOperationException("One or more charges were not found.");
            if (newCharges.Any(c => !c.IsActive))
                throw new InvalidOperationException("Only active charges can be linked.");

            if (newCharges.Any(c => !c.IsCitationEligible))
                throw new InvalidOperationException("This charge is not eligible for citation use.");

            await ChargeAvailability.EnsureOfferedAsync(_dbContext, _tenantProvider.GetAgencyId(), newCharges, cancellationToken);
            // In effect on the citation's date, the date of the offense it charges, as the arrest's save checks and as
            // the page's charge picker offers them (the issue date this save may have just changed).
            await ChargeAvailability.EnsureInEffectAsync(
                _dbContext, _tenantProvider.GetAgencyId(), newCharges, DateOnly.FromDateTime(citation.IssueDate), "citation", cancellationToken);

            foreach (var chargeId in chargeIdsToAdd.Except(existingChargeIds))
            {
                _dbContext.CitationChargeLinks.Add(
                    new CitationChargeLink(jurisdictionId, request.CitationId, chargeId, userId));
                besideChanged = true;
            }
        }

        // The snapshot, the officer, vehicle, offense and Texas details, the violation flags and the incident and
        // charge links are saved with the citation, in their own tables: a change to them is a change to the citation
        // (it changes no column of the citation's row). A save that changes none of them, or nothing at all, leaves
        // the version as it was.
        await StopRecords.EnsureMayAnswerAsync(_dbContext, citation.AgencyId, request.FromMotorVehicleStop, citation.FromMotorVehicleStop,
            InvolvementOwnerTypes.Citation, citation.Id, cancellationToken);
        // Reporting data, as the NIBRS arrestee fields are: the defendant's citation does not say it, so answering it after issue
        // corrects nothing.
        var answered = request.FromMotorVehicleStop is { } fromStop && citation.AnswerFromMotorVehicleStop(fromStop, _modificationContext);

        if (besideChanged || answered)
            citation.MarkContentChanged();

        // The reason is the validator's to require (CitationCorrectionReasonRule); a save that changed nothing is no correction.
        if (wasIssued && (detailsChanged || besideChanged || citation.LocationId != storedLocationId))
            citation.RecordCorrection(_modificationContext, request.CorrectionReason);

        await nibrsRefill.ApplyAsync(_dbContext, citation, _modificationContext, cancellationToken, chargeIdsToAdd, chargeIdsToRemove);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// The citation's own choices are what the page's pickers offer (1.25 slice C): the court and the offense's
    /// violation source, group and speed band are the agency's active picklist items, the vehicle's plate state too,
    /// the place and the court appearance's place are locations in the jurisdiction, and the officer's name record is
    /// a name in the jurisdiction with the record number given. A value left as it was is kept as it is.
    /// </summary>
    private async Task EnsureChoicesAsync(
        SaveCitationPageCommand request, Citation citation, Guid? storedCourtId, Guid? storedLocationId,
        Guid? storedViolationSourceTypeId, Guid? storedViolationGroupId, Guid? storedSpeedBandId, Guid? storedCourtAppearanceLocationId,
        Guid jurisdictionId, CancellationToken cancellationToken)
    {
        await NameProfileRules.EnsurePicklistItemAsync(
            _dbContext, _tenantProvider, PicklistTypes.Court, request.CourtId, storedCourtId, "court", cancellationToken);
        if (request.LocationId is { } locationId && locationId != storedLocationId)
            await EnsureLocationAsync(locationId, null, jurisdictionId, "Linked location not found.", cancellationToken);

        if (request.OffenseDetails is { } offense)
        {
            await NameProfileRules.EnsurePicklistItemAsync(_dbContext, _tenantProvider, PicklistTypes.ViolationSourceType,
                offense.ViolationSourceTypeId, storedViolationSourceTypeId, "violation source", cancellationToken);
            await NameProfileRules.EnsurePicklistItemAsync(_dbContext, _tenantProvider, PicklistTypes.ViolationGroup,
                offense.ViolationGroupId, storedViolationGroupId, "violation group", cancellationToken);
            await NameProfileRules.EnsurePicklistItemAsync(_dbContext, _tenantProvider, PicklistTypes.SpeedBand,
                offense.SpeedBandId, storedSpeedBandId, "speed band", cancellationToken);
            if (offense.CourtAppearanceLocationId is { } appearanceAt && appearanceAt != storedCourtAppearanceLocationId)
                await EnsureLocationAsync(appearanceAt, null, jurisdictionId, "The court appearance location was not found.", cancellationToken);
        }

        if (request.Vehicle is { } vehicle)
        {
            var storedPlateStateId = await _dbContext.CitationVehicles.AsNoTracking()
                .Where(v => v.CitationId == citation.Id).Select(v => v.PlateStateId).FirstOrDefaultAsync(cancellationToken);
            await NameProfileRules.EnsurePicklistItemAsync(_dbContext, _tenantProvider, PicklistTypes.State,
                vehicle.PlateStateId, storedPlateStateId, "plate state", cancellationToken);
        }

        if (request.OfficerProfile is { } officer)
        {
            var stored = await _dbContext.CitationOfficerProfiles.AsNoTracking()
                .Where(p => p.CitationId == citation.Id).Select(p => new { p.SourceNameId, p.SourceNameRecordNumber }).FirstOrDefaultAsync(cancellationToken);
            var recordNumber = CitationSupplementalDataWriter.OfficerRecordNumber(_dbContext, officer, stored?.SourceNameId, stored?.SourceNameRecordNumber);
            if (stored is null || stored.SourceNameId != officer.SourceNameId || stored.SourceNameRecordNumber != recordNumber)
            {
                if (officer.SourceNameId is not null && stored?.SourceNameId != officer.SourceNameId && !_dbContext.Access.CanReadNames)
                    throw new InvalidOperationException("The officer's name record was not found.");
                if (officer.SourceNameId is not { } officerNameId)
                {
                    // A record number that names no record would print as a reference to whichever name holds it.
                    if (recordNumber is not null)
                        throw new InvalidOperationException("The officer's name record number was sent without the name record.");
                }
                else if (!await _dbContext.Names.AsNoTracking().AnyAsync(
                        n => n.Id == officerNameId && n.JurisdictionId == jurisdictionId && (recordNumber == null || n.RecordNumber == recordNumber),
                        cancellationToken))
                    throw new InvalidOperationException("The officer's name record was not found.");
            }
        }
    }

    /// <summary>
    /// The defendant snapshot's picklist values are the agency's active choices, and its addresses are locations in
    /// the jurisdiction with their own record numbers, as the page's pickers fill them. A value the snapshot already
    /// holds is kept as it is, and so is one the linked name holds: the page's "Copy current Name" fills the snapshot
    /// from the name, which the jurisdiction's agencies share, so its values may be another agency's items or since
    /// deactivated, and the save copies them unchecked when no snapshot is sent.
    /// </summary>
    private async Task EnsureSnapshotChoicesAsync(NameSnapshotInput input, CitationNameSnapshot? stored, Name? name, Guid jurisdictionId, CancellationToken cancellationToken)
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

        // The name's own addresses are copied with it as its picklist values are, so they need no location.read.
        Guid?[] nameLocations = [name?.PrimaryLocationId, name?.SecondaryLocationId];
        await EnsureAddressAsync(input.PrimaryAddress, stored?.PrimaryLocationId, stored?.PrimaryLocationRecordNumber, "primary", nameLocations, jurisdictionId, cancellationToken);
        await EnsureAddressAsync(input.SecondaryAddress, stored?.SecondaryLocationId, stored?.SecondaryLocationRecordNumber, "secondary", nameLocations, jurisdictionId, cancellationToken);
    }

    /// <summary>
    /// An address's location and its record number, checked together whenever either differs from what the snapshot
    /// holds: a location in the jurisdiction with that record number, and no record number without a location.
    /// </summary>
    private async Task EnsureAddressAsync(
        NameSnapshotAddressDto? address, Guid? storedLocationId, long? storedRecordNumber, string which, Guid?[] nameLocations,
        Guid jurisdictionId, CancellationToken cancellationToken)
    {
        if (address is null || (address.LocationId == storedLocationId && address.LocationRecordNumber == storedRecordNumber))
            return;

        if (address.LocationId is { } locationId)
            await EnsureLocationAsync(locationId, address.LocationRecordNumber, jurisdictionId, $"The {which} address's location was not found.", cancellationToken,
                requireRead: !nameLocations.Contains(locationId));
        else if (address.LocationRecordNumber is not null)
            throw new InvalidOperationException($"The {which} address's location record number was sent without the location.");
    }

    /// <summary>
    /// A location in the jurisdiction, with <paramref name="recordNumber"/> when one is given, newly chosen by a user who
    /// may read locations (the page's location picker asks for that permission), unless <paramref name="requireRead"/> is
    /// false: an address the linked name itself holds, copied with it.
    /// </summary>
    private async Task EnsureLocationAsync(Guid locationId, long? recordNumber, Guid jurisdictionId, string message, CancellationToken cancellationToken,
        bool requireRead = true)
    {
        if ((requireRead && !_dbContext.Access.CanReadLocations) || !await _dbContext.Locations.AsNoTracking().AnyAsync(
                l => l.Id == locationId && l.JurisdictionId == jurisdictionId && (recordNumber == null || l.RecordNumber == recordNumber),
                cancellationToken))
            throw new InvalidOperationException(message);
    }

    /// <summary>The snapshot as the defendant was, without when and by whom it was last copied (a save always restamps that).</summary>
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
