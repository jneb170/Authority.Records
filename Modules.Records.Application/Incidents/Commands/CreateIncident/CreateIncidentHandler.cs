using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Numbering;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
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

        // Roadmap 4.13, entry by type (E5): the type the report begins from, one of this agency that is on. Found before the
        // number is taken, so another agency's (not found) or one switched off (refused) takes none from the sequence.
        var entryType = request.EntryTypeId is { } entryTypeId
            ? await _dbContext.ReportEntryTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == entryTypeId && t.AgencyId == agencyId, cancellationToken)
              ?? throw EntryTypes.EntryTypeRules.NotFound()
            : null;
        if (entryType is { IsActive: false })
            throw Modules.Records.Domain.Entities.Incident.EntryTypeOff(entryType);

        // Auto-generate IncidentNum if the user left it blank (uses agency config or system default)
        await RecordNumbers.EnsureFreeAsync(_dbContext, _tenantProvider.GetJurisdictionId(), agencyId, InvolvementOwnerTypes.Incident,
            details.IncidentNum, stored: null, recordId: null, $"{nameof(request.Details)}.{nameof(details.IncidentNum)}", cancellationToken);
        if (string.IsNullOrWhiteSpace(details.IncidentNum))
        {
            var generated = await RecordNumbers.TakeNextAsync(
                _dbContext, _tenantProvider.GetJurisdictionId(), agencyId, InvolvementOwnerTypes.Incident, _time.GetUtcNow().UtcDateTime, cancellationToken);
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
            ReportedOnUtc  = request.ReportedOn ?? (call is not null ? ReportedWithCall(call, now) : SuggestedValues.ToTheMinute(now)),
            LocationId     = request.LocationId,
            EntryType      = entryType,
        });

        // Roadmap 4.13, E22: the one request that saves a whole report leaves its key and digest, in this save.
        if (request.StartedBy is { } start)
            incident.StartedBy(start.Key, start.Digest);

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

    /// <summary>When a report started from <paramref name="call"/> was reported: the minute dispatch received the call, never later than now.</summary>
    internal static DateTime ReportedWithCall(CallForService call, DateTime nowUtc) =>
        SuggestedValues.ToTheMinute(call.CallReceivedUtc < nowUtc ? call.CallReceivedUtc : nowUtc);
}
