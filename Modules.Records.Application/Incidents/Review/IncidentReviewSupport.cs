using Modules.Records.Domain.Abstractions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Review;

/// <summary>
/// What the review commands and queries share (roadmap 1.1): the agency's review settings, the report's
/// authors and the NIBRS counts recorded with a submission.
/// </summary>
public static class IncidentReviewSupport
{
    /// <summary>
    /// The agency's review settings for <paramref name="reportType"/> (one of <see cref="ReportApprovalTypes"/>),
    /// read now through the settings catalog, with the defaults where a key is unset or invalid.
    /// </summary>
    public static async Task<ReportReviewPolicy> GetPolicyAsync(
        IApplicationDbContext db, Guid agencyId, string reportType, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        return new ReportReviewPolicy(
            ReportApprovalTypes.FromConfigValue(settings.Effective(ConfigurationKeys.ReportApprovalRequired)).Contains(reportType),
            // Separation of duties' author-approver rule (roadmap 1.3 PR 7c), listed over this setting.
            Roles.SeparationRules.IsOn(Roles.SeparationRules.AuthorApprover, settings) ? ReportApprovalModes.Supervisor : ReportApprovalModes.SelfApproval,
            ReportApprovalNibrsModes.FromConfigValue(settings.Effective(ConfigurationKeys.ReportApprovalNibrsErrors)),
            ReportAmendmentModes.FromConfigValue(settings.Effective(ConfigurationKeys.ReportAmendmentMode)));
    }

    /// <summary>
    /// Everyone who changed the report since its last approval (or ever, if it was never approved), as the
    /// save-time freeze records them. The incident adds its creator and pending submitter to make its authors
    /// (<see cref="Incident.AuthorsOf"/>). A report nobody created, a draft the interface engine started (roadmap 1G.0, D17), has the
    /// officer it was started for in the creator's place, once they have worked on it: they stay an author after an approval, whoever
    /// its reporting officer is by then.
    /// </summary>
    public static async Task<IReadOnlyCollection<Guid>> GetContributorsAsync(
        IApplicationDbContext db, Incident incident, CancellationToken cancellationToken)
    {
        var since = incident.ApprovedAtUtc;
        var startedFor = incident.CreatedBy != Guid.Empty ? null
            : await db.InterfaceRecordSources.AsNoTracking().Where(s => s.RecordId == incident.Id && s.MadeRecord)
                .Select(s => s.DraftedForUserId).FirstOrDefaultAsync(cancellationToken);
        var contributors = await db.IncidentContributors
            .AsNoTracking()
            .Where(c => c.IncidentId == incident.Id && (since == null || c.LastChangedAtUtc > since || c.UserId == startedFor))
            .Select(c => c.UserId)
            .ToListAsync(cancellationToken);
        return [.. contributors.Union(await ReportingOfficersAsync(db, incident, cancellationToken))];
    }

    /// <summary>
    /// The report's reporting officer (post-MVP item 1), who answers for it whoever typed it: one of its authors whatever
    /// they changed, so they may not decide its review and may ask for it to be reopened.
    /// </summary>
    private static Task<List<Guid>> ReportingOfficersAsync(IApplicationDbContext db, Incident incident, CancellationToken cancellationToken)
        => db.OfficersOfRecord.AsNoTracking()
            .Where(o => o.OwnerType == RestrictableRecordTypes.Incident && o.OwnerId == incident.Id
                        && o.Role == OfficerOfRecordRoles.Reporting && o.UserId != null)
            .Select(o => o.UserId!.Value)
            .ToListAsync(cancellationToken);

    /// <summary>
    /// Everyone who ever changed the report, whatever its approvals since: with its creator, the people who may ask for
    /// the closed report to be reopened (1.1 PR 8).
    /// </summary>
    public static async Task<IReadOnlyCollection<Guid>> GetAllContributorsAsync(
        IApplicationDbContext db, Incident incident, CancellationToken cancellationToken)
        => [.. (await db.IncidentContributors
                .AsNoTracking()
                .Where(c => c.IncidentId == incident.Id)
                .Select(c => c.UserId)
                .ToListAsync(cancellationToken))
            .Union(await ReportingOfficersAsync(db, incident, cancellationToken))];

    /// <summary>
    /// The FBI edits of the NIBRS check (#181) on the incident's segments, run against the agency's NIBRS context
    /// (state, ORI, cargo theft, the incident date) as the NIBRS page runs it: errors and warnings.
    /// </summary>
    public static async Task<(int Errors, int Warnings)> CountNibrsFindingsAsync(
        IApplicationDbContext db, Incident incident, CancellationToken cancellationToken)
    {
        var context = await IncidentNibrsContext.BuildAsync(db, incident, cancellationToken);
        var findings = NibrsIncidentCheck.Run(incident, context).ToList();
        return (findings.Count(f => f.Severity == NibrsFindingSeverity.Error),
                findings.Count(f => f.Severity == NibrsFindingSeverity.Warning));
    }

    /// <summary>The incident in the user's jurisdiction, tracked, or not found. The agency query filter keeps other agencies' out.</summary>
    public static async Task<Incident> LoadAsync(
        IApplicationDbContext db, ITenantProvider tenantProvider, Guid incidentId, CancellationToken cancellationToken)
        => await db.Incidents
               .FirstOrDefaultAsync(i => i.Id == incidentId && i.JurisdictionId == tenantProvider.GetJurisdictionId(), cancellationToken)
           ?? throw new InvalidOperationException("Incident not found.");
}
