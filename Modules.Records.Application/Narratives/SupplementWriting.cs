using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Scopes;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Narratives;

/// <summary>
/// Who may write a supplement on an opened incident report, and change the ones they wrote (post-MVP item 3, "Decisions" in
/// <c>Documents/specs/supplements-from-the-incident.md</c>; the Records Administrator review's H1 and the Patrol review's
/// P13). The agency chooses with <see cref="ConfigurationKeys.SupplementWriting"/>, each choice taking in the ones before it:
/// <list type="number">
/// <item><see cref="SupplementWriters.Case"/>: those working the report's case, as the case page has always decided it: a
/// holder of <see cref="Permissions.CaseSupervise"/>, or its primary investigator with <see cref="Permissions.CaseWork"/>, each
/// at a scope that covers the case, while the case is open. Every choice keeps them.</item>
/// <item><see cref="SupplementWriters.Involved"/> (the default): also anyone who may edit the report
/// (<see cref="Permissions.IncidentWrite"/> at a scope that covers it), and the officers named on it (its reporting and
/// assisting officers) who write reports: they hold <see cref="Permissions.IncidentWrite"/>, at whatever scope. The default
/// Officer role holds it at own scope, which the backup officer's report does not fall under (an assisting officer holds no
/// grant, D21): naming them is what lets them add to it. Only the report's editors name its officers. An arrest's officers do
/// not count, even where the arrest is linked to the report: linking an arrest needs nothing of the report, so any writer of
/// arrests could name themselves into it (the security review of this item).</item>
/// <item><see cref="SupplementWriters.ReportWriters"/>: also anyone who holds <see cref="Permissions.IncidentWrite"/>.</item>
/// </list>
/// None of them reaches a report its writer cannot see: the command reads the report through the query filters first
/// (agency, restrictions, the read scope; <c>AgencyRecordAccess</c>), and the request's own permission
/// (<see cref="Permissions.RecordsWrite"/>) must still cover it (<c>RecordScopeBehavior</c>). Naming an officer gives them no
/// sight of a restricted report (D21 of roadmap 1.3, as the officers of record decided it); writing a supplement makes its
/// writer a contributor, who keeps sight of the report if it is restricted later (D21, D44), as writing any narrative does.
/// </summary>
internal static class SupplementWriting
{
    /// <summary>Why the user may write supplements on the report: the first of the agency's ways that admits them, or none.</summary>
    public enum Way
    {
        None,

        /// <summary>They work its case (every choice).</summary>
        Case,

        /// <summary>They may edit the report itself (Involved and above).</summary>
        EditsTheReport,

        /// <summary>They are named on it (reporting, assisting), and write reports (Involved and above).</summary>
        NamedOfficer,

        /// <summary>They write reports (ReportWriters only).</summary>
        WritesReports,
    }

    /// <summary>The agency's choice, as the application takes it (the default where it is unset or unknown).</summary>
    public static async Task<string> ChoiceAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        SupplementWriters.FromConfigValue(
            (await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).Effective(ConfigurationKeys.SupplementWriting));

    /// <summary>
    /// The way the user may write supplements on the incident, under its agency's choice (<paramref name="choice"/>), or
    /// <see cref="Way.None"/>. The incident's state is the caller's to check (<c>IncidentNarrativeRules</c>), and so is whether
    /// they can see it.
    /// </summary>
    public static async Task<Way> WayAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Guid userId, Guid incidentId, string choice,
        CancellationToken cancellationToken)
    {
        if (await WorksTheCaseAsync(db, currentUser, userId, incidentId, cancellationToken))
            return Way.Case;
        if (choice == SupplementWriters.Case || !currentUser.HasPermission(Permissions.IncidentWrite))
            return Way.None;
        if (await RecordScopeCheck.CoversAsync(db, Permissions.IncidentWrite, RecordTarget.Incident(incidentId), cancellationToken))
            return Way.EditsTheReport;
        if (await IsNamedOfficerAsync(db, userId, incidentId, cancellationToken))
            return Way.NamedOfficer;
        return choice == SupplementWriters.ReportWriters ? Way.WritesReports : Way.None;
    }

    /// <summary>What a user the agency's choice leaves out is told, in the choice's own words.</summary>
    public static string WhoMayWrite(string choice, RecordStatus status)
    {
        var closed = status == RecordStatus.Closed ? "This report is closed. " : string.Empty;
        return choice switch
        {
            SupplementWriters.ReportWriters => $"{closed}Supplements are written by those who write reports.",
            SupplementWriters.Involved => $"{closed}Supplements on this report are written by those working its case, those who may edit it, and the officers named on it.",
            _ => $"{closed}Supplements on this report are written by its case's primary investigator or a supervisor, while the case is open.",
        };
    }

    /// <summary>
    /// The refusal's code: <c>incident.supplement.case</c> where the agency keeps the case's rule, as before this item, so a
    /// client of that rule reads the same answer; <c>incident.supplement.writer</c> under the wider choices.
    /// </summary>
    public static string RefusalCode(string choice) =>
        choice == SupplementWriters.Case ? "incident.supplement.case" : "incident.supplement.writer";

    /// <summary>
    /// The caller works the incident's case, as the case page requires before it lets anyone write there: the case is not
    /// closed, and the caller holds <see cref="Permissions.CaseSupervise"/>, or is its primary investigator and holds
    /// <see cref="Permissions.CaseWork"/> (an agency can take case work from a role whose user is still assigned), each at a
    /// scope that covers the case (roadmap 1.3, PR 5).
    /// </summary>
    private static async Task<bool> WorksTheCaseAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Guid userId, Guid incidentId, CancellationToken cancellationToken)
    {
        if (!currentUser.HasPermission(Permissions.CaseSupervise) && !currentUser.HasPermission(Permissions.CaseWork))
            return false;

        var cases = await db.Cases
            .AsNoTracking()
            .Where(c => c.IncidentId == incidentId && c.Status != CaseStatus.Closed)
            .Select(c => new { c.Id, c.PrimaryInvestigatorUserId })
            .ToListAsync(cancellationToken);
        foreach (var openCase in cases)
        {
            if (await RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.CaseSupervise, RecordTarget.Case(openCase.Id), cancellationToken))
                return true;
            if (openCase.PrimaryInvestigatorUserId == userId
                && await RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.CaseWork, RecordTarget.Case(openCase.Id), cancellationToken))
                return true;
        }
        return false;
    }

    /// <summary>
    /// The user is an officer of record on the incident (its reporting or an assisting officer): an agency user named by their
    /// account, never an officer of another agency typed in by name. Read through the agency filter, as every officer row is.
    /// Only the incident's own rows count: those are written by its editors alone (<c>SaveIncidentPageHandler</c>, and
    /// <c>CreateIncidentHandler</c> for the creator of a new one), while an arrest is linked to it by any writer of the arrest.
    /// </summary>
    private static Task<bool> IsNamedOfficerAsync(IApplicationDbContext db, Guid userId, Guid incidentId, CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty)
            return Task.FromResult(false);
        return db.OfficersOfRecord.AsNoTracking().AnyAsync(o => o.UserId == userId
            && o.OwnerType == RestrictableRecordTypes.Incident && o.OwnerId == incidentId,
            cancellationToken);
    }
}
