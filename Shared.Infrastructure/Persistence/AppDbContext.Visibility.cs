using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// The <c>Visibility</c> query filters (roadmap 1.3, D18, PR 5). Their inputs are the <c>Visibility…</c> properties of the
/// context, which EF Core reads before each query.
/// </summary>
public partial class AppDbContext
{
    /// <summary>
    /// The Visibility filter (roadmap 1.3, D18): an incident, arrest or citation carrying a restriction the user does not
    /// qualify for, and that they took no part in, is not found; a case follows its incident. From PR 5 the user's read scope
    /// for the type must also cover the record (<see cref="InReadScopeTemplate"/>), and a case needs both the user's incident
    /// scope to cover its incident and their case scope to cover the case. The same test as <c>WhereVisibleTo</c> applies on
    /// the read models. Off only in system mode (D19).
    /// </summary>
    private void ApplyVisibilityFilters(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Incident>().HasQueryFilter(QueryFilterNames.Visibility, Inline<Incident>(e => VisibilityOff
            || (InReadScope(e.Id, e.OwningUnitId, VisibilityIncidentScope) && RestrictionsAllow(e.Id))));
        modelBuilder.Entity<Arrest>().HasQueryFilter(QueryFilterNames.Visibility, Inline<Arrest>(e => VisibilityOff
            || (InReadScope(e.Id, e.OwningUnitId, VisibilityArrestScope) && RestrictionsAllow(e.Id))));
        modelBuilder.Entity<Citation>().HasQueryFilter(QueryFilterNames.Visibility, Inline<Citation>(e => VisibilityOff
            || (InReadScope(e.Id, e.OwningUnitId, VisibilityCitationScope) && RestrictionsAllow(e.Id))));

        // A case shows its incident, so the user's incident scope must cover the incident (whose unit its read model holds), and
        // their case scope the case: by its assigned unit, else its incident's. Its own and assigned are its incident's grants,
        // which the case's investigator and task assignees hold.
        modelBuilder.Entity<Case>().HasQueryFilter(QueryFilterNames.Visibility, Inline<Case>(e => VisibilityOff
            || (InReadScopeById(RestrictableRecordTypes.Incident, e.IncidentId)
                && (VisibilityCaseScope == (int)PermissionScope.Agency
                    || (VisibilityCaseScope == (int)PermissionScope.Unit
                        && ((e.AssignedUnitId != null && VisibilityUnitSubtree.Contains(e.AssignedUnitId.Value))
                            || (e.AssignedUnitId == null && Set<IncidentReadModel>().Any(i => i.Id == e.IncidentId
                                && (i.OwningUnitId == null || VisibilityUnitSubtree.Contains(i.OwningUnitId.Value))))))
                    || (VisibilityCaseScope == (int)PermissionScope.Division
                        && ((e.AssignedUnitId != null && VisibilityDivisionSubtree.Contains(e.AssignedUnitId.Value))
                            || (e.AssignedUnitId == null && Set<IncidentReadModel>().Any(i => i.Id == e.IncidentId
                                && (i.OwningUnitId == null || VisibilityDivisionSubtree.Contains(i.OwningUnitId.Value))))))
                    || ScopeGrant(e.IncidentId, VisibilityCaseScope))
                && RestrictionsAllow(e.IncidentId))));
    }

    /// <summary>
    /// The Visibility filter on the name index (roadmap 1.3, D15): a name that is only a juvenile subject
    /// (<see cref="JuvenileOnlyNameRecord"/>) is not found by a user who does not qualify for Juvenile, unless one of the
    /// records it is on is one they can see: of their agency, of a type they read, not deleted unless they may see deleted
    /// ones of its type, passing the records' own Visibility test (a grant, or a unit on its access list), and, from PR 5,
    /// within their read scope for its type. The same test as <c>WhereVisibleTo</c> on the name read model. Off only in
    /// system mode (D19).
    /// </summary>
    private void ApplyNameVisibilityFilter(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Name>().HasQueryFilter(QueryFilterNames.Visibility, Inline<Name>(n => NameVisibilityOff
            || !Set<JuvenileOnlyNameRecord>().Any(j => j.NameId == n.Id)
            || Set<JuvenileOnlyNameRecord>().Any(j => j.NameId == n.Id
                && j.AgencyId == NameVisibilityAgencyId
                && NameVisibilityTypes.Contains(j.RecordType)
                && (!j.RecordDeleted || NameVisibilityDeletedTypes.Contains(j.RecordType))
                && (!Set<RestrictedRecord>().Any(r => r.RecordId == j.RecordId && (r.Restrictions & VisibilityUnqualified) != 0)
                    || Set<RecordAccessGrant>().Any(g => g.RecordId == j.RecordId && g.UserId == VisibilityUserId)
                    || Set<RecordAccessListEntry>().Any(l => l.RecordId == j.RecordId && l.UnitId != null
                        && NameVisibilityUnitIds.Contains(l.UnitId.Value)
                        && (l.LimitedTo == null
                            || !Set<RestrictedRecord>().Any(r => r.RecordId == j.RecordId
                                && (r.Restrictions & VisibilityUnqualified & ~l.LimitedTo.Value) != 0))))
                && (j.RecordType != RestrictableRecordTypes.Incident || InReadScopeById(RestrictableRecordTypes.Incident, j.RecordId))
                && (j.RecordType != RestrictableRecordTypes.Arrest || InReadScopeById(RestrictableRecordTypes.Arrest, j.RecordId))
                && (j.RecordType != RestrictableRecordTypes.Citation || InReadScopeById(RestrictableRecordTypes.Citation, j.RecordId)))));
    }

    // ---- The parts the filters share, written once and inlined into each before EF Core sees it ----

    /// <summary>
    /// The read scope's test (PR 5) on a record's id and owning unit, at <c>scope</c> (a <see cref="PermissionScope"/> number):
    /// agency lets it through; unit and division when its owning unit is in the user's unit or division subtree, or it has
    /// none (D9); and every scope but agency when the user's grants bring it in (<see cref="ScopeGrantTemplate"/>).
    /// </summary>
    private Expression<Func<Guid, Guid?, int, bool>> InReadScopeTemplate => (recordId, unit, scope) =>
        scope == (int)PermissionScope.Agency
        || (scope == (int)PermissionScope.Unit && (unit == null || VisibilityUnitSubtree.Contains(unit.Value)))
        || (scope == (int)PermissionScope.Division && (unit == null || VisibilityDivisionSubtree.Contains(unit.Value)))
        || ScopeGrant(recordId, scope);

    /// <summary>
    /// The grants that bring a record within a scope narrower than agency whatever its unit: the author grant for own; the
    /// author, investigator and task assignee grants for assigned, unit and division (D21: not a contributor). False at agency
    /// scope, which the callers let through before asking.
    /// </summary>
    private Expression<Func<Guid, int, bool>> ScopeGrantTemplate => (recordId, scope) =>
        (scope != (int)PermissionScope.Own && scope != (int)PermissionScope.Agency
            && Set<RecordAccessGrant>().Any(g => g.RecordId == recordId && g.UserId == VisibilityUserId
                && (g.Reason == RecordAccessReason.Author || g.Reason == RecordAccessReason.Investigator || g.Reason == RecordAccessReason.TaskAssignee)))
        || (scope == (int)PermissionScope.Own
            && Set<RecordAccessGrant>().Any(g => g.RecordId == recordId && g.UserId == VisibilityUserId && g.Reason == RecordAccessReason.Author));

    /// <summary>The read scope's test on an incident's id, its owning unit looked up in its read model (a missing row covers nothing).</summary>
    private Expression<Func<Guid, bool>> IncidentInReadScopeTemplate => recordId =>
        VisibilityIncidentScope == (int)PermissionScope.Agency
        || (VisibilityIncidentScope == (int)PermissionScope.Unit && Set<IncidentReadModel>().Any(r => r.Id == recordId
            && (r.OwningUnitId == null || VisibilityUnitSubtree.Contains(r.OwningUnitId.Value))))
        || (VisibilityIncidentScope == (int)PermissionScope.Division && Set<IncidentReadModel>().Any(r => r.Id == recordId
            && (r.OwningUnitId == null || VisibilityDivisionSubtree.Contains(r.OwningUnitId.Value))))
        || ScopeGrant(recordId, VisibilityIncidentScope);

    /// <summary>The read scope's test on an arrest's id, its owning unit looked up in its read model.</summary>
    private Expression<Func<Guid, bool>> ArrestInReadScopeTemplate => recordId =>
        VisibilityArrestScope == (int)PermissionScope.Agency
        || (VisibilityArrestScope == (int)PermissionScope.Unit && Set<ArrestReadModel>().Any(r => r.Id == recordId
            && (r.OwningUnitId == null || VisibilityUnitSubtree.Contains(r.OwningUnitId.Value))))
        || (VisibilityArrestScope == (int)PermissionScope.Division && Set<ArrestReadModel>().Any(r => r.Id == recordId
            && (r.OwningUnitId == null || VisibilityDivisionSubtree.Contains(r.OwningUnitId.Value))))
        || ScopeGrant(recordId, VisibilityArrestScope);

    /// <summary>The read scope's test on a citation's id, its owning unit looked up in its read model.</summary>
    private Expression<Func<Guid, bool>> CitationInReadScopeTemplate => recordId =>
        VisibilityCitationScope == (int)PermissionScope.Agency
        || (VisibilityCitationScope == (int)PermissionScope.Unit && Set<CitationReadModel>().Any(r => r.Id == recordId
            && (r.OwningUnitId == null || VisibilityUnitSubtree.Contains(r.OwningUnitId.Value))))
        || (VisibilityCitationScope == (int)PermissionScope.Division && Set<CitationReadModel>().Any(r => r.Id == recordId
            && (r.OwningUnitId == null || VisibilityDivisionSubtree.Contains(r.OwningUnitId.Value))))
        || ScopeGrant(recordId, VisibilityCitationScope);

    /// <summary>
    /// The restriction test on a record's id (PR 4): it carries no restriction the user does not qualify for, or they hold a
    /// grant on it, or a unit on its access list covers them. A unit on the list covers the user when it is one of their
    /// units or above one (PR 4c); an entry a unit's default wrote lets them past its own category only (LimitedTo), never
    /// past another the record carries.
    /// </summary>
    private Expression<Func<Guid, bool>> RestrictionsAllowTemplate => recordId =>
        VisibilityRestrictionsOff
        || !Set<RestrictedRecord>().Any(r => r.RecordId == recordId && (r.Restrictions & VisibilityUnqualified) != 0)
        || Set<RecordAccessGrant>().Any(g => g.RecordId == recordId && g.UserId == VisibilityUserId)
        || Set<RecordAccessListEntry>().Any(l => l.RecordId == recordId && l.UnitId != null && VisibilityUnitIds.Contains(l.UnitId.Value)
            && (l.LimitedTo == null
                || !Set<RestrictedRecord>().Any(r => r.RecordId == recordId && (r.Restrictions & VisibilityUnqualified & ~l.LimitedTo.Value) != 0)));

    // Markers: each is replaced by its template before EF Core sees the filter, and never runs.
    private static bool InReadScope(Guid recordId, Guid? unit, int scope) => throw new InvalidOperationException("Replaced before translation.");
    private static bool InReadScopeById(string recordType, Guid recordId) => throw new InvalidOperationException("Replaced before translation.");
    private static bool ScopeGrant(Guid recordId, int scope) => throw new InvalidOperationException("Replaced before translation.");
    private static bool RestrictionsAllow(Guid recordId) => throw new InvalidOperationException("Replaced before translation.");

    /// <summary>The filter with each marker replaced by its template, applied to the marker's arguments.</summary>
    private Expression<Func<T, bool>> Inline<T>(Expression<Func<T, bool>> filter)
        => (Expression<Func<T, bool>>)new InlineVisibility(this).Visit(filter);

    private sealed class InlineVisibility(AppDbContext db) : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType != typeof(AppDbContext))
                return base.VisitMethodCall(node);
            var arguments = node.Arguments.Select(Visit).ToList();
            LambdaExpression? template = node.Method.Name switch
            {
                nameof(InReadScope) => db.InReadScopeTemplate,
                nameof(ScopeGrant) => db.ScopeGrantTemplate,
                nameof(RestrictionsAllow) => db.RestrictionsAllowTemplate,
                nameof(InReadScopeById) => (string?)((ConstantExpression)arguments[0]!).Value switch
                {
                    RestrictableRecordTypes.Incident => db.IncidentInReadScopeTemplate,
                    RestrictableRecordTypes.Arrest => db.ArrestInReadScopeTemplate,
                    RestrictableRecordTypes.Citation => db.CitationInReadScopeTemplate,
                    var other => throw new InvalidOperationException($"No read scope for {other}."),
                },
                _ => null,
            };
            if (template is null)
                return base.VisitMethodCall(node);
            if (node.Method.Name == nameof(InReadScopeById))
                arguments.RemoveAt(0);
            var body = template.Body;
            for (var i = 0; i < template.Parameters.Count; i++)
                body = new ReplaceParameter(template.Parameters[i], arguments[i]!).Visit(body);
            // A template may use another marker (ScopeGrant).
            return Visit(body);
        }
    }

    private sealed class ReplaceParameter(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}
