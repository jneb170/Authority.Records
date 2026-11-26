using Modules.Records.Domain.Abstractions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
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
    private static readonly string[] Keys =
    [
        ConfigurationKeys.ReportApprovalRequired,
        ConfigurationKeys.ReportApprovalMode,
        ConfigurationKeys.ReportApprovalNibrsErrors,
    ];

    /// <summary>
    /// The agency's review settings for <paramref name="reportType"/> (one of <see cref="ReportApprovalTypes"/>),
    /// read now, with the defaults where a key is unset or invalid.
    /// </summary>
    public static async Task<ReportReviewPolicy> GetPolicyAsync(
        IApplicationDbContext db, Guid agencyId, string reportType, CancellationToken cancellationToken)
    {
        var values = await db.AgencyConfigurations
            .AsNoTracking()
            .Where(c => c.AgencyId == agencyId && Keys.Contains(c.Key))
            .Select(c => new { c.Key, c.Value })
            .ToListAsync(cancellationToken);

        string? ValueOf(string key) => values.FirstOrDefault(v => v.Key == key)?.Value;

        return new ReportReviewPolicy(
            ReportApprovalTypes.FromConfigValue(ValueOf(ConfigurationKeys.ReportApprovalRequired)).Contains(reportType),
            ReportApprovalModes.FromConfigValue(ValueOf(ConfigurationKeys.ReportApprovalMode)),
            ReportApprovalNibrsModes.FromConfigValue(ValueOf(ConfigurationKeys.ReportApprovalNibrsErrors)));
    }

    /// <summary>
    /// The report's authors: its creator, the submitter of the pending review, and everyone who changed it since
    /// its last approval (or ever, if it was never approved). None of them decides its review unless the agency
    /// allows self-approval.
    /// </summary>
    public static async Task<IReadOnlyCollection<Guid>> GetAuthorsAsync(
        IApplicationDbContext db, Incident incident, CancellationToken cancellationToken)
    {
        var since = incident.ApprovedAtUtc;
        var contributors = await db.IncidentContributors
            .AsNoTracking()
            .Where(c => c.IncidentId == incident.Id && (since == null || c.LastChangedAtUtc > since))
            .Select(c => c.UserId)
            .ToListAsync(cancellationToken);

        var authors = new HashSet<Guid>(contributors);
        if (incident.CreatedBy != Guid.Empty)
            authors.Add(incident.CreatedBy);
        if (incident.PendingReview is { } pending)
            authors.Add(pending.SubmittedByUserId);
        return authors;
    }

    /// <summary>The FBI edits of the NIBRS check (#181) on the incident's segments: errors and warnings.</summary>
    public static (int Errors, int Warnings) CountNibrsFindings(Incident incident)
    {
        var findings = NibrsIncidentCheck.Run(incident).ToList();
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
