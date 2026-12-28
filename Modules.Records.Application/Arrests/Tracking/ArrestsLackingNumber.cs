using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests.Tracking;

/// <summary>
/// "Tracking number missing" (post-MVP item 5): an arrest with a charge the arresting agency reports to the state, and no state
/// tracking number yet. Asked only in an agency with days to report an arrest (<see cref="ConfigurationKeys.ArrestReportDays"/>: by
/// default only where the state's law sets them, as Texas does). The charges reported are a felony, a misdemeanor that may
/// confine, and a fine-only misdemeanor that involves family violence (Texas: CCP art. 66.252(b)); one whose class is not recorded
/// counts, since nothing says that it is fine-only. It says nothing about which charge, so it needs no more than the arrest's own
/// read. An archived arrest takes no numbers any more, so it is not asked for one.
/// </summary>
internal static class ArrestsLackingNumber
{
    private const string Felony = "felony";
    private const string Misdemeanor = "misdemeanor";
    private const string FineOnlyClass = "class c";

    /// <summary>The active agency's arrests that lack the number, for a list's filter: hidden and deleted ones are the list's to leave out.</summary>
    public static async Task<IQueryable<Guid>> QueryAsync(IApplicationDbContext db, CancellationToken cancellationToken)
    {
        var agencyId = db.Access.AgencyId;
        var asked = agencyId != Guid.Empty && IsAsked(await AgencySettings.ReadAsync(db, agencyId, cancellationToken));
        return Lacking(db).Where(a => asked && a.AgencyId == agencyId).Select(a => a.Id);
    }

    /// <summary>Which of the agency's <paramref name="ids"/> lack the number; the ids are of arrests the caller may see.</summary>
    public static async Task<IReadOnlySet<Guid>> AmongAsync(
        IApplicationDbContext db, AgencySettings settings, IReadOnlyList<Guid> ids, CancellationToken cancellationToken) =>
        IsAsked(settings)
            ? (await Lacking(db).Where(a => ids.Contains(a.Id)).Select(a => a.Id).ToListAsync(cancellationToken)).ToHashSet()
            : new HashSet<Guid>();

    /// <summary>The day the arrest's report is due, counted from the day after the arrest; null where the agency sets no days.</summary>
    public static DateOnly? DueOn(DateTime arrestedAt, AgencySettings settings) =>
        IsAsked(settings) ? DateOnly.FromDateTime(arrestedAt).AddDays(settings.EffectiveInt(ConfigurationKeys.ArrestReportDays)) : null;

    public static bool IsAsked(AgencySettings settings) => settings.Effective(ConfigurationKeys.ArrestReportDays) is not null;

    private static IQueryable<Arrest> Lacking(IApplicationDbContext db) =>
        db.Arrests.AsNoTracking().Where(a => a.Status != RecordStatus.Archived
            && !db.ArrestTrackings.Any(t => t.ArrestId == a.Id && t.StateTrackingNumber != null)
            && db.ArrestChargeLinks.Any(l => l.ArrestId == a.Id
                && (l.FamilyViolence == true
                    || db.Charges.Any(c => c.Id == l.ChargeId
                        && ((c.OffenseLevel != null && c.OffenseLevel != OffenseLevel.ClassCMisdemeanor)
                            // A row from before the level was recorded, as OffenseLevels.FromLegacy reads it.
                            || (c.OffenseLevel == null
                                && (c.ChargeLevel.ToLower() == Felony
                                    || (c.ChargeLevel.ToLower() == Misdemeanor
                                        && (c.StateClass == null || c.StateClass.Trim().ToLower() != FineOnlyClass)))))))));
}
