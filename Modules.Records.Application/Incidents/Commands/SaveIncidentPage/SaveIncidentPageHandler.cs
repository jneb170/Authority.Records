using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.ValueObjects;
using Modules.Records.Application.Charges;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Commands.SaveIncidentPage;

public sealed class SaveIncidentPageHandler : IRequestHandler<SaveIncidentPageCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly IAgencyTimeZoneProvider? _agencyTimeZones;
    private readonly ICurrentUserContext _currentUser;
    private readonly Application.Officers.OfficersOfRecordWriter? _officers;
    private readonly TimeProvider _time;

    public SaveIncidentPageHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        ICurrentUserContext currentUser,
        IAgencyTimeZoneProvider? agencyTimeZones = null,
        Application.Officers.OfficersOfRecordWriter? officers = null,
        TimeProvider? time = null)
    {
        _officers = officers;
        _time = time ?? TimeProvider.System;
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _currentUser = currentUser;
        // #134: the agency zone, read on every save (no cache), for the UTC and zone columns.
        _agencyTimeZones = agencyTimeZones;
    }

    public async Task Handle(SaveIncidentPageCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var userId = _tenantProvider.GetUserId();

        var chargeIdsToAdd = NormalizeAdds(request.ChargeIdsToAdd, request.ChargeIdsToRemove);
        var chargeIdsToRemove = NormalizeRemoves(request.ChargeIdsToAdd, request.ChargeIdsToRemove);

        var incident = await _dbContext.Incidents
            .FirstOrDefaultAsync(i => i.Id == request.IncidentId && i.JurisdictionId == jurisdictionId, cancellationToken)
            ?? throw new InvalidOperationException("Incident not found.");

        // Victim pseudonyms (roadmap 1.27): a description shown with a victim's details replaced is kept as recorded when it
        // comes back as shown, and refused if changed; only a user who may see the victim's name changes it.
        var details = request.Details with
        {
            Description = await ScreenPseudonyms.TextToSaveAsync(
                _dbContext, _currentUser, [incident.Id], incident.Description, request.Details.Description,
                $"{nameof(request.Details)}.{nameof(IncidentDetails.Description)}", cancellationToken) ?? string.Empty,
        };

        // Roadmap 1G.0, D15: a suggestion this save accepts is the user's own running accept, or nothing is changed.
        var accepting = request.Suggestion is { Undo: false } step
            ? await SuggestionCompletion.MarkedAsync(_dbContext, step.SuggestionId, userId, cancellationToken)
            : null;
        var fieldsBefore = SuggestedFieldsOfReport.Of(incident);

        var conductBefore = ConductDates(incident.OccurredOn, incident.OccurredOnOffsetMinutes);
        var storedLocationId = incident.LocationId;
        incident.SetLocation(request.LocationId, _modificationContext);
        incident.UpdateDetails(
            details,
            request.OccurredOn,
            _modificationContext,
            EntryTimeZone.Resolve(request.OccurredOnTimeZoneId, () => _agencyTimeZones?.GetTimeZone(incident.AgencyId)),
            request.When);

        // 1.25 PR 5: a save made against an older version is refused, once the lock has been checked.
        incident.EnsureVersion(request.ExpectedVersion, "incident");

        // Undoing a suggestion puts back the place the report had, which its own handler looked up.
        await IncidentLocationRules.EnsureChoosableAsync(
            _dbContext, incident, storedLocationId, cancellationToken, chosenByUser: request.Suggestion is not { Undo: true });

        // Post-MVP item 1: the officers of record, under the same lock and version as the rest of the page.
        if (request.Officers is { } officers)
        {
            if (_officers is null)
                throw new InvalidOperationException("Naming officers of record needs the officers service.");
            // A new conduct date can make the report Juvenile once saved, so the officers are checked as if it might be. A
            // time the form sends back at its own precision (minutes) is no new date.
            await _officers.SetAsync(_dbContext, incident, officers, cancellationToken,
                mayBecomeJuvenile: !conductBefore.SequenceEqual(ConductDates(incident.OccurredOn, incident.OccurredOnOffsetMinutes)));
        }

        var chargesChanged = false;

        if (chargeIdsToRemove.Count > 0)
        {
            var linksToRemove = await _dbContext.IncidentChargeLinks
                .Where(l => l.IncidentId == request.IncidentId && chargeIdsToRemove.Contains(l.ChargeId))
                .ToListAsync(cancellationToken);

            foreach (var link in linksToRemove)
            {
                link.Unlink(userId);
                // An answer the entry page listed for the charge goes with it (4.13 entry by type, E13).
                incident.ForgetFilledAnswers(link.Id);
            }

            _dbContext.IncidentChargeLinks.RemoveRange(linksToRemove);
            chargesChanged |= linksToRemove.Count > 0;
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

            var existingLinks = await _dbContext.IncidentChargeLinks
                .Where(l => l.IncidentId == request.IncidentId && chargeIdsToAdd.Contains(l.ChargeId))
                .Select(l => new { l.Id, l.ChargeId })
                .ToListAsync(cancellationToken);
            var existingChargeIds = existingLinks.Select(l => l.ChargeId).ToHashSet();

            // Re-sending a charge that is already linked adds nothing, even one since retired; only a new link must be
            // to an active charge that follows the agency's state. One the report's type had put on is now the officer's
            // own choice, so the next change of type leaves it (4.13 entry by type, E10, E13).
            foreach (var link in existingLinks)
                incident.ForgetFilledAnswers(link.Id);
            var newCharges = charges.Where(c => !existingChargeIds.Contains(c.Id)).ToList();
            if (newCharges.Any(c => !c.IsActive))
                throw new InvalidOperationException("Only active charges can be linked.");

            await ChargeAvailability.EnsureOfferedAsync(_dbContext, _tenantProvider.GetAgencyId(), newCharges, cancellationToken);
            // Against the occurrence date this save sets (UpdateDetails ran above).
            await ChargeAvailability.EnsureInEffectAsync(_dbContext, incident, newCharges, cancellationToken);

            foreach (var chargeId in chargeIdsToAdd.Except(existingChargeIds))
            {
                _dbContext.IncidentChargeLinks.Add(
                    new IncidentChargeLink(jurisdictionId, request.IncidentId, chargeId, userId));
                chargesChanged = true;
            }
        }

        // The charges are saved with the incident, in their own table: changing them is a change to the incident.
        if (chargesChanged)
            incident.MarkContentChanged();

        // The suggestion's answer and the source of what it wrote are kept with the change, or neither is.
        if (accepting is not null)
            SuggestionCompletion.Accept(_dbContext, accepting, incident, fieldsBefore.ChangesTo(SuggestedFieldsOfReport.Of(incident)), userId, _time.GetUtcNow().UtcDateTime);
        else if (request.Suggestion is { Undo: true } undo)
            await SuggestionCompletion.UndoAsync(_dbContext, undo.SuggestionId, incident, userId, _time.GetUtcNow().UtcDateTime, cancellationToken);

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

    /// <summary>
    /// The dates the juvenile rule measures ages on, as <c>RecordRestrictionStamper.OccurrenceDates</c> takes them: the
    /// occurrence's date in the zone it was entered in when its offset is recorded, else its UTC date and the day before.
    /// </summary>
    private static DateTime[] ConductDates(DateTime? occurredUtc, short? offsetMinutes)
    {
        if (occurredUtc is not { } utc)
            return [];
        if (offsetMinutes is not { } offset)
            return [utc.Date, utc.Date.AddDays(-1)];
        var ticks = utc.Ticks + offset * TimeSpan.TicksPerMinute;
        return ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks ? [utc.Date] : [new DateTime(ticks).Date];
    }
}
