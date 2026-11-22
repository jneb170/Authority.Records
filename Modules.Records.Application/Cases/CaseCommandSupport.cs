using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Application.Cases;

internal static class CaseCommandSupport
{
    /// <summary>
    /// Loads a case for change. The Agency and Jurisdiction query filters hide another agency's
    /// cases, so "not found" also covers "not yours".
    /// </summary>
    public static async Task<Case> LoadAsync(IApplicationDbContext db, Guid caseId, CancellationToken cancellationToken)
        => await db.Cases.FirstOrDefaultAsync(c => c.Id == caseId, cancellationToken)
           ?? throw new InvalidOperationException("Case not found.");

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

        var ok = await db.PicklistItems.AnyAsync(p =>
            p.Id == unitId &&
            p.AgencyId == agencyId &&
            p.PicklistType == PicklistTypes.InvestigativeUnit &&
            p.IsActive, cancellationToken);
        if (!ok)
            throw new InvalidOperationException("Choose an active investigative unit.");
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

    /// <summary>
    /// Opens a case on <paramref name="incident"/> and adds it to the context (not saved). In
    /// "ReportingOfficer" intake the case starts assigned to the report's author when that user
    /// can hold cases, so a small agency needs no second person; otherwise it waits in the queue.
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

        if (intakeMode == CaseIntakeModes.ReportingOfficer &&
            incident.CreatedBy != Guid.Empty &&
            await directory.CanHoldCasesAsync(incident.CreatedBy, incident.AgencyId, cancellationToken))
        {
            opened.Assign(incident.CreatedBy, unitId: null, "Reporting officer keeps the case.", byUserId, nowUtc);
        }

        db.Cases.Add(opened);
        return opened;
    }
}
