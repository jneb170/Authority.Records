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
    /// The Visibility filter (roadmap 1.3, D18): an incident, arrest, citation or field contact (roadmap 1.17, D18) carrying a restriction the user does not
    /// qualify for, and that they took no part in, is not found; a case follows its incident's restrictions (a unit or division
    /// grant covering it by its incident's unit or by the unit it is assigned to). From PR 5 the user's read scope
    /// for the type must also cover the record (<see cref="InReadScopeTemplate"/>), and a case needs both the user's incident
    /// scope to cover its incident and their case scope to cover the case. The same test as <c>WhereVisibleTo</c> applies on
    /// the read models. Off only in system mode (D19).
    /// </summary>
    private void ApplyVisibilityFilters(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Incident>().HasQueryFilter(QueryFilterNames.Visibility, Inline<Incident>(e => VisibilityOff
            || (InReadScope(e.Id, e.OwningUnitId, VisibilityIncidentScope) && RestrictionsAllowOwned(e.Id, e.OwningUnitId))));
        modelBuilder.Entity<Arrest>().HasQueryFilter(QueryFilterNames.Visibility, Inline<Arrest>(e => VisibilityOff
            || (InReadScope(e.Id, e.OwningUnitId, VisibilityArrestScope) && RestrictionsAllowOwned(e.Id, e.OwningUnitId))));
        modelBuilder.Entity<Citation>().HasQueryFilter(QueryFilterNames.Visibility, Inline<Citation>(e => VisibilityOff
            || (InReadScope(e.Id, e.OwningUnitId, VisibilityCitationScope) && RestrictionsAllowOwned(e.Id, e.OwningUnitId))));
        // Its people, vehicles, actions and links are owned rows, read only through it, so this covers them too.
        modelBuilder.Entity<FieldContact>().HasQueryFilter(QueryFilterNames.Visibility, Inline<FieldContact>(e => VisibilityOff
            || (InReadScope(e.Id, e.OwningUnitId, VisibilityFieldContactScope) && RestrictionsAllowOwned(e.Id, e.OwningUnitId))));
        // A filter of its own: a read that has to go past the restrictions, a rebuild's or a protective check's, does not find one that was
        // disposed of either.
        modelBuilder.Entity<FieldContact>().HasQueryFilter(QueryFilterNames.Disposed, e => e.DisposedAtUtc == null);

        // A case shows its incident, so the user's incident scope must cover the incident (whose unit its read model holds), and
        // their case scope the case: by its assigned unit, else its incident's. Its own and assigned are its incident's grants,
        // which the case's investigator and task assignees hold. Its restrictions are its incident's, and a restricted-access
        // grant held at unit or division scope covers it by its incident's unit or by the unit it is assigned to (owner, 6
        // December 2026, 15:41 UTC).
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
                && !HeldItself(e.Id)
                && CaseRestrictionsAllow(e.IncidentId, e.AssignedUnitId))));
    }

    /// <summary>
    /// The Visibility filter on the name index (roadmap 1.3, D15, widened by 3.3 D18 from Juvenile to every restriction): a name
    /// every live record of which is closed to somebody (<see cref="JuvenileOnlyNameRecord"/>) is not found by a user to whom
    /// each of them is, by a mark they do not qualify for (<see cref="RecordAccess.NameClosingRestrictions"/>), unless one of the
    /// records it is on is one they can see: of their agency, of a type they read, not deleted unless they may see deleted
    /// ones of its type, passing the records' own Visibility test (a grant, or a unit on its access list), and, from PR 5,
    /// within their read scope for its type. An expired field contact (roadmap 1.17, D17) opens a name no more than a deleted one
    /// does, but to whoever manages retention and so is shown it. The same test as <c>WhereVisibleTo</c> on the name read model. Off
    /// only in system mode (D19).
    /// </summary>
    private void ApplyNameVisibilityFilter(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Name>().HasQueryFilter(QueryFilterNames.Visibility, Inline<Name>(n => !HeldItself(n.Id) && (NameVisibilityOff
            || !Set<JuvenileOnlyNameRecord>().Any(j => j.NameId == n.Id
                && Set<RestrictedRecord>().Any(r => r.RecordId == j.RecordId && (r.Restrictions & NameVisibilityClosing) != 0))
            || Set<JuvenileOnlyNameRecord>().Any(j => j.NameId == n.Id && (NameVisibilityExpiredContacts || Unexpired(j)) && (
                (!j.RecordDeleted && !Set<RestrictedRecord>().Any(r => r.RecordId == j.RecordId && (r.Restrictions & NameVisibilityClosing) != 0))
                || (j.AgencyId == NameVisibilityAgencyId
                && NameVisibilityTypes.Contains(j.RecordType)
                && (!j.RecordDeleted || NameVisibilityDeletedTypes.Contains(j.RecordType))
                && (!Set<RestrictedRecord>().Any(r => r.RecordId == j.RecordId
                        && Lacks(r, VisibilityUnqualified, WithinUnits(r), WithinDivisions(r)))
                    || ((Set<RecordAccessGrant>().Any(g => g.RecordId == j.RecordId && g.UserId == VisibilityUserId)
                    || Set<RecordAccessListEntry>().Any(l => l.RecordId == j.RecordId && l.UnitId != null
                        && NameVisibilityUnitIds.Contains(l.UnitId.Value)
                        && (l.LimitedTo == null
                            || !Set<RestrictedRecord>().Any(r => r.RecordId == j.RecordId
                                && Lacks(r, VisibilityUnqualified & ~l.LimitedTo.Value, WithinUnits(r), WithinDivisions(r))))))
                        && !Held(j.RecordId)))
                && (j.RecordType != RestrictableRecordTypes.Incident || InReadScopeById(RestrictableRecordTypes.Incident, j.RecordId))
                && (j.RecordType != RestrictableRecordTypes.Arrest || InReadScopeById(RestrictableRecordTypes.Arrest, j.RecordId))
                && (j.RecordType != RestrictableRecordTypes.Citation || InReadScopeById(RestrictableRecordTypes.Citation, j.RecordId))
                && (j.RecordType != RestrictableRecordTypes.FieldContact || InReadScopeById(RestrictableRecordTypes.FieldContact, j.RecordId))))))));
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
    /// The grants that bring a record within a scope narrower than agency whatever its unit: the author and officer-of-record
    /// grants for own (post-MVP item 1: a report's reporting or an arrest's arresting officer answers for it as its writer does); those and the
    /// investigator and task assignee grants for assigned, unit and division (D21: not a contributor). False at agency scope,
    /// which the callers let through before asking.
    /// </summary>
    private Expression<Func<Guid, int, bool>> ScopeGrantTemplate => (recordId, scope) =>
        (scope != (int)PermissionScope.Own && scope != (int)PermissionScope.Agency
            && Set<RecordAccessGrant>().Any(g => g.RecordId == recordId && g.UserId == VisibilityUserId
                && (g.Reason == RecordAccessReason.Author || g.Reason == RecordAccessReason.OfficerOfRecord
                    || g.Reason == RecordAccessReason.Investigator || g.Reason == RecordAccessReason.TaskAssignee)))
        || (scope == (int)PermissionScope.Own
            && Set<RecordAccessGrant>().Any(g => g.RecordId == recordId && g.UserId == VisibilityUserId
                && (g.Reason == RecordAccessReason.Author || g.Reason == RecordAccessReason.OfficerOfRecord)));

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

    /// <summary>The read scope's test on a field contact's id, its owning unit looked up in its read model.</summary>
    private Expression<Func<Guid, bool>> FieldContactInReadScopeTemplate => recordId =>
        VisibilityFieldContactScope == (int)PermissionScope.Agency
        || (VisibilityFieldContactScope == (int)PermissionScope.Unit && Set<FieldContactReadModel>().Any(r => r.Id == recordId
            && (r.OwningUnitId == null || VisibilityUnitSubtree.Contains(r.OwningUnitId.Value))))
        || (VisibilityFieldContactScope == (int)PermissionScope.Division && Set<FieldContactReadModel>().Any(r => r.Id == recordId
            && (r.OwningUnitId == null || VisibilityDivisionSubtree.Contains(r.OwningUnitId.Value))))
        || ScopeGrant(recordId, VisibilityFieldContactScope);

    /// <summary>
    /// A record a closed name is on is not an expired field contact of the user's agency (roadmap 1.17, D17, D19), which nobody but who
    /// manages retention is shown. The same test as <c>AgencyScopeExtensions.WhereNotExpired</c>. Another agency's contact is not judged: its periods
    /// are its own, and it shows the user nothing.
    /// </summary>
    private Expression<Func<JuvenileOnlyNameRecord, bool>> UnexpiredTemplate => j =>
        !NameVisibilityContactsExpire
        || j.RecordType != RestrictableRecordTypes.FieldContact
        || j.AgencyId != NameVisibilityAgencyId
        || Set<FieldContactReadModel>().Any(c => c.Id == j.RecordId
            && (c.ContactedAtUtc >= NameVisibilityJuvenileContactsFrom
                || (c.ContactedAtUtc >= NameVisibilityContactsFrom && !Set<RestrictedRecord>().Any(r => r.RecordId == j.RecordId
                    && (r.Restrictions & (int)RecordRestrictions.Juvenile) != 0))))
        || Set<FieldContactLiveLink>().Any(l => l.FieldContactId == j.RecordId)
        || Set<FieldContactHold>().Any(h => h.FieldContactId == j.RecordId && h.ReleasedAtUtc == null && h.ReviewOn >= NameVisibilityToday)
        || Set<RestrictedRecord>().Any(r => r.RecordId == j.RecordId
            && (r.Restrictions & (int)(RecordRestrictions.Sealed | RecordRestrictions.HeldForCourtOrder)) != 0);

    /// <summary>
    /// The record carries a court's mark that hides it from the user whatever part they took in it
    /// (<see cref="RecordAccess.HiddenWhateverTheirPart"/>: held for its order, sealed, or under one of nondisclosure). A
    /// report's mark is asked for beside its other restrictions.
    /// </summary>
    private Expression<Func<Guid, bool>> HeldTemplate => recordId =>
        VisibilityHeld != 0 && Set<RestrictedRecord>().Any(r => r.RecordId == recordId && (r.Restrictions & VisibilityHeld) != 0);

    /// <summary>
    /// The case or name record itself is held for a court order, and closed to the user for that. The same test as <c>WhereNotHeld</c>: any other mark
    /// on a name (<see cref="RestrictedRecord.NameStillClosed"/>) closes it as a record would, further down in the name filter.
    /// </summary>
    private Expression<Func<Guid, bool>> HeldItselfTemplate => recordId =>
        VisibilityHeldForOrder != 0 && Set<RestrictedRecord>().Any(r => r.RecordId == recordId && (r.Restrictions & VisibilityHeldForOrder) != 0);

    /// <summary>
    /// The restriction test on a record's id (PR 4): it carries no restriction the user does not qualify for, or they hold a
    /// grant on it, or a unit on its access list covers them. A unit on the list covers the user when it is one of their
    /// units or above one (PR 4c); an entry a unit's default wrote lets them past its own category only (LimitedTo), never
    /// past another the record carries. A category held at unit or division scope (PR 5, second part) qualifies the user where
    /// the record's owning unit, looked up in its type's read model, is within their unit or division subtree, or it has none
    /// (<see cref="WithinUnitsTemplate"/>).
    /// </summary>
    private Expression<Func<Guid, bool>> RestrictionsAllowTemplate => recordId =>
        VisibilityRestrictionsOff
        || !Set<RestrictedRecord>().Any(r => r.RecordId == recordId && Lacks(r, VisibilityUnqualified, WithinUnits(r), WithinDivisions(r)))
        || ((Set<RecordAccessGrant>().Any(g => g.RecordId == recordId && g.UserId == VisibilityUserId)
             || Set<RecordAccessListEntry>().Any(l => l.RecordId == recordId && l.UnitId != null && VisibilityUnitIds.Contains(l.UnitId.Value)
                 && (l.LimitedTo == null
                     || !Set<RestrictedRecord>().Any(r => r.RecordId == recordId
                         && Lacks(r, VisibilityUnqualified & ~l.LimitedTo.Value, WithinUnits(r), WithinDivisions(r))))))
            && !Held(recordId));

    /// <summary>
    /// <see cref="RestrictionsAllowTemplate"/> on an incident, arrest, citation or field contact, whose own owning unit decides a unit or
    /// division grant (no lookup, so a deleted record is decided as a live one).
    /// </summary>
    private Expression<Func<Guid, Guid?, bool>> RestrictionsAllowOwnedTemplate => (recordId, unit) =>
        VisibilityRestrictionsOff
        || !Set<RestrictedRecord>().Any(r => r.RecordId == recordId && Lacks(r, VisibilityUnqualified,
            unit == null || VisibilityUnitSubtree.Contains(unit.Value), unit == null || VisibilityDivisionSubtree.Contains(unit.Value)))
        || ((Set<RecordAccessGrant>().Any(g => g.RecordId == recordId && g.UserId == VisibilityUserId)
             || Set<RecordAccessListEntry>().Any(l => l.RecordId == recordId && l.UnitId != null && VisibilityUnitIds.Contains(l.UnitId.Value)
                 && (l.LimitedTo == null
                     || !Set<RestrictedRecord>().Any(r => r.RecordId == recordId && Lacks(r, VisibilityUnqualified & ~l.LimitedTo.Value,
                         unit == null || VisibilityUnitSubtree.Contains(unit.Value), unit == null || VisibilityDivisionSubtree.Contains(unit.Value))))))
            && !Held(recordId));

    /// <summary>
    /// <see cref="RestrictionsAllowTemplate"/> on a case, whose restrictions, grants and access list are its incident's
    /// (<c>incidentId</c>): a category held at unit or division scope covers it where its incident's owning unit, looked up in
    /// the incident read model, is within the user's unit or division subtree (or it has none), or where the unit the case is
    /// assigned to (<c>assignedUnit</c>) is (owner, 6 December 2026, 15:41 UTC). An unassigned case is covered by its
    /// incident's unit alone. Only the case: its incident, and the incident's people and narratives, keep their own unit's test.
    /// </summary>
    private Expression<Func<Guid, Guid?, bool>> CaseRestrictionsAllowTemplate => (incidentId, assignedUnit) =>
        VisibilityRestrictionsOff
        || !Set<RestrictedRecord>().Any(r => r.RecordId == incidentId && Lacks(r, VisibilityUnqualified,
            WithinUnits(r) || (assignedUnit != null && VisibilityUnitSubtree.Contains(assignedUnit.Value)),
            WithinDivisions(r) || (assignedUnit != null && VisibilityDivisionSubtree.Contains(assignedUnit.Value))))
        || ((Set<RecordAccessGrant>().Any(g => g.RecordId == incidentId && g.UserId == VisibilityUserId)
             || Set<RecordAccessListEntry>().Any(l => l.RecordId == incidentId && l.UnitId != null && VisibilityUnitIds.Contains(l.UnitId.Value)
                 && (l.LimitedTo == null
                     || !Set<RestrictedRecord>().Any(r => r.RecordId == incidentId && Lacks(r, VisibilityUnqualified & ~l.LimitedTo.Value,
                         WithinUnits(r) || (assignedUnit != null && VisibilityUnitSubtree.Contains(assignedUnit.Value)),
                         WithinDivisions(r) || (assignedUnit != null && VisibilityDivisionSubtree.Contains(assignedUnit.Value)))))))
            && !Held(incidentId));

    /// <summary>
    /// True when the restricted record carries a category of <c>mask</c> the user does not qualify for on it by permission
    /// (PR 5, second part): it carries one, and neither the categories held at division scope (where the record is within the
    /// user's division subtree) nor those held at unit or division scope (within their unit subtree) take all of them away.
    /// For a user who holds none at unit or division scope both masks are zero, and it is <c>(r.Restrictions &amp; mask) != 0</c>.
    /// </summary>
    private Expression<Func<RestrictedRecord, int, bool, bool, bool>> LacksTemplate => (r, mask, withinUnits, withinDivisions) =>
        (r.Restrictions & mask) != 0
        && !(VisibilityDivisionQualified != 0 && withinDivisions && (r.Restrictions & mask & ~VisibilityDivisionQualified) == 0)
        && !(VisibilityUnitQualified != 0 && withinUnits && (r.Restrictions & mask & ~VisibilityUnitQualified) == 0);

    /// <summary>
    /// True when the restricted record's owning unit, looked up in its type's read model, is within the user's unit subtree,
    /// or it has none (D9). A record with no read-model row (a deleted arrest or citation, or any during a rebuild) is within
    /// nothing: only an agency-wide grant then qualifies for it (fails closed).
    /// </summary>
    private Expression<Func<RestrictedRecord, bool>> WithinUnitsTemplate => r =>
        VisibilityUnitQualified != 0
        && ((r.RecordType == RestrictableRecordTypes.Incident && Set<IncidentReadModel>().Any(i => i.Id == r.RecordId
                && (i.OwningUnitId == null || VisibilityUnitSubtree.Contains(i.OwningUnitId.Value))))
            || (r.RecordType == RestrictableRecordTypes.Arrest && Set<ArrestReadModel>().Any(a => a.Id == r.RecordId
                && (a.OwningUnitId == null || VisibilityUnitSubtree.Contains(a.OwningUnitId.Value))))
            || (r.RecordType == RestrictableRecordTypes.Citation && Set<CitationReadModel>().Any(c => c.Id == r.RecordId
                && (c.OwningUnitId == null || VisibilityUnitSubtree.Contains(c.OwningUnitId.Value))))
            || (r.RecordType == RestrictableRecordTypes.FieldContact && Set<FieldContactReadModel>().Any(f => f.Id == r.RecordId
                && (f.OwningUnitId == null || VisibilityUnitSubtree.Contains(f.OwningUnitId.Value)))));

    /// <summary>As <see cref="WithinUnitsTemplate"/>, for the user's division subtree.</summary>
    private Expression<Func<RestrictedRecord, bool>> WithinDivisionsTemplate => r =>
        VisibilityDivisionQualified != 0
        && ((r.RecordType == RestrictableRecordTypes.Incident && Set<IncidentReadModel>().Any(i => i.Id == r.RecordId
                && (i.OwningUnitId == null || VisibilityDivisionSubtree.Contains(i.OwningUnitId.Value))))
            || (r.RecordType == RestrictableRecordTypes.Arrest && Set<ArrestReadModel>().Any(a => a.Id == r.RecordId
                && (a.OwningUnitId == null || VisibilityDivisionSubtree.Contains(a.OwningUnitId.Value))))
            || (r.RecordType == RestrictableRecordTypes.Citation && Set<CitationReadModel>().Any(c => c.Id == r.RecordId
                && (c.OwningUnitId == null || VisibilityDivisionSubtree.Contains(c.OwningUnitId.Value))))
            || (r.RecordType == RestrictableRecordTypes.FieldContact && Set<FieldContactReadModel>().Any(f => f.Id == r.RecordId
                && (f.OwningUnitId == null || VisibilityDivisionSubtree.Contains(f.OwningUnitId.Value)))));

    // Markers: each is replaced by its template before EF Core sees the filter, and never runs.
    private static bool InReadScope(Guid recordId, Guid? unit, int scope) => throw new InvalidOperationException("Replaced before translation.");
    private static bool InReadScopeById(string recordType, Guid recordId) => throw new InvalidOperationException("Replaced before translation.");
    private static bool ScopeGrant(Guid recordId, int scope) => throw new InvalidOperationException("Replaced before translation.");
    private static bool RestrictionsAllow(Guid recordId) => throw new InvalidOperationException("Replaced before translation.");
    private static bool RestrictionsAllowOwned(Guid recordId, Guid? unit) => throw new InvalidOperationException("Replaced before translation.");
    private static bool CaseRestrictionsAllow(Guid incidentId, Guid? assignedUnit) => throw new InvalidOperationException("Replaced before translation.");
    private static bool Unexpired(JuvenileOnlyNameRecord record) => throw new InvalidOperationException("Replaced before translation.");
    private static bool Held(Guid recordId) => throw new InvalidOperationException("Replaced before translation.");
    private static bool HeldItself(Guid recordId) => throw new InvalidOperationException("Replaced before translation.");
    private static bool Lacks(RestrictedRecord record, int mask, bool withinUnits, bool withinDivisions) => throw new InvalidOperationException("Replaced before translation.");
    private static bool WithinUnits(RestrictedRecord record) => throw new InvalidOperationException("Replaced before translation.");
    private static bool WithinDivisions(RestrictedRecord record) => throw new InvalidOperationException("Replaced before translation.");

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
                nameof(RestrictionsAllowOwned) => db.RestrictionsAllowOwnedTemplate,
                nameof(CaseRestrictionsAllow) => db.CaseRestrictionsAllowTemplate,
                nameof(Held) => db.HeldTemplate,
                nameof(HeldItself) => db.HeldItselfTemplate,
                nameof(Unexpired) => db.UnexpiredTemplate,
                nameof(Lacks) => db.LacksTemplate,
                nameof(WithinUnits) => db.WithinUnitsTemplate,
                nameof(WithinDivisions) => db.WithinDivisionsTemplate,
                nameof(InReadScopeById) => (string?)((ConstantExpression)arguments[0]!).Value switch
                {
                    RestrictableRecordTypes.Incident => db.IncidentInReadScopeTemplate,
                    RestrictableRecordTypes.Arrest => db.ArrestInReadScopeTemplate,
                    RestrictableRecordTypes.Citation => db.CitationInReadScopeTemplate,
                    RestrictableRecordTypes.FieldContact => db.FieldContactInReadScopeTemplate,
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
            // A template may use another marker (ScopeGrant, Lacks, WithinUnits).
            return Visit(body);
        }
    }

    private sealed class ReplaceParameter(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}
