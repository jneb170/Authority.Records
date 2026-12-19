using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Incidents.Commands.CreateIncident;

public sealed class CreateIncidentHandler : IRequestHandler<CreateIncidentCommand, long>
{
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

        // Auto-generate IncidentNum if the user left it blank (uses agency config or system default)
        if (string.IsNullOrWhiteSpace(details.IncidentNum))
        {
            var generated = await TryGenerateIncidentNumAsync(cancellationToken);
            details = details with { IncidentNum = generated };
        }

        // Post-MVP item 2: reported when the writer says, else the minute the report is started. To the minute, as the
        // screen enters and sends back times, so a report saved again unchanged does not seem to change it.
        var now = _time.GetUtcNow().UtcDateTime;
        var incident = _factory.Create(new CreateIncidentRequest
        {
            JurisdictionId = _tenantProvider.GetJurisdictionId(),
            AgencyId       = agencyId,
            Details        = details,
            TimeZone       = _agencyTimeZones?.GetTimeZone(agencyId),
            ReportedOnUtc  = request.ReportedOn ?? new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerMinute, DateTimeKind.Utc),
        });

        _dbContext.Incidents.Add(incident);
        if (_officers is not null)
            await _officers.NameCreatorAsync(_dbContext, incident, cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return incident.RecordNumber;
    }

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

        var config = await _dbContext.AgencyConfigurations
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.IncidentFormat, cancellationToken);

        var formatTemplate = config?.Value ?? ConfigurationKeys.DefaultIncidentFormat;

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

