using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents;

/// <summary>
/// Loads what <see cref="IncidentReportRequirements"/> checks (issue #123): the agency's
/// <see cref="ConfigurationKeys.IncidentRequiredFields"/> and the facts of one incident. The Open
/// and Close handlers refuse on it; the incident page asks the same question through
/// <see cref="Queries.GetIncidentReadiness.GetIncidentReadinessQuery"/>.
/// </summary>
public static class IncidentReportReadiness
{
    public static async Task<IReadOnlyList<string>> GetRequiredAsync(
        IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var value = await db.AgencyConfigurations
            .AsNoTracking()
            .Where(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.IncidentRequiredFields)
            .Select(c => c.Value)
            .FirstOrDefaultAsync(cancellationToken);

        return IncidentReportRequirements.FromSetting(value);
    }

    public static async Task<IncidentReportFacts> GetFactsAsync(
        IApplicationDbContext db, Incident incident, CancellationToken cancellationToken)
    {
        // Narratives are soft deleted, and the query filter hides deleted ones from the join.
        var writtenNarratives = await (
                from link in db.NarrativeLinks.AsNoTracking()
                where link.OwnerType == NarrativeOwnerTypes.Incident && link.OwnerId == incident.Id
                join narrative in db.Narratives.AsNoTracking() on link.NarrativeId equals narrative.Id
                select narrative.Content)
            .ToListAsync(cancellationToken);

        var chargeCount = await db.IncidentChargeLinks
            .AsNoTracking()
            .CountAsync(l => l.IncidentId == incident.Id, cancellationToken);

        return new IncidentReportFacts(
            HasOccurredOn: incident.OccurredOn.HasValue,
            HasLocation: incident.LocationId.HasValue,
            HasDescription: !string.IsNullOrWhiteSpace(incident.Description),
            WrittenNarrativeCount: writtenNarratives.Count(c => !string.IsNullOrWhiteSpace(c)),
            ChargeCount: chargeCount);
    }

    public static async Task<IReadOnlyList<string>> GetMissingAsync(
        IApplicationDbContext db, Incident incident, CancellationToken cancellationToken)
    {
        var required = await GetRequiredAsync(db, incident.AgencyId, cancellationToken);
        var facts = await GetFactsAsync(db, incident, cancellationToken);
        return IncidentReportRequirements.Missing(required, facts);
    }

    /// <summary>Throws a <c>DomainException</c> naming what is missing. <paramref name="action"/> is "open" or "close".</summary>
    public static async Task EnsureCompleteAsync(
        IApplicationDbContext db, Incident incident, string action, CancellationToken cancellationToken)
    {
        var required = await GetRequiredAsync(db, incident.AgencyId, cancellationToken);
        var facts = await GetFactsAsync(db, incident, cancellationToken);
        IncidentReportRequirements.EnsureComplete(required, facts, action);
    }
}
