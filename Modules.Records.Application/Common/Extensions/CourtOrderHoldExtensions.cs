using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Common.Extensions;

/// <summary>
/// The records held for a court order (roadmap 1.20, D29): the order removed them, a restored backup brought them back, and the
/// check after the restore could not remove them again. Work done as the agency rather than for a reader, such as a submission to the
/// state, asks here, because <see cref="AgencyScopeExtensions.WhereNotHeld{T}"/> and the Visibility filter answer for a reader only.
/// </summary>
internal static class CourtOrderHoldExtensions
{
    /// <summary>The marks of the held records, of every agency of every jurisdiction (the marks have no query filter).</summary>
    public static IQueryable<RestrictedRecord> HeldForCourtOrder(this IApplicationDbContext db) =>
        db.RestrictedRecords.AsNoTracking().Where(r => (r.Restrictions & (int)RecordRestrictions.HeldForCourtOrder) != 0);

    /// <summary>Leaves the held records out, whoever asks: a query cannot say that it did.</summary>
    public static IQueryable<T> WhereNoCourtOrderHolds<T>(this IQueryable<T> query, IApplicationDbContext db, Expression<Func<T, Guid>> recordId)
    {
        var held = db.HeldForCourtOrder();
        Expression<Func<Guid, bool>> free = id => !held.Any(r => r.RecordId == id);
        return query.Where(Expression.Lambda<Func<T, bool>>(new PutInPlaceOf(free.Parameters[0], recordId.Body).Visit(free.Body), recordId.Parameters[0]));
    }

    /// <summary><paramref name="recordIds"/> without the held ones.</summary>
    public static async Task<List<Guid>> NotHeldForCourtOrderAsync(
        this IApplicationDbContext db, IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken)
    {
        if (recordIds.Count == 0)
            return [];
        var held = await db.HeldForCourtOrder().Where(r => recordIds.Contains(r.RecordId)).Select(r => r.RecordId).ToHashSetAsync(cancellationToken);
        return recordIds.Where(id => !held.Contains(id)).ToList();
    }

    private sealed class PutInPlaceOf(ParameterExpression parameter, Expression replacement) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == parameter ? replacement : base.VisitParameter(node);
    }
}
