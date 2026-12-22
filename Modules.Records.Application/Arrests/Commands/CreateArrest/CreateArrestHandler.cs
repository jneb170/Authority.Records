using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.Incidents;
using Modules.Records.Application.Common;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Application.Charges;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Application.Arrests.Commands.CreateArrest;

public sealed class CreateArrestHandler : IRequestHandler<CreateArrestCommand, long>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ArrestFactory _factory;
    private readonly IModificationContext _modificationContext;
    private readonly IAgencyTimeZoneProvider? _agencyTimeZones;
    private readonly ILocalTimeEntryPolicyProvider? _entryPolicies;
    private readonly Officers.OfficersOfRecordWriter? _officers;

    public CreateArrestHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        ArrestFactory factory,
        IModificationContext modificationContext,
        IAgencyTimeZoneProvider? agencyTimeZones = null,
        ILocalTimeEntryPolicyProvider? entryPolicies = null,
        Officers.OfficersOfRecordWriter? officers = null)
    {
        // Post-MVP item 1, PR 2: the creator is the new arrest's arresting officer. Hosts register it; a test that builds
        // the handler by hand without it creates an arrest with no officer named, as arrests from before were.
        _officers = officers;
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _factory = factory;
        _modificationContext = modificationContext;
        // #134: the agency zone, read on every save (no cache), which the arrest keeps as its own.
        _agencyTimeZones = agencyTimeZones;
        _entryPolicies = entryPolicies;
    }

    public async Task<long> Handle(CreateArrestCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        var userId = _tenantProvider.GetUserId();

        if (agencyId == Guid.Empty)
            throw new InvalidOperationException("Select an active agency before creating an arrest.");

        // Linking a name or a location needs its read permission, as linking an incident does (roadmap 1.3): the
        // page's pickers read them, and the create copies the name's details into the arrestee snapshot. Refused as
        // not found, so nothing is said about the record.
        if (!_dbContext.Access.CanReadNames)
            throw new InvalidOperationException("Linked name not found.");
        if (request.LocationId.HasValue && !_dbContext.Access.CanReadLocations)
            throw new InvalidOperationException("Linked location not found.");

        // A retired name resolves to the record it was merged into.
        var name = await ActiveNames.FindAsync(_dbContext, request.NameId, jurisdictionId, cancellationToken)
            ?? throw new InvalidOperationException("Linked name not found.");

        if (request.LocationId.HasValue)
        {
            var locationExists = await _dbContext.Locations
                .AsNoTracking()
                .AnyAsync(l => l.Id == request.LocationId.Value && l.JurisdictionId == jurisdictionId, cancellationToken);

            if (!locationExists)
                throw new InvalidOperationException("Linked location not found.");
        }

        Guid? primaryIncidentId = null;
        if (request.PrimaryIncidentId.HasValue)
        {
            primaryIncidentId = await _dbContext.Incidents
                .AsNoTracking()
                .WhereVisibleTo(_dbContext.Access)
                .Where(i => i.Id == request.PrimaryIncidentId.Value && i.JurisdictionId == jurisdictionId)
                .Select(i => (Guid?)i.Id)
                .FirstOrDefaultAsync(cancellationToken);

            if (!primaryIncidentId.HasValue)
                throw new InvalidOperationException("Primary incident not found.");
        }

        // #134: the time is read in the zone the screen showed, under the agency's policy, and the arrest keeps that
        // zone. A date entered with "time unknown" is midnight in the zone.
        var arrestedAtLocal = request.ArrestedAtTimeUnknown ? request.ArrestedAt.Date : request.ArrestedAt;
        var entered = EnteredRecordTime.Read(
            arrestedAtLocal,
            EntryTimeZone.Resolve(request.EntryTimeZoneId, () => _agencyTimeZones?.GetTimeZone(agencyId)),
            request.ArrestedAtTimeUnknown ? null : request.ArrestedAtChoice,
            _entryPolicies,
            agencyId,
            nameof(request.ArrestedAt));

        // 1.25 PR 8: the type and charges with the create. Each is checked as the arrest page's pickers offer it, and
        // before the arrest number is taken, so a refused create leaves no gap in the agency's numbers.
        if (request.ArrestTypeId is { } arrestTypeId)
            await NameProfileRules.EnsurePicklistItemAsync(
                _dbContext, _tenantProvider, PicklistTypes.ArrestType, arrestTypeId, null, "arrest type", cancellationToken);

        var chargeIds = request.ChargeIds?.Distinct().ToList() ?? [];
        await ChargeAvailability.EnsureLinkableToNewRecordAsync(
            _dbContext, jurisdictionId, agencyId, chargeIds, DateOnly.FromDateTime(arrestedAtLocal), "arrest", cancellationToken);

        var incidentRecordNumbers = request.IncidentRecordNumbers
            .Distinct()
            .ToList();

        var linkedIncidentIds = new HashSet<Guid>();

        if (incidentRecordNumbers.Count > 0)
        {
            var incidentIds = await _dbContext.Incidents
                .AsNoTracking()
                .WhereVisibleTo(_dbContext.Access)
                .Where(i => i.JurisdictionId == jurisdictionId && incidentRecordNumbers.Contains(i.RecordNumber))
                .Select(i => i.Id)
                .ToListAsync(cancellationToken);

            linkedIncidentIds.UnionWith(incidentIds);
        }

        if (primaryIncidentId.HasValue)
            linkedIncidentIds.Add(primaryIncidentId.Value);

        // Not to a voided or archived incident (1.25 PR 8), checked before the number is taken.
        await IncidentLinkRules.EnsureLinksMayChangeAsync(_dbContext, linkedIncidentIds, cancellationToken);

        // Refused before a number is taken.
        await StopRecords.EnsureMayAnswerAsync(_dbContext, agencyId, request.FromMotorVehicleStop, stored: null,
            InvolvementOwnerTypes.Arrest, recordId: null, cancellationToken);

        var arrestNum = string.IsNullOrWhiteSpace(request.ArrestNum)
            ? await TryGenerateArrestNumAsync(cancellationToken)
            : request.ArrestNum;

        var arrest = entered is { } arrestedAt
            ? _factory.Create(jurisdictionId, agencyId, name.Id, arrestedAt, request.ArrestedAtTimeUnknown, arrestNum, request.PrimaryIncidentId, request.ArrestTypeId)
            : _factory.Create(jurisdictionId, agencyId, name.Id, arrestedAtLocal, arrestNum, request.PrimaryIncidentId, arrestTypeId: request.ArrestTypeId);

        arrest.SetLocation(request.LocationId, _modificationContext);

        if (request.FromMotorVehicleStop is { } fromStop)
            arrest.AnswerFromMotorVehicleStop(fromStop, _modificationContext);

        _dbContext.Arrests.Add(arrest);

        var snapshotLocations = await ArrestNameSnapshotBuilder.LoadSnapshotLocationsAsync(_dbContext, name, cancellationToken);
        _dbContext.ArrestNameSnapshots.Add(
            ArrestNameSnapshotBuilder.CreateFromName(
                arrest,
                name,
                snapshotLocations.PrimaryLocation,
                snapshotLocations.SecondaryLocation,
                userId));

        foreach (var incidentId in linkedIncidentIds)
        {
            _dbContext.IncidentArrestLinks.Add(new IncidentArrestLink(jurisdictionId, incidentId, arrest.Id, userId));
        }

        foreach (var chargeId in chargeIds)
            _dbContext.ArrestChargeLinks.Add(new ArrestChargeLink(jurisdictionId, arrest.Id, chargeId, userId));

        if (_officers is not null)
            await _officers.NameCreatorAsync(_dbContext, arrest, cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return arrest.RecordNumber;
    }

    private async Task<string> TryGenerateArrestNumAsync(CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        var now = DateTime.UtcNow;
        var year = now.Year;

        var settings = await AgencySettings.ReadAsync(_dbContext, agencyId, cancellationToken);
        var formatTemplate = settings.Effective(ConfigurationKeys.ArrestFormat)!;

        AgencySequenceCounter? counter = null;

        const int maxRetries = 5;
        for (int attempt = 0; attempt < maxRetries; attempt++)
        {
            bool isNew = false;

            if (counter is null)
            {
                counter = await _dbContext.AgencySequenceCounters
                    .FirstOrDefaultAsync(c =>
                        c.JurisdictionId == jurisdictionId &&
                        c.AgencyId == agencyId &&
                        c.CounterKey == ConfigurationKeys.ArrestFormat &&
                        c.Year == year, cancellationToken);
            }

            if (counter is null)
            {
                counter = new AgencySequenceCounter(jurisdictionId, agencyId, ConfigurationKeys.ArrestFormat, year);
                _dbContext.AgencySequenceCounters.Add(counter);
                isNew = true;
            }

            var seq = counter.Increment();

            try
            {
                await _dbContext.SaveChangesAsync(cancellationToken);
                return IncidentNumFormatter.Format(formatTemplate, year, now.Month, now.Day, seq);
            }
            catch (DbUpdateConcurrencyException ex) when (!isNew)
            {
                await ex.Entries.Single().ReloadAsync(cancellationToken);
            }
            catch (DbUpdateException) when (isNew)
            {
                _dbContext.Detach(counter);
                counter = null;
            }
        }

        throw new InvalidOperationException("Could not generate a unique arrest number after multiple attempts. Please try again.");
    }
}
