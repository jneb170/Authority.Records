using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Incidents.FamilyViolence;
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
        IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        RequiredBy(await AgencySettings.ReadAsync(db, agencyId, cancellationToken));

    private static IReadOnlyList<string> RequiredBy(AgencySettings settings) =>
        IncidentReportRequirements.FromSetting(settings.Effective(ConfigurationKeys.IncidentRequiredFields), settings.State);

    private static async Task<(IReadOnlyList<string> Required, IncidentReportFacts Facts)> ReadAsync(
        IApplicationDbContext db, Incident incident, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, incident.AgencyId, cancellationToken);
        var required = RequiredBy(settings);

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

        return (required, new IncidentReportFacts(
            HasOccurredOn: incident.OccurredOn.HasValue,
            HasLocation: incident.LocationId.HasValue,
            HasDescription: !string.IsNullOrWhiteSpace(incident.Description),
            WrittenNarrativeCount: writtenNarratives.Count(c => !string.IsNullOrWhiteSpace(c)),
            ChargeCount: chargeCount,
            // Read only for an agency that asks for it: the section is a record of its own.
            FamilyViolenceIncomplete: required.Contains(IncidentReportRequirements.FamilyViolence)
                && await FamilyViolenceSections.IsIncompleteAsync(db, incident, settings, cancellationToken)));
    }

    public static async Task<IReadOnlyList<string>> GetMissingAsync(
        IApplicationDbContext db, Incident incident, CancellationToken cancellationToken)
    {
        var (required, facts) = await ReadAsync(db, incident, cancellationToken);
        return IncidentReportRequirements.Missing(required, facts);
    }

    /// <summary>Throws a <c>DomainException</c> naming what is missing. <paramref name="action"/> is "open" or "close".</summary>
    public static async Task EnsureCompleteAsync(
        IApplicationDbContext db, Incident incident, string action, CancellationToken cancellationToken)
    {
        var (required, facts) = await ReadAsync(db, incident, cancellationToken);
        IncidentReportRequirements.EnsureComplete(required, facts, action);
    }
}
