using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Domain.Common;
using Modules.Records.Application.Names.Merging;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Charges;
using Modules.Records.Application.Citations;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Citations.Commands.SaveCitationPage;

public sealed class SaveCitationPageHandler : IRequestHandler<SaveCitationPageCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly IAgencyTimeZoneProvider? _agencyTimeZones;
    private readonly ILocalTimeEntryPolicyProvider? _entryPolicies;

    public SaveCitationPageHandler(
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

        // A reader who cannot read incidents (roadmap 1.3) is shown none on the citation, so asking to change its
        // incident links is refused.
        if (!_dbContext.Access.CanReadIncidents && (incidentIdsToAdd.Count > 0 || incidentIdsToRemove.Count > 0))
            throw new InvalidOperationException("One or more linked incidents were not found.");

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
        var storedCourtAppearance = await _dbContext.CitationOffenseDetails
            .AsNoTracking()
            .Where(d => d.CitationId == citation.Id)
            .Select(d => d.CourtAppearanceDateTime)
            .FirstOrDefaultAsync(cancellationToken);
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
        var entered = !RecordTimeZone.IsSameWallClock(request.IssueDate, citation.IssueDate, citation.IssuedAtUtc, citation.IssuedAtOffsetMinutes) || request.IssueDateChoice is not null
            ? EnteredRecordTime.Read(request.IssueDate, entryZone, request.IssueDateChoice, _entryPolicies, citation.AgencyId, nameof(request.IssueDate))
            : null;
        citation.UpdateDetails(
            request.Description,
            request.IssueDate,
            request.CourtId,
            request.CitationNum,
            defendantNameId,
            _modificationContext,
            entryZone,
            courtAppearanceTimeEntered,
            entered);

        var snapshot = await _dbContext.CitationNameSnapshots
            .FirstOrDefaultAsync(s => s.CitationId == citation.Id && s.JurisdictionId == jurisdictionId, cancellationToken);

        if (request.AtTimeOfName is not null)
        {
            if (snapshot is null)
            {
                _dbContext.CitationNameSnapshots.Add(
                    CitationNameSnapshotBuilder.CreateFromInput(
                        citation,
                        name?.Id,
                        name?.RecordNumber,
                        request.AtTimeOfName,
                        userId));
            }
            else
            {
                CitationNameSnapshotBuilder.UpdateFromInput(snapshot, name?.Id, name?.RecordNumber, request.AtTimeOfName, userId);
            }
        }
        else if (name is not null && (nameChanged || snapshot is null))
        {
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
        }

        await CitationSupplementalDataWriter.ApplyOfficerProfileAsync(
            _dbContext,
            citation,
            request.OfficerProfile,
            cancellationToken);

        await CitationSupplementalDataWriter.ApplyTexasDetailsAsync(
            _dbContext,
            citation,
            request.TexasDetails,
            cancellationToken);

        await CitationSupplementalDataWriter.ApplyOffenseDetailsAsync(
            _dbContext,
            citation,
            request.OffenseDetails,
            previousCourtAppearanceZone,
            cancellationToken);

        await CitationSupplementalDataWriter.ApplyViolationFlagsAsync(
            _dbContext,
            citation,
            request.ViolationFlags,
            cancellationToken);

        await CitationSupplementalDataWriter.ApplyVehicleAsync(
            _dbContext,
            citation,
            request.Vehicle,
            cancellationToken);

        if (incidentIdsToRemove.Count > 0)
        {
            var linksToRemove = await _dbContext.IncidentCitationLinks
                .Where(l => l.CitationId == request.CitationId && incidentIdsToRemove.Contains(l.IncidentId))
                .ToListAsync(cancellationToken);

            foreach (var link in linksToRemove)
            {
                link.Unlink(userId);
            }

            _dbContext.IncidentCitationLinks.RemoveRange(linksToRemove);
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

            foreach (var incidentId in incidentIdsToAdd.Except(existingIncidentIds))
            {
                _dbContext.IncidentCitationLinks.Add(
                    new IncidentCitationLink(jurisdictionId, incidentId, request.CitationId, userId));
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
            if (newCharges.Any(c => !c.IsActive))
                throw new InvalidOperationException("Only active charges can be linked.");

            if (newCharges.Any(c => !c.IsCitationEligible))
                throw new InvalidOperationException("This charge is not eligible for citation use.");

            await ChargeAvailability.EnsureOfferedAsync(_dbContext, _tenantProvider.GetAgencyId(), newCharges, cancellationToken);

            foreach (var chargeId in chargeIdsToAdd.Except(existingChargeIds))
            {
                _dbContext.CitationChargeLinks.Add(
                    new CitationChargeLink(jurisdictionId, request.CitationId, chargeId, userId));
            }
        }

        await nibrsRefill.ApplyAsync(_dbContext, citation, _modificationContext, cancellationToken, chargeIdsToAdd, chargeIdsToRemove);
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
