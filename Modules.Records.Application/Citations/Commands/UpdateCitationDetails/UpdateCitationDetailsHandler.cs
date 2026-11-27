using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Domain.Common;
using Modules.Records.Application.Common;
using Modules.Records.Application.Names.Merging;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Citations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Citations.Commands.UpdateCitationDetails;

public sealed class UpdateCitationDetailsHandler : IRequestHandler<UpdateCitationDetailsCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly IAgencyTimeZoneProvider? _agencyTimeZones;
    private readonly ILocalTimeEntryPolicyProvider? _entryPolicies;

    public UpdateCitationDetailsHandler(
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

    public async Task Handle(UpdateCitationDetailsCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();

        var citation = await _dbContext.Citations
            .FirstOrDefaultAsync(c =>
                c.Id == request.CitationId &&
                c.JurisdictionId == jurisdictionId,
                cancellationToken)
            ?? throw new InvalidOperationException("Citation not found.");

        // Roadmap 1.2: the NIBRS arrestee fields follow this save's person, type and charges.
        var nibrsRefill = await NibrsArresteeRefill.CaptureAsync(_dbContext, citation, cancellationToken);

        Name? name = null;
        if (request.DefendantNameId.HasValue)
        {
            // A retired name resolves to the record it was merged into.
            name = await ActiveNames.FindAsync(_dbContext, request.DefendantNameId.Value, jurisdictionId, cancellationToken)
                ?? throw new InvalidOperationException("Linked name not found.");
        }

        citation.SetLocation(request.LocationId, _modificationContext);
        var defendantNameId = name?.Id;
        var nameChanged = citation.DefendantNameId != defendantNameId;
        var entryZone = EntryTimeZone.Resolve(request.EntryTimeZoneId, () => _agencyTimeZones?.GetTimeZone(citation.AgencyId));
        var entered = !RecordTimeZone.IsSameWallClock(request.IssueDate, citation.IssueDate, citation.IssuedAtUtc, citation.IssuedAtOffsetMinutes) || request.IssueDateChoice is not null
            ? EnteredRecordTime.Read(request.IssueDate, entryZone, request.IssueDateChoice, _entryPolicies, citation.AgencyId, nameof(request.IssueDate))
            : null;
        citation.UpdateDetails(request.Description, request.IssueDate, request.CourtId, request.CitationNum, defendantNameId, _modificationContext,
            entryZone, enteredTime: entered);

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
                        _tenantProvider.GetUserId()));
            }
            else
            {
                CitationNameSnapshotBuilder.UpdateFromInput(snapshot, name?.Id, name?.RecordNumber, request.AtTimeOfName, _tenantProvider.GetUserId());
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
                        _tenantProvider.GetUserId()));
            }
            else
            {
                CitationNameSnapshotBuilder.RefreshFromName(
                    snapshot,
                    name,
                    snapshotLocations.PrimaryLocation,
                    snapshotLocations.SecondaryLocation,
                    _tenantProvider.GetUserId());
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

        await CitationSupplementalDataWriter.ApplyVehicleAsync(
            _dbContext,
            citation,
            request.Vehicle,
            cancellationToken);

        await nibrsRefill.ApplyAsync(_dbContext, citation, _modificationContext, cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
