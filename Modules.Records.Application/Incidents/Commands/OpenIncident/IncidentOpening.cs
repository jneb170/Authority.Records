using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Commands.OpenIncident;

/// <summary>
/// What follows a draft becoming part of the record, whether it is opened directly or by an approval
/// (roadmap 1.1): case intake in the same save, so an opened incident is never left without its case.
/// </summary>
internal static class IncidentOpening
{
    /// <summary>
    /// Opens the incident's case per the agency's <see cref="ConfigurationKeys.CaseIntakeMode"/>, unless it has
    /// one. In <see cref="CaseIntakeModes.ReportingOfficer"/> mode the case goes to the report's named reporting officer
    /// (its creator on a report from before officers were named), never to whoever opened or approved it. The caller saves.
    /// </summary>
    public static async Task StartCaseIntakeAsync(
        IApplicationDbContext db,
        ICaseAssigneeDirectory caseAssignees,
        Incident incident,
        Guid byUserId,
        CancellationToken cancellationToken)
    {
        var intakeMode = await CaseCommandSupport.GetIntakeModeAsync(db, incident.AgencyId, cancellationToken);
        var hasCase = await db.Cases.AnyAsync(c => c.IncidentId == incident.Id, cancellationToken);
        if (intakeMode != CaseIntakeModes.Manual && !hasCase)
        {
            await CaseCommandSupport.OpenAsync(
                db, caseAssignees, incident, byUserId, intakeMode, DateTime.UtcNow, cancellationToken);
        }
    }
}
