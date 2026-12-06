using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Domain.Common;
using Modules.Records.Application.Common;
using Modules.Records.Application.Names.Merging;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Scopes;
using Modules.Records.Application.Arrests;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests.Commands.UpdateArrestDetails;

public sealed class UpdateArrestDetailsHandler : IRequestHandler<UpdateArrestDetailsCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly IAgencyTimeZoneProvider? _agencyTimeZones;
    private readonly ILocalTimeEntryPolicyProvider? _entryPolicies;

    public UpdateArrestDetailsHandler(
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

    public async Task Handle(UpdateArrestDetailsCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();

        var arrest = await _dbContext.Arrests
            .FirstOrDefaultAsync(a =>
                a.Id == request.ArrestId &&
                a.JurisdictionId == jurisdictionId,
                cancellationToken)
            ?? throw new InvalidOperationException("Arrest not found.");

        // Roadmap 1.2: the NIBRS arrestee fields follow this save's person, type and charges.
        var nibrsRefill = await NibrsArresteeRefill.CaptureAsync(_dbContext, arrest, cancellationToken);

        // A retired name resolves to the record it was merged into.
        var name = await ActiveNames.FindAsync(_dbContext, request.NameId, jurisdictionId, cancellationToken)
            ?? throw new InvalidOperationException("Linked name not found.");

        // A new primary incident must be one the user can read (roadmap 1.3); an unchanged one is kept, and a reader who
        // cannot read incidents, or may not see the one the arrest has (shown none on the arrest), keeps it
        // (ArrestPrimaryIncident).
        var (primaryIncidentId, primaryChosen) =
            await ArrestPrimaryIncident.ResolveAsync(_dbContext, arrest, request.PrimaryIncidentId, cancellationToken);
        if (primaryChosen && primaryIncidentId.HasValue)
        {
            var incidentExists = await _dbContext.Incidents
                .AsNoTracking()
                .WhereVisibleTo(_dbContext.Access)
                .AnyAsync(i => i.Id == primaryIncidentId.Value && i.JurisdictionId == jurisdictionId, cancellationToken);

            if (!incidentExists)
                throw new InvalidOperationException("Primary incident not found.");
            // A link names both records: arrest.write's scope must cover the incident chosen (roadmap 1.3, PR 5).
            await RecordScopeCheck.EnsureCoversAsync(
                _dbContext, Permissions.ArrestWrite, [RecordTarget.Incident(primaryIncidentId.Value)], cancellationToken);
        }

        arrest.SetLocation(request.LocationId, _modificationContext);
        var nameChanged = arrest.NameId != name.Id;
        var entryZone = EntryTimeZone.Resolve(request.EntryTimeZoneId, () => _agencyTimeZones?.GetTimeZone(arrest.AgencyId));
        var entered = !RecordTimeZone.IsSameWallClock(request.ArrestedAt, arrest.ArrestedAt, arrest.ArrestedAtUtc, arrest.ArrestedAtOffsetMinutes) || request.ArrestedAtChoice is not null
            ? EnteredRecordTime.Read(request.ArrestedAt, entryZone, request.ArrestedAtChoice, _entryPolicies, arrest.AgencyId, nameof(request.ArrestedAt))
            : null;
        arrest.UpdateDetails(name.Id, request.ArrestedAt, request.ArrestTypeId, request.ArrestNum, primaryIncidentId, _modificationContext,
            entryZone, entered);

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
                        _tenantProvider.GetUserId()));
            }
            else
            {
                ArrestNameSnapshotBuilder.UpdateFromInput(snapshot, name.Id, name.RecordNumber, request.AtTimeOfName, _tenantProvider.GetUserId());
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
                        _tenantProvider.GetUserId()));
            }
            else
            {
                ArrestNameSnapshotBuilder.RefreshFromName(
                    snapshot,
                    name,
                    snapshotLocations.PrimaryLocation,
                    snapshotLocations.SecondaryLocation,
                    _tenantProvider.GetUserId());
            }
        }

        await nibrsRefill.ApplyAsync(_dbContext, arrest, _modificationContext, cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
