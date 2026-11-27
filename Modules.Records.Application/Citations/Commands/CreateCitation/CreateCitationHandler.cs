using Modules.Records.Application.Incidents;
using Modules.Records.Application.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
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

    public CreateCitationHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IAgencyTimeZoneProvider? agencyTimeZones = null,
        ILocalTimeEntryPolicyProvider? entryPolicies = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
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

        var citationNum = string.IsNullOrWhiteSpace(request.CitationNum)
            ? await TryGenerateCitationNumAsync(cancellationToken)
            : request.CitationNum;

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

        var citation = entered is { } issuedAt
            ? new Citation(jurisdictionId, agencyId, request.Description, issuedAt, request.IssueTimeUnknown, citationNum)
            : new Citation(jurisdictionId, agencyId, request.Description, issuedAtLocal, citationNum);

        _dbContext.Citations.Add(citation);

        foreach (var incidentId in incidentIds)
            _dbContext.IncidentCitationLinks.Add(new IncidentCitationLink(jurisdictionId, incidentId, citation.Id, userId));

        await _dbContext.SaveChangesAsync(cancellationToken);

        return citation.RecordNumber;
    }

    private async Task<string> TryGenerateCitationNumAsync(CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        var now = DateTime.UtcNow;
        var year = now.Year;

        var config = await _dbContext.AgencyConfigurations
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.CitationFormat, cancellationToken);

        var formatTemplate = config?.Value ?? ConfigurationKeys.DefaultCitationFormat;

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
