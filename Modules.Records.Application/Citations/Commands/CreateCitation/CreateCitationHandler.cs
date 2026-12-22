using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.Incidents;
using Modules.Records.Application.Charges;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Citations.Commands.CreateCitation;

public sealed class CreateCitationHandler : IRequestHandler<CreateCitationCommand, long>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IAgencyTimeZoneProvider? _agencyTimeZones;
    private readonly ILocalTimeEntryPolicyProvider? _entryPolicies;
    private readonly IModificationContext? _modificationContext;
    private readonly Officers.OfficersOfRecordWriter? _officers;

    public CreateCitationHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IAgencyTimeZoneProvider? agencyTimeZones = null,
        ILocalTimeEntryPolicyProvider? entryPolicies = null,
        IModificationContext? modificationContext = null,
        Officers.OfficersOfRecordWriter? officers = null)
    {
        // Post-MVP item 1, PR 2: the issuing officer filled from the creator's account. A test that builds the handler by
        // hand without it creates a citation with no officer, as before.
        _officers = officers;
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        // #134: the agency zone, read on every save (no cache), which the citation keeps as its own.
        _agencyTimeZones = agencyTimeZones;
        _entryPolicies = entryPolicies;
    }

    public async Task<long> Handle(CreateCitationCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        var userId = _tenantProvider.GetUserId();

        if (agencyId == Guid.Empty)
            throw new InvalidOperationException("Select an active agency before creating a citation.");

        // The incidents to link, found before a citation number is taken: a link to a voided or archived incident is
        // refused (the conductor's ruling, 1.25 PR 8's IncidentLinkRules), so that refusal uses no number. (Refusals made
        // at the final save, such as a pending review, still come after the counter's.)
        var incidentRecordNumbers = request.IncidentRecordNumbers
            .Distinct()
            .ToList();
        List<Guid> incidentIds = [];
        if (incidentRecordNumbers.Count > 0)
        {
            incidentIds = (await _dbContext.Incidents
                .AsNoTracking()
                .WhereVisibleTo(_dbContext.Access)
                .Where(i => i.JurisdictionId == jurisdictionId && incidentRecordNumbers.Contains(i.RecordNumber))
                .Select(i => i.Id)
                .ToListAsync(cancellationToken))
                .Distinct()
                .ToList();
            await IncidentLinkRules.EnsureLinksMayChangeAsync(_dbContext, incidentIds, cancellationToken);
        }

        // #134: the time is read in the zone the screen showed, under the agency's policy, and the citation keeps that
        // zone. A date entered with "time unknown" is midnight in the zone.
        var issuedAtLocal = request.IssueTimeUnknown ? request.IssueDate.Date : request.IssueDate;
        var entered = EnteredRecordTime.Read(
            issuedAtLocal,
            EntryTimeZone.Resolve(request.EntryTimeZoneId, () => _agencyTimeZones?.GetTimeZone(agencyId)),
            request.IssueTimeUnknown ? null : request.IssueDateChoice,
            _entryPolicies,
            agencyId,
            nameof(request.IssueDate));

        // The defendant, place, court and charges are checked as the save checks them, before the number is taken, so a
        // refused create leaves no gap in the agency's numbers. Linking a name or a location needs its read permission
        // (roadmap 1.3), refused as not found so nothing is said about the record.
        Name? defendant = null;
        if (request.DefendantNameId is { } defendantNameId)
        {
            if (!_dbContext.Access.CanReadNames)
                throw new InvalidOperationException("Linked name not found.");
            // A retired name resolves to the record it was merged into.
            defendant = await ActiveNames.FindAsync(_dbContext, defendantNameId, jurisdictionId, cancellationToken)
                ?? throw new InvalidOperationException("Linked name not found.");
        }

        if (request.LocationId is { } locationId)
        {
            if (!_dbContext.Access.CanReadLocations
                || !await _dbContext.Locations.AsNoTracking().AnyAsync(l => l.Id == locationId && l.JurisdictionId == jurisdictionId, cancellationToken))
                throw new InvalidOperationException("Linked location not found.");
        }

        await NameProfileRules.EnsurePicklistItemAsync(
            _dbContext, _tenantProvider, PicklistTypes.Court, request.CourtId, null, "court", cancellationToken);

        // Active charges of the agency's catalog, offered to it, citation-eligible and in effect on the citation's date.
        var chargeIds = request.ChargeIds?.Distinct().ToList() ?? [];
        await ChargeAvailability.EnsureLinkableToNewRecordAsync(
            _dbContext, jurisdictionId, agencyId, chargeIds, DateOnly.FromDateTime(issuedAtLocal), "citation", cancellationToken);
        if (chargeIds.Count > 0 && await _dbContext.Charges.AsNoTracking().AnyAsync(c => chargeIds.Contains(c.Id) && !c.IsCitationEligible, cancellationToken))
            throw new InvalidOperationException("This charge is not eligible for citation use.");

        // Refused before a number is taken.
        await StopRecords.EnsureMayAnswerAsync(_dbContext, agencyId, request.FromMotorVehicleStop, stored: null,
            InvolvementOwnerTypes.Citation, recordId: null, cancellationToken);

        var citationNum = string.IsNullOrWhiteSpace(request.CitationNum)
            ? await TryGenerateCitationNumAsync(cancellationToken)
            : request.CitationNum;

        var citation = entered is { } issuedAt
            ? new Citation(jurisdictionId, agencyId, request.Description, issuedAt, request.IssueTimeUnknown, citationNum)
            : new Citation(jurisdictionId, agencyId, request.Description, issuedAtLocal, citationNum);

        if (request.FromMotorVehicleStop is { } fromStop)
            citation.AnswerFromMotorVehicleStop(fromStop, _modificationContext ?? new UserModificationContext(userId));

        _dbContext.Citations.Add(citation);

        foreach (var incidentId in incidentIds)
            _dbContext.IncidentCitationLinks.Add(new IncidentCitationLink(jurisdictionId, incidentId, citation.Id, userId));

        if (defendant is not null || request.CourtId is not null || request.LocationId is not null || chargeIds.Count > 0)
        {
            var context = _modificationContext ?? new UserModificationContext(userId);
            // Roadmap 1.2: the NIBRS arrestee fields take what the person and the charges suggest, as the page's first
            // save would fill them.
            var nibrsRefill = await NibrsArresteeRefill.CaptureAsync(_dbContext, citation, cancellationToken);

            // The place first: the details event carries it to the read model. The issue time is unchanged, so the
            // citation keeps the time and zone just read.
            if (request.LocationId is not null)
                citation.SetLocation(request.LocationId, context);
            citation.UpdateDetails(request.Description, citation.IssueDate, request.CourtId, citationNum, defendant?.Id, context);

            if (defendant is not null)
            {
                var snapshotLocations = await CitationNameSnapshotBuilder.LoadSnapshotLocationsAsync(_dbContext, defendant, cancellationToken);
                _dbContext.CitationNameSnapshots.Add(CitationNameSnapshotBuilder.CreateFromName(
                    citation, defendant, snapshotLocations.PrimaryLocation, snapshotLocations.SecondaryLocation, userId));
            }

            foreach (var chargeId in chargeIds)
                _dbContext.CitationChargeLinks.Add(new CitationChargeLink(jurisdictionId, citation.Id, chargeId, userId));

            await nibrsRefill.ApplyAsync(_dbContext, citation, context, cancellationToken, chargeIds);
        }

        // Post-MVP item 1, PR 2 (the Patrol review's P23): the officer who issues it is, to start with, the user creating it,
        // by their account's name and their badge in the agency, rather than typed on every ticket. Title and unit stay
        // typed, and every field stays editable, for a citation written on another officer's behalf.
        if (_officers is not null && await _officers.IssuingOfficerAsync(_dbContext, agencyId, cancellationToken) is { } officer)
            _dbContext.CitationOfficerProfiles.Add(new CitationOfficerProfile(jurisdictionId, agencyId, citation.Id,
                sourceNameId: null, sourceNameRecordNumber: null, officer.Name.Length > 250 ? officer.Name[..250].TrimEnd() : officer.Name,
                title: null, officer.BadgeNumber, unitNumber: null));

        await _dbContext.SaveChangesAsync(cancellationToken);

        return citation.RecordNumber;
    }

    private async Task<string> TryGenerateCitationNumAsync(CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        var now = DateTime.UtcNow;
        var year = now.Year;

        var settings = await AgencySettings.ReadAsync(_dbContext, agencyId, cancellationToken);
        var formatTemplate = settings.Effective(ConfigurationKeys.CitationFormat)!;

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
                        c.CounterKey == ConfigurationKeys.CitationFormat &&
                        c.Year == year, cancellationToken);
            }

            if (counter is null)
            {
                counter = new AgencySequenceCounter(jurisdictionId, agencyId, ConfigurationKeys.CitationFormat, year);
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

        throw new InvalidOperationException("Could not generate a unique citation number after multiple attempts. Please try again.");
    }
}
