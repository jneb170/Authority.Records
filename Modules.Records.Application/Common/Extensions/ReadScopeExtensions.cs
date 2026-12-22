using System.Linq.Expressions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common.Extensions;

/// <summary>
/// The read scope part of the visibility rule (roadmap 1.3, PR 5): which of a type's records a user who reads that type at
/// a scope narrower than agency may see. The same test as the <c>Visibility</c> query filter applies to the aggregates;
/// <c>WhereVisibleTo</c> applies it to the read models and to everything reached through a record (people on reports,
/// NIBRS reports, juvenile-only names), so a record outside the user's scope is "not found" wherever it could surface.
/// </summary>
/// <remarks>
/// <para>A scope covers a record when (spec "Scopes (PR 5)"):</para>
/// <list type="bullet">
/// <item><b>Own:</b> the user wrote it: they hold its author grant.</item>
/// <item><b>Assigned:</b> own, or the user is its case's investigator or an open task's assignee (an investigator or task
/// assignee grant). A contributor is not assigned (D21).</item>
/// <item><b>Unit, division:</b> assigned, or the record is owned by a unit in the user's unit (or division) subtree, or by
/// no unit (D9). While the agency's <c>OrganizationScope</c> is <c>AgencyWide</c> they are agency scope (D8), which
/// <see cref="RecordAccess.ReadScopeOf"/> has already applied.</item>
/// <item><b>Agency:</b> every record of the agency: no test at all, so a user who reads every type agency-wide (every user
/// whose roles were stored before scopes) runs exactly the queries they ran before.</item>
/// </list>
/// A case's owning unit is its assigned unit, else its incident's; its own and assigned are its incident's grants, which
/// the case's investigator and task assignees hold.
/// <para>
/// Where the row at hand does not carry the record's owning unit, it is looked up in the type's read model
/// (<see cref="RecordAccess.RecordUnits"/>). A record with no read-model row there (a deleted arrest or citation, whose
/// read models drop them, or any record during a read-model rebuild) is then covered only by the user's grants: the
/// lookup fails closed.
/// </para>
/// </remarks>
internal static class ReadScopeExtensions
{
    /// <summary>
    /// Keeps the records of <paramref name="recordType"/> the user's read scope for that type covers, the record's id and
    /// owning unit picked from the row itself. No test at agency scope.
    /// </summary>
    public static IQueryable<T> WhereInReadScope<T>(
        this IQueryable<T> query, RecordAccess access, string recordType,
        Expression<Func<T, Guid>> recordId, Expression<Func<T, Guid?>> owningUnit)
    {
        if (SystemAccess.IsActive || UnitTest(access, access.ReadScopeOf(recordType)) is not { } test)
            return query;
        var parameter = recordId.Parameters[0];
        var unit = new ReplaceParameter(owningUnit.Parameters[0], parameter).Visit(owningUnit.Body);
        var body = new ReplaceParameter(test.Parameters[1], unit).Visit(
            new ReplaceParameter(test.Parameters[0], recordId.Body).Visit(test.Body));
        return query.Where(Expression.Lambda<Func<T, bool>>(body, parameter));
    }

    /// <summary>
    /// Keeps the rows whose record, an incident, arrest, citation or field contact of the type <paramref name="recordType"/> names, the
    /// user's read scope for that type covers, the owning unit looked up in the type's read model. Rows of any other type
    /// pass. No test for a type read at agency scope.
    /// </summary>
    public static IQueryable<T> WhereInReadScope<T>(
        this IQueryable<T> query, RecordAccess access,
        Expression<Func<T, string>> recordType, Expression<Func<T, Guid>> recordId)
    {
        if (SystemAccess.IsActive || ByTypeTest(access) is not { } test)
            return query;
        var parameter = recordId.Parameters[0];
        var type = new ReplaceParameter(recordType.Parameters[0], parameter).Visit(recordType.Body);
        var body = new ReplaceParameter(test.Parameters[1], recordId.Body).Visit(
            new ReplaceParameter(test.Parameters[0], type).Visit(test.Body));
        return query.Where(Expression.Lambda<Func<T, bool>>(body, parameter));
    }

    /// <summary>
    /// Keeps the rows <paramref name="isOfType"/> marks as being about a record of <paramref name="recordType"/> only where the
    /// user's read scope for that type covers the record <paramref name="recordId"/> names, the owning unit looked up in the
    /// type's read model; every other row passes. For a row whose type is not a record type name (a NIBRS report's source kind).
    /// </summary>
    public static IQueryable<T> WhereInReadScope<T>(
        this IQueryable<T> query, RecordAccess access, string recordType,
        Expression<Func<T, bool>> isOfType, Expression<Func<T, Guid>> recordId)
    {
        if (SystemAccess.IsActive || ByIdTest(access, recordType) is not { } test)
            return query;
        var parameter = recordId.Parameters[0];
        var ofType = new ReplaceParameter(isOfType.Parameters[0], parameter).Visit(isOfType.Body);
        var covered = new ReplaceParameter(test.Parameters[0], recordId.Body).Visit(test.Body);
        return query.Where(Expression.Lambda<Func<T, bool>>(Expression.OrElse(Expression.Not(ofType), covered), parameter));
    }

    /// <summary>
    /// Keeps the rows whose record, of the single type <paramref name="recordType"/>, the user's read scope for it covers,
    /// the owning unit looked up in the type's read model.
    /// </summary>
    public static IQueryable<T> WhereInReadScope<T>(
        this IQueryable<T> query, RecordAccess access, string recordType, Expression<Func<T, Guid>> recordId)
    {
        if (SystemAccess.IsActive || ByIdTest(access, recordType) is not { } test)
            return query;
        var body = new ReplaceParameter(test.Parameters[0], recordId.Body).Visit(test.Body);
        return query.Where(Expression.Lambda<Func<T, bool>>(body, recordId.Parameters[0]));
    }

    /// <summary>
    /// Keeps the cases the user's case read scope covers (a case's owning unit is its assigned unit, else its incident's)
    /// and whose incident their incident read scope covers, since a case shows its incident.
    /// </summary>
    public static IQueryable<T> WhereCaseInReadScope<T>(
        this IQueryable<T> query, RecordAccess access,
        Expression<Func<T, Guid>> incidentId, Expression<Func<T, Guid?>> assignedUnit)
    {
        if (SystemAccess.IsActive)
            return query;
        query = query.WhereInReadScope(access, RestrictableRecordTypes.Incident, incidentId);
        if (CaseTest(access) is not { } test)
            return query;
        var parameter = incidentId.Parameters[0];
        var unit = new ReplaceParameter(assignedUnit.Parameters[0], parameter).Visit(assignedUnit.Body);
        var body = new ReplaceParameter(test.Parameters[1], unit).Visit(
            new ReplaceParameter(test.Parameters[0], incidentId.Body).Visit(test.Body));
        return query.Where(Expression.Lambda<Func<T, bool>>(body, parameter));
    }

    /// <summary>
    /// Keeps the records <paramref name="scope"/> (a command permission's, as <see cref="RecordAccess.ScopeFor"/> gives it)
    /// covers, the record's id and owning unit picked from the row itself (roadmap 1.3, PR 5, third part): a queue or list
    /// that shows only what its permission reaches. Nothing for a permission not held; no test at agency scope.
    /// </summary>
    public static IQueryable<T> WhereInScope<T>(
        this IQueryable<T> query, RecordAccess access, PermissionScope? scope,
        Expression<Func<T, Guid>> recordId, Expression<Func<T, Guid?>> owningUnit)
    {
        if (SystemAccess.IsActive)
            return query;
        if (scope is not { } held)
            return query.Where(_ => false);
        if (UnitTest(access, held) is not { } test)
            return query;
        var parameter = recordId.Parameters[0];
        var unit = new ReplaceParameter(owningUnit.Parameters[0], parameter).Visit(owningUnit.Body);
        var body = new ReplaceParameter(test.Parameters[1], unit).Visit(
            new ReplaceParameter(test.Parameters[0], recordId.Body).Visit(test.Body));
        return query.Where(Expression.Lambda<Func<T, bool>>(body, parameter));
    }

    /// <summary>
    /// Keeps the rows whose record, of the single type <paramref name="recordType"/>, <paramref name="scope"/> covers, the
    /// owning unit looked up in the type's read model. Nothing for a permission not held; no test at agency scope.
    /// </summary>
    public static IQueryable<T> WhereInScope<T>(
        this IQueryable<T> query, RecordAccess access, PermissionScope? scope, string recordType, Expression<Func<T, Guid>> recordId)
    {
        if (SystemAccess.IsActive)
            return query;
        if (scope is not { } held)
            return query.Where(_ => false);
        if (ByIdTest(access, recordType, held) is not { } test)
            return query;
        var body = new ReplaceParameter(test.Parameters[0], recordId.Body).Visit(test.Body);
        return query.Where(Expression.Lambda<Func<T, bool>>(body, recordId.Parameters[0]));
    }

    /// <summary>
    /// Keeps the rows <paramref name="isOfType"/> marks as being about a record of <paramref name="recordType"/> only where
    /// <paramref name="scope"/> covers the record <paramref name="recordId"/> names, the owning unit looked up in the type's
    /// read model; every other row passes. Every row for a permission held agency-wide; none for one not held.
    /// </summary>
    public static IQueryable<T> WhereInScope<T>(
        this IQueryable<T> query, RecordAccess access, PermissionScope? scope, string recordType,
        Expression<Func<T, bool>> isOfType, Expression<Func<T, Guid>> recordId)
    {
        if (SystemAccess.IsActive)
            return query;
        if (scope is not { } held)
            return query.Where(_ => false);
        if (ByIdTest(access, recordType, held) is not { } test)
            return query;
        var parameter = recordId.Parameters[0];
        var ofType = new ReplaceParameter(isOfType.Parameters[0], parameter).Visit(isOfType.Body);
        var covered = new ReplaceParameter(test.Parameters[0], recordId.Body).Visit(test.Body);
        return query.Where(Expression.Lambda<Func<T, bool>>(Expression.OrElse(Expression.Not(ofType), covered), parameter));
    }

    /// <summary>
    /// Keeps the cases <paramref name="scope"/> covers (a case's owning unit is its assigned unit, else its incident's; its own
    /// and assigned are its incident's grants). Nothing for a permission not held; no test at agency scope.
    /// </summary>
    public static IQueryable<T> WhereCaseInScope<T>(
        this IQueryable<T> query, RecordAccess access, PermissionScope? scope,
        Expression<Func<T, Guid>> incidentId, Expression<Func<T, Guid?>> assignedUnit)
    {
        if (SystemAccess.IsActive)
            return query;
        if (scope is not { } held)
            return query.Where(_ => false);
        if (CaseTest(access, held) is not { } test)
            return query;
        var parameter = incidentId.Parameters[0];
        var unit = new ReplaceParameter(assignedUnit.Parameters[0], parameter).Visit(assignedUnit.Body);
        var body = new ReplaceParameter(test.Parameters[1], unit).Visit(
            new ReplaceParameter(test.Parameters[0], incidentId.Body).Visit(test.Body));
        return query.Where(Expression.Lambda<Func<T, bool>>(body, parameter));
    }

    /// <summary>
    /// The test on a record's id and owning unit for <paramref name="scope"/>; null at agency scope, which lets every record
    /// through.
    /// </summary>
    internal static Expression<Func<Guid, Guid?, bool>>? UnitTest(RecordAccess access, PermissionScope scope)
    {
        switch (scope)
        {
            case PermissionScope.Agency:
                return null;
            case PermissionScope.Own:
            case PermissionScope.Assigned:
            {
                var grant = GrantTest(access, scope);
                return Lambda2((id, _) => Expression.Invoke(grant, id));
            }
            default:
            {
                var units = (scope == PermissionScope.Unit ? access.UnitSubtree : access.DivisionSubtree).ToList();
                var grant = GrantTest(access, scope);
                Expression<Func<Guid, Guid?, bool>> owned = (id, unit) => unit == null || units.Contains(unit.Value);
                return Inline(Expression.Lambda<Func<Guid, Guid?, bool>>(
                    Expression.OrElse(owned.Body, Expression.Invoke(grant, owned.Parameters[0])), owned.Parameters));
            }
        }
    }

    /// <summary>
    /// The test on the id of a record of <paramref name="recordType"/> (an incident, arrest, citation or field contact) for the user's read
    /// scope of that type, its owning unit looked up in the type's read model; null at agency scope.
    /// </summary>
    internal static Expression<Func<Guid, bool>>? ByIdTest(RecordAccess access, string recordType)
        => ByIdTest(access, recordType, access.ReadScopeOf(recordType));

    /// <summary>
    /// The test on the id of a record of <paramref name="recordType"/> (an incident, arrest, citation or field contact) for
    /// <paramref name="scope"/> (as it applies in the agency), its owning unit looked up in the type's read model; null at
    /// agency scope.
    /// </summary>
    internal static Expression<Func<Guid, bool>>? ByIdTest(RecordAccess access, string recordType, PermissionScope scope)
    {
        if (scope == PermissionScope.Agency)
            return null;
        var grant = GrantTest(access, scope);
        if (scope is PermissionScope.Own or PermissionScope.Assigned)
            return grant;

        var units = (scope == PermissionScope.Unit ? access.UnitSubtree : access.DivisionSubtree).ToList();
        Expression<Func<Guid, bool>>? owned = (access.RecordUnits, recordType) switch
        {
            ({ } sources, RestrictableRecordTypes.Incident) => id => sources.Incidents.Any(r => r.Id == id && (r.OwningUnitId == null || units.Contains(r.OwningUnitId.Value))),
            ({ } sources, RestrictableRecordTypes.Arrest) => id => sources.Arrests.Any(r => r.Id == id && (r.OwningUnitId == null || units.Contains(r.OwningUnitId.Value))),
            ({ } sources, RestrictableRecordTypes.Citation) => id => sources.Citations.Any(r => r.Id == id && (r.OwningUnitId == null || units.Contains(r.OwningUnitId.Value))),
            ({ } sources, RestrictableRecordTypes.FieldContact) => id => sources.FieldContacts.Any(r => r.Id == id && (r.OwningUnitId == null || units.Contains(r.OwningUnitId.Value))),
            // No read model to look in: covered only by the user's grants (fails closed).
            _ => null,
        };
        if (owned is null)
            return grant;
        return Inline(Expression.Lambda<Func<Guid, bool>>(
            Expression.OrElse(owned.Body, Expression.Invoke(grant, owned.Parameters[0])), owned.Parameters));
    }

    /// <summary>
    /// The test on a record's type and id: each of the restrictable types the user reads at a narrower scope must pass
    /// <see cref="ByIdTest"/>; any other type passes. Null when the user reads them all agency-wide.
    /// </summary>
    internal static Expression<Func<string, Guid, bool>>? ByTypeTest(RecordAccess access)
    {
        Expression? body = null;
        var type = Expression.Parameter(typeof(string), "type");
        var id = Expression.Parameter(typeof(Guid), "id");
        foreach (var recordType in RestrictableRecordTypes.All)
        {
            if (ByIdTest(access, recordType) is not { } test)
                continue;
            // type != recordType || test(id)
            var clause = Expression.OrElse(
                Expression.NotEqual(type, Expression.Constant(recordType)),
                new ReplaceParameter(test.Parameters[0], id).Visit(test.Body));
            body = body is null ? clause : Expression.AndAlso(body, clause);
        }
        return body is null ? null : Expression.Lambda<Func<string, Guid, bool>>(body, type, id);
    }

    /// <summary>
    /// The test on a case's incident id and assigned unit for the user's case read scope; null at agency scope. Own and
    /// assigned are the incident's grants; the owning unit is the assigned unit, else the incident's.
    /// </summary>
    private static Expression<Func<Guid, Guid?, bool>>? CaseTest(RecordAccess access)
        => CaseTest(access, access.ReadScopeOf(RecordAccess.CaseRecordType));

    /// <summary>The test on a case's incident id and assigned unit for <paramref name="scope"/>; null at agency scope.</summary>
    internal static Expression<Func<Guid, Guid?, bool>>? CaseTest(RecordAccess access, PermissionScope scope)
    {
        if (scope == PermissionScope.Agency)
            return null;
        var grant = GrantTest(access, scope);
        if (scope is PermissionScope.Own or PermissionScope.Assigned)
            return Lambda2((incidentId, _) => Expression.Invoke(grant, incidentId));

        var units = (scope == PermissionScope.Unit ? access.UnitSubtree : access.DivisionSubtree).ToList();
        Expression<Func<Guid, Guid?, bool>> owned = access.RecordUnits is { } sources
            ? (incidentId, assignedUnit) => (assignedUnit != null && units.Contains(assignedUnit.Value))
                || (assignedUnit == null && sources.Incidents.Any(i => i.Id == incidentId && (i.OwningUnitId == null || units.Contains(i.OwningUnitId.Value))))
            : (incidentId, assignedUnit) => assignedUnit != null && units.Contains(assignedUnit.Value);
        return Inline(Expression.Lambda<Func<Guid, Guid?, bool>>(
            Expression.OrElse(owned.Body, Expression.Invoke(grant, owned.Parameters[0])), owned.Parameters));
    }

    /// <summary>
    /// The grants that bring a record within <paramref name="scope"/> whatever its unit: the author and officer-of-record
    /// grants for own (post-MVP item 1: a report's reporting or an arrest's arresting officer answers for it as its writer does); those and the
    /// investigator and task assignee grants for the wider scopes (D21: not a contributor). Matches nothing for a context
    /// without grants or a user with no id.
    /// </summary>
    private static Expression<Func<Guid, bool>> GrantTest(RecordAccess access, PermissionScope scope)
    {
        var grants = access.Grants;
        var userId = access.UserId;
        if (grants is null || userId == Guid.Empty)
            return _ => false;
        return scope == PermissionScope.Own
            ? id => grants.Any(g => g.RecordId == id && g.UserId == userId
                                    && (g.Reason == RecordAccessReason.Author || g.Reason == RecordAccessReason.OfficerOfRecord))
            : id => grants.Any(g => g.RecordId == id && g.UserId == userId
                                    && (g.Reason == RecordAccessReason.Author
                                        || g.Reason == RecordAccessReason.OfficerOfRecord
                                        || g.Reason == RecordAccessReason.Investigator
                                        || g.Reason == RecordAccessReason.TaskAssignee));
    }

    private static Expression<Func<Guid, Guid?, bool>> Lambda2(Func<ParameterExpression, ParameterExpression, Expression> body)
    {
        var id = Expression.Parameter(typeof(Guid), "id");
        var unit = Expression.Parameter(typeof(Guid?), "unit");
        return Inline(Expression.Lambda<Func<Guid, Guid?, bool>>(body(id, unit), id, unit));
    }

    /// <summary>Replaces each invocation of a lambda with its body, so EF Core sees no <see cref="InvocationExpression"/>.</summary>
    private static TLambda Inline<TLambda>(TLambda lambda) where TLambda : LambdaExpression
        => (TLambda)new InlineInvocations().Visit(lambda);

    private sealed class InlineInvocations : ExpressionVisitor
    {
        protected override Expression VisitInvocation(InvocationExpression node)
        {
            if (node.Expression is not LambdaExpression lambda)
                return base.VisitInvocation(node);
            Expression body = lambda.Body;
            for (var i = 0; i < lambda.Parameters.Count; i++)
                body = new ReplaceParameter(lambda.Parameters[i], Visit(node.Arguments[i])).Visit(body);
            return Visit(body);
        }
    }

    private sealed class ReplaceParameter(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}
