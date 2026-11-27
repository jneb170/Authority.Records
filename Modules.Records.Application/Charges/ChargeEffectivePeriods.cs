using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Charges;

/// <summary>
/// Whether a charge was in effect on a date, as far as the agency's catalog knows (roadmap 1.2,
/// specification section 2A). The end of a period is always known: a newer state list closed the row.
/// A start is known for an agency-defined row (the dates its statute set) and for a state-list row
/// that a later list added or replaced. A row of the first list the agency imported says only that
/// the code was in force from that list's date on, not when the offense took effect, so it counts as
/// in effect before that date too: an agency that starts with DPS list version 20 (effective
/// 2025-09-01) still records a burglary that happened in 2024.
/// </summary>
internal static class ChargeEffectivePeriods
{
    /// <summary>When the first state list the agency imported took effect, or null when it imported none.</summary>
    public static Task<DateOnly?> FirstListDateAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        db.Charges.AsNoTracking()
            .Where(c => c.AgencyId == agencyId && c.DpsListVersion != null)
            .MinAsync(c => c.EffectiveFrom, cancellationToken);

    /// <summary>Whether the row's start date is when the offense took effect, not only when the first list did.</summary>
    public static bool StartKnown(int? listVersion, DateOnly? effectiveFrom, DateOnly? firstListDate) =>
        listVersion is null || effectiveFrom is null || firstListDate is null || effectiveFrom > firstListDate;

    /// <summary>Whether the period holds <paramref name="date"/>, counting an unknown start as open.</summary>
    public static bool IsEffectiveOn(DateOnly? effectiveFrom, DateOnly? effectiveTo, bool startKnown, DateOnly date) =>
        (!startKnown || effectiveFrom is null || effectiveFrom <= date) && (effectiveTo is null || effectiveTo >= date);

    /// <summary>Whether <paramref name="charge"/> was in effect on <paramref name="date"/>, given its agency's first list date.</summary>
    public static bool IsEffectiveOn(Charge charge, DateOnly? firstListDate, DateOnly date) =>
        IsEffectiveOn(charge.EffectiveFrom, charge.EffectiveTo, StartKnown(charge.DpsListVersion, charge.EffectiveFrom, firstListDate), date);

    /// <summary>The same rule as a query filter: the charges in effect on <paramref name="date"/>.</summary>
    public static Expression<Func<Charge, bool>> InEffectOn(DateOnly date, DateOnly? firstListDate) =>
        c => (c.EffectiveTo == null || c.EffectiveTo >= date)
             && (c.EffectiveFrom == null || c.EffectiveFrom <= date || (c.DpsListVersion != null && c.EffectiveFrom == firstListDate));
}
