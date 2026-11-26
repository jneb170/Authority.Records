using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// Report review (roadmap 1.1) for test agencies. The product default routes every incident report for approval,
/// so <c>OpenIncidentCommand</c> refuses a draft. A test about something else (cases, persons, charges, NIBRS)
/// that opens reports calls <see cref="OpenReportsWithoutReview"/> for its agencies once, after the database is
/// created: they then open reports directly, exactly as before 1.1. Review tests leave the default on
/// (<c>Review/IncidentReviewFlowTests</c>).
/// </summary>
public static class TestReportApproval
{
    public static void OpenReportsWithoutReview(AppDbContext db, Guid jurisdictionId, params Guid[] agencyIds)
    {
        foreach (var agencyId in agencyIds)
        {
            if (!db.AgencyConfigurations.Any(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.ReportApprovalRequired))
                db.AgencyConfigurations.Add(new AgencyConfiguration(jurisdictionId, agencyId, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None));
        }
        db.SaveChanges();
    }
}
