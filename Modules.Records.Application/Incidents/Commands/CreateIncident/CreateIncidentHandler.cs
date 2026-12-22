using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Incidents.Commands.CreateIncident;

public sealed class CreateIncidentHandler : IRequestHandler<CreateIncidentCommand, long>
{
    /// <summary>The refusal of a call to start from that the user may not see, or that does not exist.</summary>
    public const string CallNotFound = "Call not found.";

    /// <summary>The refusal of a place the user may not read, or that does not exist.</summary>
    public const string LocationNotFound = "Linked location not found.";

    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IncidentFactory _factory;
    private readonly IAgencyTimeZoneProvider? _agencyTimeZones;
    private readonly TimeProvider _time;
    private readonly Application.Officers.OfficersOfRecordWriter? _officers;

    public CreateIncidentHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IncidentFactory factory,
        IAgencyTimeZoneProvider? agencyTimeZones = null,
        TimeProvider? time = null,
        Application.Officers.OfficersOfRecordWriter? officers = null)
    {
        // Post-MVP item 1: the creator is the new report's reporting officer. Hosts register it; a test that builds the
        // handler by hand without it creates a report with no officer named, as reports from before were.
        _officers = officers;
        _time = time ?? TimeProvider.System;
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _factory = factory;
        // #134: the agency zone, read on every save (no cache), which the incident keeps as its own.
        _agencyTimeZones = agencyTimeZones;
    }

    public async Task<long> Handle(CreateIncidentCommand request, CancellationToken cancellationToken)
    {
        var agencyId = _tenantProvider.GetAgencyId();
        if (agencyId == Guid.Empty)
            throw new InvalidOperationException("Select an active agency before creating an incident.");

        var details = request.Details;

        // Roadmap 1G.0, D12: a report started from a call for service. Found first, as its reader sees it, so a call the user
        // may not see (or another agency's) is not found and takes no number from the sequence.
        var call = request.FromCallId is { } callId
            ? await _dbContext.CallsForService.AsNoTracking().WhereVisibleTo(_dbContext.Access, _dbContext)
                  .FirstOrDefaultAsync(c => c.Id == callId, cancellationToken)
              ?? throw new InvalidOperationException(CallNotFound)
            : null;
        if (call is not null && string.IsNullOrWhiteSpace(details.CFSNum))
            details = details with { CFSNum = call.CallNumber };

        // A place is chosen from the index by someone who may read it, refused as not found, as on a citation.
        if (request.LocationId is { } locationId
            && (!_dbContext.Access.CanReadLocations
                || !await _dbContext.Locations.AsNoTracking().AnyAsync(
                    l => l.Id == locationId && l.JurisdictionId == _tenantProvider.GetJurisdictionId(), cancellationToken)))
            throw new InvalidOperationException(LocationNotFound);

        // Roadmap 1G.0, D15: before the number is taken, so an accept that is no longer the user's to finish takes none.
        var suggestion = request.AcceptsSuggestionId is { } suggestionId
            ? await SuggestionCompletion.MarkedAsync(_dbContext, suggestionId, _tenantProvider.GetUserId(), cancellationToken)
            : null;
        if (suggestion is not null && suggestion.CallId != call?.Id)
            throw new InvalidOperationException("A suggestion's report is started from its call.");

        // Auto-generate IncidentNum if the user left it blank (uses agency config or system default)
        if (string.IsNullOrWhiteSpace(details.IncidentNum))
        {
            var generated = await TryGenerateIncidentNumAsync(cancellationToken);
            details = details with { IncidentNum = generated };
        }

        // Post-MVP item 2: reported when the writer says, else the minute the report is started. To the minute, as the
        // screen enters and sends back times, so a report saved again unchanged does not seem to change it. One started from a
        // call was reported when dispatch received the call.
        var now = _time.GetUtcNow().UtcDateTime;
        var incident = _factory.Create(new CreateIncidentRequest
        {
            JurisdictionId = _tenantProvider.GetJurisdictionId(),
            AgencyId       = agencyId,
            Details        = details,
            TimeZone       = _agencyTimeZones?.GetTimeZone(agencyId),
            ReportedOnUtc  = request.ReportedOn ?? ToTheMinute(call is not null && call.CallReceivedUtc < now ? call.CallReceivedUtc : now),
            LocationId     = request.LocationId,
        });

        _dbContext.Incidents.Add(incident);
        if (_officers is not null)
            await _officers.NameCreatorAsync(_dbContext, incident, cancellationToken);
        // In the same save as the report: neither is kept without the other.
        if (call is not null)
            _dbContext.CallIncidentLinks.Add(new CallIncidentLink(call, incident, _tenantProvider.GetUserId(), now));
        if (suggestion is not null)
            SuggestionCompletion.Accept(_dbContext, suggestion, incident, [], _tenantProvider.GetUserId(), now);
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (call is not null)
        {
            // Deleted since it was read, by the agency's own period for calls: nothing of the report was kept.
            if (await _dbContext.CallsForService.AsNoTracking().AnyAsync(c => c.Id == call.Id, cancellationToken))
                throw;
            throw new InvalidOperationException(CallNotFound, ex);
        }

        return incident.RecordNumber;
    }

    private static DateTime ToTheMinute(DateTime utc) => new(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMinute, DateTimeKind.Utc);

    /// <summary>
    /// Atomically reserves the next sequence number using the agency's IncidentFormat configuration.
    /// Falls back to the system default format when no agency-specific format is configured.
    /// Always returns a value — never null.
    /// </summary>
    private async Task<string> TryGenerateIncidentNumAsync(CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        var now = _time.GetUtcNow().UtcDateTime;
        var year = now.Year;

        var settings = await AgencySettings.ReadAsync(_dbContext, agencyId, cancellationToken);
        var formatTemplate = settings.Effective(ConfigurationKeys.IncidentFormat)!;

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
                        c.CounterKey == ConfigurationKeys.IncidentFormat &&
                        c.Year == year, cancellationToken);
            }

            if (counter is null)
            {
                counter = new AgencySequenceCounter(jurisdictionId, agencyId, ConfigurationKeys.IncidentFormat, year);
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

        throw new InvalidOperationException("Could not generate a unique incident number after multiple attempts. Please try again.");
    }
}

