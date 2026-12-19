using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

using Modules.Records.Application.Common.Scopes;

namespace Modules.Records.Application.Cases;

internal static class CaseCommandSupport
{
    /// <summary>
    /// Loads a case for change. The Agency and Jurisdiction query filters hide another agency's
    /// cases, so "not found" also covers "not yours"; so does a case on a deleted incident, for a user who may not see
    /// deleted incidents (roadmap 1.3, D30), and a case its user may not see (the Visibility filter, D17).
    /// </summary>
    /// <param name="notFound">The refusal's message. A command that reaches the case through one of its parts (a task, a
    /// filing, an activity entry) passes the part's own "not found", so a part of a case hidden from the user answers
    /// exactly as a part that does not exist.</param>
    public static async Task<Case> LoadAsync(
        IApplicationDbContext db, Guid caseId, CancellationToken cancellationToken, string notFound = "Case not found.")
    {
        var caseRecord = await db.Cases.FirstOrDefaultAsync(c => c.Id == caseId, cancellationToken);
        if (caseRecord is null || await CaseVisibility.IsHiddenAsDeletedAsync(db, caseRecord.IncidentId, cancellationToken))
            throw new InvalidOperationException(notFound);
        return caseRecord;
    }

    /// <summary>
    /// True when the user may act on <paramref name="caseRecord"/> as a supervisor: they hold <see cref="Permissions.CaseSupervise"/>
    /// at a scope that covers the case (roadmap 1.3, PR 5), so a supervisor's override reaches only as far as their grant.
    /// </summary>
    public static Task<bool> SupervisesAsync(IApplicationDbContext db, ICurrentUserContext currentUser, Case caseRecord, CancellationToken cancellationToken)
        => RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.CaseSupervise, RecordTarget.Case(caseRecord.Id), cancellationToken);

    /// <summary>
    /// Working a case (logging activity) is for its primary investigator, or a supervisor or
    /// admin on any case their <see cref="Permissions.CaseSupervise"/> reaches.
    /// </summary>
    public static async Task EnsureCanWorkAsync(
        IApplicationDbContext db, Case caseRecord, Guid userId, ICurrentUserContext currentUser, string action, CancellationToken cancellationToken)
    {
        if (await SupervisesAsync(db, currentUser, caseRecord, cancellationToken))
            return;
        if (caseRecord.PrimaryInvestigatorUserId != userId)
            throw new UnauthorizedAccessException($"Only the case's investigator or a supervisor can {action} this case.");
    }

    public static async Task EnsureAssigneeAsync(
        ICaseAssigneeDirectory directory, Guid userId, Guid agencyId, CancellationToken cancellationToken)
    {
        if (!await directory.CanHoldCasesAsync(userId, agencyId, cancellationToken))
            throw new InvalidOperationException(
                "That user can't hold cases. Choose an active investigator, officer or supervisor in this agency.");
    }

    public static async Task EnsureUnitAsync(
        IApplicationDbContext db, Guid? unitId, Guid agencyId, CancellationToken cancellationToken)
    {
        if (unitId is null)
            return;

        // Cases are routed to the agency's units (roadmap 1.3); the investigative unit picklist became units.
        var ok = await db.OrgUnits.AnyAsync(u =>
            u.Id == unitId &&
            u.AgencyId == agencyId &&
            u.IsActive, cancellationToken);
        if (!ok)
            throw new InvalidOperationException("Choose an active unit.");
    }

    /// <summary>The agency's <see cref="ConfigurationKeys.CaseIntakeMode"/>, or the default when unset or unknown.</summary>
    public static async Task<string> GetIntakeModeAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var value = await db.AgencyConfigurations
            .AsNoTracking()
            .Where(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.CaseIntakeMode)
            .Select(c => c.Value)
            .FirstOrDefaultAsync(cancellationToken);

        value = value?.Trim();
        return value is not null && CaseIntakeModes.All.Contains(value) ? value : CaseIntakeModes.Default;
    }

    /// <summary>The agency's <see cref="ConfigurationKeys.CaseStalledAfterDays"/> (1 to 365), or the default.</summary>
    public static async Task<int> GetStalledAfterDaysAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
        => (await GetClockAsync(db, agencyId, DateTime.UtcNow, cancellationToken)).StalledAfterDays;

    /// <summary>
    /// The agency settings every case queue measures against (no-activity threshold, progress-
    /// supplement interval, time zone for due dates), read in one query.
    /// </summary>
    public static async Task<CaseClock> GetClockAsync(
        IApplicationDbContext db, Guid agencyId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        string[] keys = [ConfigurationKeys.CaseStalledAfterDays, ConfigurationKeys.CaseSupplementIntervalDays, ConfigurationKeys.TimeZoneId, ConfigurationKeys.CaseFilingInCustodyDays];
        var values = await db.AgencyConfigurations
            .AsNoTracking()
            .Where(c => c.AgencyId == agencyId && keys.Contains(c.Key))
            .Select(c => new { c.Key, c.Value })
            .ToListAsync(cancellationToken);
        string? Value(string key) => values.FirstOrDefault(v => v.Key == key)?.Value?.Trim();

        var stalled = int.TryParse(Value(ConfigurationKeys.CaseStalledAfterDays), out var s) && s is >= 1 and <= 365
            ? s
            : ConfigurationKeys.DefaultCaseStalledAfterDays;
        var supplement = int.TryParse(Value(ConfigurationKeys.CaseSupplementIntervalDays), out var d) && d is >= 0 and <= 365
            ? d
            : ConfigurationKeys.DefaultCaseSupplementIntervalDays;

        var custody = int.TryParse(Value(ConfigurationKeys.CaseFilingInCustodyDays), out var c) && c is >= 0 and <= 30 ? c : ConfigurationKeys.DefaultCaseFilingInCustodyDays;

        return new CaseClock(nowUtc, AgencyTimeZone.FromConfigValue(Value(ConfigurationKeys.TimeZoneId)), stalled, supplement, custody);
    }

    /// <summary>
    /// Doing a task is for its assignee, the case's primary investigator, or a supervisor or admin.
    /// </summary>
    public static async Task EnsureCanDoTaskAsync(
        IApplicationDbContext db, Case caseRecord, CaseTask task, Guid userId, ICurrentUserContext currentUser, CancellationToken cancellationToken)
    {
        if (task.AssigneeUserId == userId || caseRecord.PrimaryInvestigatorUserId == userId ||
            await SupervisesAsync(db, currentUser, caseRecord, cancellationToken))
            return;
        throw new UnauthorizedAccessException("Only the person the task is for, the case's investigator or a supervisor can complete this task.");
    }

    /// <summary>
    /// Changing or cancelling a task is for whoever assigned it, the case's primary investigator,
    /// or a supervisor or admin. The assignee alone can't drop work they were given.
    /// </summary>
    public static async Task EnsureCanManageTaskAsync(
        IApplicationDbContext db, Case caseRecord, CaseTask task, Guid userId, ICurrentUserContext currentUser, string action,
        CancellationToken cancellationToken)
    {
        if (task.AssignedByUserId == userId || caseRecord.PrimaryInvestigatorUserId == userId ||
            await SupervisesAsync(db, currentUser, caseRecord, cancellationToken))
            return;
        throw new UnauthorizedAccessException($"Only whoever assigned the task, the case's investigator or a supervisor can {action} it.");
    }

    /// <summary>Checks <paramref name="typeCode"/> is an active <c>CaseActivityType</c> of the agency.</summary>
    public static async Task EnsureActivityTypeAsync(
        IApplicationDbContext db, Guid agencyId, string typeCode, string message, CancellationToken cancellationToken)
    {
        var known = await db.PicklistItems.AnyAsync(p =>
            p.AgencyId == agencyId &&
            p.PicklistType == PicklistTypes.CaseActivityType &&
            p.Value == typeCode &&
            p.IsActive, cancellationToken);
        if (!known)
            throw new InvalidOperationException(message);
    }

    /// <summary>
    /// Checks <paramref name="narrativeId"/>, when given, is a live narrative on the case's incident, chosen by a user who
    /// may read narratives (<c>records.read</c>), as the page's supplement picker asks (roadmap 1.3; 1.25 slice D: a
    /// client sends the id).
    /// </summary>
    public static async Task EnsureNarrativeOnIncidentAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Case caseRecord, Guid? narrativeId, CancellationToken cancellationToken)
    {
        if (narrativeId is not { } id || id == Guid.Empty)
            return;

        if (!currentUser.HasPermission(Permissions.RecordsRead))
            throw new InvalidOperationException("Link a supplement written on this case's incident.");
        // The supplements are the incident's: refused to a reader who sees only the case, before asking whether this one is.
        await CaseVisibility.EnsureIncidentSeenAsync(db, caseRecord.IncidentId, "Linking a supplement", cancellationToken);

        var onIncident = await db.NarrativeLinks.AnyAsync(l =>
            l.NarrativeId == id &&
            l.OwnerType == NarrativeOwnerTypes.Incident &&
            l.OwnerId == caseRecord.IncidentId, cancellationToken)
            && await db.Narratives.AnyAsync(n => n.Id == id, cancellationToken);
        if (!onIncident)
            throw new InvalidOperationException("Link a supplement written on this case's incident.");
    }

    public static DateTime AsUtc(DateTime value) => value.Kind == DateTimeKind.Unspecified
        ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
        : value.ToUniversalTime();

    /// <summary>
    /// Recording solvability factors is for the officer who wrote the report (who knows what the
    /// report holds), the case's primary investigator, or a supervisor or admin.
    /// </summary>
    public static async Task EnsureCanAssessSolvabilityAsync(
        IApplicationDbContext db, Case caseRecord, Guid userId, ICurrentUserContext currentUser, CancellationToken cancellationToken)
    {
        if (caseRecord.PrimaryInvestigatorUserId == userId || await SupervisesAsync(db, currentUser, caseRecord, cancellationToken))
            return;

        var reportedBy = await db.Incidents.AsNoTracking()
            .Where(i => i.Id == caseRecord.IncidentId)
            .Select(i => (Guid?)i.CreatedBy)
            .FirstOrDefaultAsync(cancellationToken);
        if (reportedBy == userId)
            return;

        throw new UnauthorizedAccessException(
            "Only the reporting officer, the case's investigator or a supervisor can record the solvability factors.");
    }

    /// <summary>The agency's solvability weights and threshold, read in one query.</summary>
    public static async Task<CaseScreeningSettings> GetScreeningSettingsAsync(
        IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        string[] keys = [ConfigurationKeys.CaseSolvabilityWeights, ConfigurationKeys.CaseSolvabilityThreshold];
        var values = await db.AgencyConfigurations
            .AsNoTracking()
            .Where(c => c.AgencyId == agencyId && keys.Contains(c.Key))
            .Select(c => new { c.Key, c.Value })
            .ToListAsync(cancellationToken);
        string? Value(string key) => values.FirstOrDefault(v => v.Key == key)?.Value?.Trim();

        var threshold = int.TryParse(Value(ConfigurationKeys.CaseSolvabilityThreshold), out var t) && t is >= 0 and <= 1000 ? t : ConfigurationKeys.DefaultCaseSolvabilityThreshold;
        return new CaseScreeningSettings(SolvabilityWeights.FromConfigValue(Value(ConfigurationKeys.CaseSolvabilityWeights)), threshold);
    }

    /// <summary>
    /// Whether the agency lets an investigator approve their own suspension or closure (<see cref="ConfigurationKeys.CaseClosureApproval"/>):
    /// separation of duties' closure-requester-approver rule off (roadmap 1.3 PR 7c, <see cref="Roles.SeparationRules"/>).
    /// </summary>
    public static async Task<bool> AllowsSelfApprovalAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var value = await db.AgencyConfigurations
            .AsNoTracking()
            .Where(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.CaseClosureApproval)
            .Select(c => c.Value)
            .FirstOrDefaultAsync(cancellationToken);
        return !Roles.SeparationRules.IsOn(Roles.SeparationRules.ClosureRequesterApprover, value);
    }

    /// <summary>
    /// Lists, counts and exports of cases are refused, not answered empty, to a user who cannot read cases (roadmap 1.3):
    /// a case is the follow-up of an incident and shows it, so it needs <see cref="Permissions.IncidentRead"/> as well as
    /// <see cref="Permissions.CaseRead"/>, as the case pages do. An empty list would say the agency has no cases. One case
    /// by its incident reads as not found instead (GetCaseByIncidentQuery).
    /// </summary>
    public static void EnsureCanReadCases(RecordAccess access)
    {
        if (!access.CanReadCases)
            throw new UnauthorizedAccessException(CannotReadCases);
    }

    public const string CannotReadCases =
        "Reading cases needs the permission to read incidents as well, because a case is the follow-up of an incident.";

    /// <summary>
    /// Whether a live arrest linked to the case's incident is reported as its arrestee, for "Cleared by arrest": a
    /// deleted arrest keeps its link but clears nothing (roadmap 1.3, D30), and an arrest linked only for context
    /// (<see cref="IncidentArrestLink.ReportAsArrestee"/> off) does not clear the incident in NIBRS (roadmap 1.2), so it
    /// does not let the case close "Cleared by arrest" either. Not filtered by the reader's read permission, so ask it
    /// only after <see cref="EnsureMayChooseClearedByArrest"/>: the answer is about arrests, which not every reader can
    /// see. An arrest hidden from the reader by a restriction (roadmap 1.3, D17) does not count for them: the answer is
    /// the one they would get were no arrest linked, so it says nothing of the hidden one, and a case is not cleared by
    /// an arrest its closer cannot see. Someone who can see it closes the case that way.
    /// </summary>
    public static Task<bool> HasLinkedArrestAsync(IApplicationDbContext db, Case caseRecord, CancellationToken cancellationToken)
        => LiveIncidentLinks.Arrests(db)
            .AnyAsync(l => l.IncidentId == caseRecord.IncidentId && l.ReportAsArrestee, cancellationToken);

    /// <summary>
    /// "Cleared by arrest" turns on whether an arrest is linked to the incident, so a user who cannot read arrests (the
    /// module switched off, or <see cref="Permissions.ArrestRead"/> not held, roadmap 1.3) cannot choose it, nor approve
    /// a closure that asks for it: whether it were accepted would tell them an arrest is linked. Refused before any link
    /// is looked at, with the same answer whether one is or not.
    /// </summary>
    /// <param name="approving">True when approving someone else's request rather than choosing the disposition.</param>
    public static void EnsureMayChooseClearedByArrest(IApplicationDbContext db, string? disposition, bool approving = false)
    {
        if (disposition != CaseDispositions.ClearedByArrest || db.Access.CanReadArrests)
            return;

        throw new UnauthorizedAccessException(approving
            ? "You cannot approve a closure as \"Cleared by arrest\": it depends on the incident's arrests, which you cannot see. "
              + "Return the request, or ask a supervisor who can see arrests to approve it."
            : "You cannot choose \"Cleared by arrest\": it depends on the incident's arrests, which you cannot see. "
              + "Choose another disposition, or ask someone who can see arrests.");
    }

    /// <summary>
    /// Suspending or closing in one step is for a supervisor or admin (who is then the approver), or
    /// for the case's own investigator where the agency allows self-approval. Anyone else working
    /// the case asks for approval instead. Whether a supervisor holding the case may approve their
    /// own is left to the aggregate.
    /// </summary>
    public static async Task EnsureCanEndInOneStepAsync(
        IApplicationDbContext db, Case caseRecord, Guid userId, ICurrentUserContext currentUser, bool selfApprovalAllowed, string action,
        CancellationToken cancellationToken)
    {
        if (await SupervisesAsync(db, currentUser, caseRecord, cancellationToken))
            return;
        if (caseRecord.PrimaryInvestigatorUserId != userId)
            throw new UnauthorizedAccessException($"Only the case's investigator or a supervisor can {action} this case.");
        if (!selfApprovalAllowed)
            throw new UnauthorizedAccessException($"A supervisor approves this. Ask for approval to {action} the case instead.");
    }

    /// <summary>Asking to suspend or close is for the case's primary investigator.</summary>
    public static void EnsureIsInvestigator(Case caseRecord, Guid userId, string action)
    {
        if (caseRecord.PrimaryInvestigatorUserId != userId)
            throw new UnauthorizedAccessException($"Only the case's investigator can ask to {action} it.");
    }

    public static Task<int> CountOpenTasksAsync(IApplicationDbContext db, Guid caseId, CancellationToken cancellationToken)
        => db.CaseTasks.CountAsync(t => t.CaseId == caseId && t.Status == CaseTaskStatus.Open, cancellationToken);

    /// <summary>
    /// Opens a case on <paramref name="incident"/> and adds it to the context (not saved). In
    /// "ReportingOfficer" intake the case starts assigned to the report's reporting officer (post-MVP item 1; its creator
    /// on a report from before officers were named) when that user can hold cases, so a small agency needs no second
    /// person; otherwise it waits in the queue.
    /// </summary>
    public static async Task<Case> OpenAsync(
        IApplicationDbContext db,
        ICaseAssigneeDirectory directory,
        Incident incident,
        Guid byUserId,
        string intakeMode,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var opened = CaseFactory.Open(incident, byUserId, nowUtc);

        if (intakeMode == CaseIntakeModes.ReportingOfficer)
        {
            var reportingOfficer = await db.OfficersOfRecord.AsNoTracking()
                .Where(o => o.OwnerType == RestrictableRecordTypes.Incident && o.OwnerId == incident.Id
                            && o.Role == OfficerOfRecordRoles.Reporting && o.UserId != null)
                .Select(o => o.UserId)
                .FirstOrDefaultAsync(cancellationToken) ?? incident.CreatedBy;
            if (reportingOfficer != Guid.Empty
                && await directory.CanHoldCasesAsync(reportingOfficer, incident.AgencyId, cancellationToken))
                opened.Assign(reportingOfficer, unitId: null, "Reporting officer keeps the case.", byUserId, nowUtc);
        }

        db.Cases.Add(opened);
        return opened;
    }
}
