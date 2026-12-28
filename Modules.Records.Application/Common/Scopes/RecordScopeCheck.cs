using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common.Scopes;

/// <summary>
/// Whether the scope at which the user holds a permission covers the records a request acts on (roadmap 1.3, PR 5, third
/// part; spec "Scopes (PR 5)"). <c>RecordScopeBehavior</c> asks it for every <see cref="ITargetsRecords"/> request, with the
/// request's own permission; a handler that also needs a second permission (approving a report as it is submitted, moving a
/// record with its type's write) asks it for that one; a screen asks <see cref="CoversAsync"/> so it offers nothing the
/// server refuses.
/// </summary>
/// <remarks>
/// <para>A scope covers a record as the read scope does (<see cref="ReadScopeExtensions"/>): own, an author grant; assigned,
/// an author, investigator or task assignee grant; unit and division, those or an owning unit in the user's unit or division
/// subtree, or none (D9), and agency scope while <c>OrganizationScope</c> is <c>AgencyWide</c> (D8); agency, every record.
/// A case is covered by its assigned unit, else its incident's, and by its incident's grants. A record of the shared index
/// (a name, location, item or vehicle) has no owning unit and no author grant (D25): unit, division and agency scope cover
/// it, own and assigned do not. A unit is covered by unit and division scope when it is in the user's unit or division
/// subtree, and by agency scope.</para>
/// <para>Every record is read through the query filters, so one the user cannot see is "not found", as the handler would
/// answer it; one they see but their scope does not reach is refused (<see cref="UnauthorizedAccessException"/>). Agency
/// scope reads nothing at all, so every user whose roles were stored before scopes runs exactly what they ran before.</para>
/// <para>A target named for reading only (<see cref="RecordTarget.ReadSuffices"/>: the incident an arrest or citation is
/// linked to) must be one the user can read, and is not asked against the scope (the owner's decision of 8 December 2026).</para>
/// </remarks>
internal static class RecordScopeCheck
{
    private const string InvolvementNotFound = "Involvement not found.";
    private const string NarrativeNotFound = "Narrative record not found.";
    private const string AttachmentNotFound = Modules.Records.Application.Attachments.AttachmentReads.NotFound;

    /// <summary>
    /// Refuses unless the user's scope for <paramref name="permission"/> covers every one of <paramref name="targets"/>, except
    /// a target named for reading only (<see cref="RecordTarget.ReadSuffices"/>), which must only be one the user can read.
    /// </summary>
    public static async Task EnsureCoversAsync(
        IApplicationDbContext db, string permission, IEnumerable<RecordTarget> targets, CancellationToken cancellationToken)
    {
        if (SystemAccess.IsActive)
            return;
        var access = db.Access;
        var scope = access.ScopeFor(permission);
        if (scope == PermissionScope.Agency)
            return;
        if (scope is not { } held)
            throw new UnauthorizedAccessException($"You need {permission} for this.");

        foreach (var target in targets.Where(t => !t.IsEmpty).Distinct())
        {
            foreach (var record in await ResolveAsync(db, target, cancellationToken))
            {
                // The incident an arrest or citation is linked to needs only to be readable, whatever the scope of the
                // request's permission (the owner's decision of 8 December 2026): one the user cannot read is "not found".
                if (target.ReadSuffices)
                {
                    if (!await ReadableAsync(db, access, record, cancellationToken))
                        throw new InvalidOperationException("Incident not found.");
                    continue;
                }
                if (!await CoveredAsync(db, access, held, record, cancellationToken))
                    throw new UnauthorizedAccessException(Refusal(permission, held, record.Kind));
            }
        }
    }

    /// <summary>
    /// True when the user's scope for <paramref name="permission"/> covers <paramref name="target"/>: what a screen asks before
    /// offering a command. False for a permission not held and for a record the user cannot see.
    /// </summary>
    public static async Task<bool> CoversAsync(
        IApplicationDbContext db, string permission, RecordTarget target, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureCoversAsync(db, permission, [target], cancellationToken);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// True when the user holds <paramref name="permission"/> at a scope that covers <paramref name="target"/>: a second
    /// permission a handler checks on a record it already loaded (a supervisor's override, approving as one submits).
    /// </summary>
    public static async Task<bool> HoldsForAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, string permission, RecordTarget target, CancellationToken cancellationToken)
        => currentUser.HasPermission(permission) && await CoversAsync(db, permission, target, cancellationToken);

    /// <summary>What a target comes down to: incidents, arrests, citations, field contacts and cases, records of the shared index, or a unit.</summary>
    internal enum ScopedKind { Incident, Arrest, Citation, FieldContact, Case, Index, Unit }

    internal readonly record struct ScopedRecord(ScopedKind Kind, Guid Id);

    /// <summary>The records <paramref name="target"/> comes down to, each read through the filters; "not found" otherwise.</summary>
    internal static async Task<IReadOnlyList<ScopedRecord>> ResolveAsync(IApplicationDbContext db, RecordTarget target, CancellationToken cancellationToken)
    {
        var id = target.Id;
        // A deleted incident, arrest, citation or field contact is found for a user who sees deleted ones of its type (D30), as its
        // restore finds it past the soft-delete filter, or where the target says its handler reads it deleted or not (a NIBRS
        // report's source, D42); for anyone else it is "not found", as before.
        var access = db.Access;
        var deletedIncidents = access.CanSeeDeletedIncidents || target.DeletedOrNot;
        var deletedArrests = access.CanSeeDeletedArrests || target.DeletedOrNot;
        var deletedCitations = access.CanSeeDeletedCitations || target.DeletedOrNot;
        var deletedFieldContacts = access.CanSeeDeletedFieldContacts || target.DeletedOrNot;
        switch (target.Kind)
        {
            case RecordTargetKind.Incident:
                return [await Existing(ScopedKind.Incident, db.Incidents.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                    .AnyAsync(r => r.Id == id && (!r.IsDeleted || deletedIncidents), cancellationToken), "Incident")];
            case RecordTargetKind.Arrest:
                return [await Existing(ScopedKind.Arrest, db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                    .AnyAsync(r => r.Id == id && (!r.IsDeleted || deletedArrests), cancellationToken), "Arrest")];
            case RecordTargetKind.Citation:
                return [await Existing(ScopedKind.Citation, db.Citations.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                    .AnyAsync(r => r.Id == id && (!r.IsDeleted || deletedCitations), cancellationToken), "Citation")];
            case RecordTargetKind.FieldContact:
                // One past its retention period is "not found" too, for everyone (1.17, D17), as its handler answers.
                return [await Existing(ScopedKind.FieldContact, db.FieldContacts.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                    .WhereNotExpired(access, r => r.Id, r => r.ContactedAtUtc)
                    .AnyAsync(r => r.Id == id && (!r.IsDeleted || deletedFieldContacts), cancellationToken), "Field contact")];
            case RecordTargetKind.Case:
                return [await Existing(ScopedKind.Case, db.Cases.AnyAsync(r => r.Id == id, cancellationToken), "Case")];
            case RecordTargetKind.Owner:
                return await OwnerAsync(db, target.Type, id, cancellationToken);
            case RecordTargetKind.RecordNumber:
                return [await ByNumberAsync(db, target.Type, target.Number!.Value, cancellationToken)];
            case RecordTargetKind.Narrative:
            {
                var owners = await db.NarrativeLinks.AsNoTracking().Where(l => l.NarrativeId == id)
                    .Select(l => new { l.OwnerType, l.OwnerId }).Distinct().ToListAsync(cancellationToken);
                if (owners.Count == 0)
                {
                    // A narrative on no record the user can see is out of their reach, as its handler would answer it.
                    throw new InvalidOperationException(NarrativeNotFound);
                }
                var records = new List<ScopedRecord>();
                foreach (var owner in owners)
                    records.AddRange(await PartOfAsync(owner.OwnerType, owner.OwnerId, NarrativeNotFound));
                return records;
            }
            case RecordTargetKind.Involvement:
            {
                var owner = await db.NameInvolvements.Where(i => i.Id == id).Select(i => new { i.OwnerType, i.OwnerId }).FirstOrDefaultAsync(cancellationToken)
                            ?? await db.LocationInvolvements.Where(i => i.Id == id).Select(i => new { i.OwnerType, i.OwnerId }).FirstOrDefaultAsync(cancellationToken)
                            ?? await db.PropertyInvolvements.Where(i => i.Id == id).Select(i => new { i.OwnerType, i.OwnerId }).FirstOrDefaultAsync(cancellationToken)
                            ?? await db.VehicleInvolvements.Where(i => i.Id == id).Select(i => new { i.OwnerType, i.OwnerId }).FirstOrDefaultAsync(cancellationToken)
                            ?? throw new InvalidOperationException(InvolvementNotFound);
                return await PartOfAsync(owner.OwnerType, owner.OwnerId, InvolvementNotFound);
            }
            case RecordTargetKind.CaseTask:
                return [await PartOfCase(db.CaseTasks.Where(t => t.Id == id).Select(t => (Guid?)t.CaseId).FirstOrDefaultAsync(cancellationToken), "Task")];
            case RecordTargetKind.CaseActivity:
                return [await PartOfCase(db.CaseActivities.Where(a => a.Id == id).Select(a => (Guid?)a.CaseId).FirstOrDefaultAsync(cancellationToken), "Activity")];
            case RecordTargetKind.CaseFiling:
                // One whose arrest a court sealed is not there, as its handler answers (roadmap 1.20; CaseFilingSeals).
                return [await PartOfCase(db.CaseFilings.WhereArrestOpenTo(access).Where(f => f.Id == id).Select(f => (Guid?)f.CaseId).FirstOrDefaultAsync(cancellationToken), "Filing")];
            case RecordTargetKind.Pseudonym:
            {
                var owner = await db.VictimPseudonyms.Where(p => p.Id == id).Select(p => new { p.OwnerType, p.OwnerId }).FirstOrDefaultAsync(cancellationToken)
                            ?? throw new InvalidOperationException(PseudonymRules.NotFound);
                return await PartOfAsync(owner.OwnerType, owner.OwnerId, PseudonymRules.NotFound);
            }
            case RecordTargetKind.Unit:
                return [new ScopedRecord(ScopedKind.Unit, id)];
            case RecordTargetKind.Attachment:
            {
                // The record the file is on (roadmap 1.8, D33): a removed one too, since restoring it names it. Another agency's
                // attachment is not found (the agency filter), and so is one on a record the user may not see (PartOfAsync).
                var owner = await db.Attachments.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking()
                                .Where(a => a.Id == id).Select(a => new { a.OwnerType, a.OwnerId }).FirstOrDefaultAsync(cancellationToken)
                            ?? throw new InvalidOperationException(AttachmentNotFound);
                return await PartOfAsync(owner.OwnerType, owner.OwnerId, AttachmentNotFound);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(target), target.Kind, "Not a record target.");
        }

        // An entry, a narrative, a pseudonym or a file on a record out of the user's sight, a sealed one above all (roadmap 1.20): in the words its handler
        // would use, which are those of an id that nothing has.
        async Task<IReadOnlyList<ScopedRecord>> PartOfAsync(string? ownerType, Guid ownerId, string notFound)
        {
            try
            {
                return await OwnerAsync(db, ownerType, ownerId, cancellationToken);
            }
            catch (InvalidOperationException)
            {
                throw new InvalidOperationException(notFound);
            }
        }

        async Task<ScopedRecord> PartOfCase(Task<Guid?> caseId, string what)
        {
            var found = await caseId ?? throw new InvalidOperationException($"{what} not found.");
            return await Existing(ScopedKind.Case, db.Cases.AnyAsync(c => c.Id == found, cancellationToken), what, found);
        }

        async Task<ScopedRecord> Existing(ScopedKind kind, Task<bool> exists, string what, Guid? recordId = null)
            => await exists ? new ScopedRecord(kind, recordId ?? id) : throw new InvalidOperationException($"{what} not found.");
    }

    private static async Task<IReadOnlyList<ScopedRecord>> OwnerAsync(
        IApplicationDbContext db, string? ownerType, Guid ownerId, CancellationToken cancellationToken) => ownerType switch
    {
        InvolvementOwnerTypes.Incident => await ResolveAsync(db, RecordTarget.Incident(ownerId), cancellationToken),
        InvolvementOwnerTypes.Arrest => await ResolveAsync(db, RecordTarget.Arrest(ownerId), cancellationToken),
        InvolvementOwnerTypes.Citation => await ResolveAsync(db, RecordTarget.Citation(ownerId), cancellationToken),
        RecordAccess.CaseRecordType => await ResolveAsync(db, RecordTarget.Case(ownerId), cancellationToken),
        RestrictableRecordTypes.FieldContact => await ResolveAsync(db, RecordTarget.FieldContact(ownerId), cancellationToken),
        // A name, location, item or vehicle: the shared index, which no unit owns (D25). Its handler finds it.
        _ => [new ScopedRecord(ScopedKind.Index, ownerId)],
    };

    private static async Task<ScopedRecord> ByNumberAsync(IApplicationDbContext db, string? type, long number, CancellationToken cancellationToken)
    {
        // A name by its number: the shared index, which no unit owns (D25). Its handler finds it.
        if (type is not (InvolvementOwnerTypes.Incident or InvolvementOwnerTypes.Arrest or InvolvementOwnerTypes.Citation or RecordAccess.CaseRecordType
            or RestrictableRecordTypes.FieldContact))
            return new ScopedRecord(ScopedKind.Index, Guid.Empty);
        // As by id: a deleted record for a user who sees deleted ones of its type (D30).
        var access = db.Access;
        var deletedIncidents = access.CanSeeDeletedIncidents;
        var deletedArrests = access.CanSeeDeletedArrests;
        var deletedCitations = access.CanSeeDeletedCitations;
        var deletedFieldContacts = access.CanSeeDeletedFieldContacts;
        var caseIncidents = db.Incidents.ReadToDecide(access).Where(i => !i.IsDeleted);
        Guid? id = type switch
        {
            InvolvementOwnerTypes.Incident => await db.Incidents.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(r => r.RecordNumber == number && (!r.IsDeleted || deletedIncidents)).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(cancellationToken),
            InvolvementOwnerTypes.Arrest => await db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(r => r.RecordNumber == number && (!r.IsDeleted || deletedArrests)).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(cancellationToken),
            InvolvementOwnerTypes.Citation => await db.Citations.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(r => r.RecordNumber == number && (!r.IsDeleted || deletedCitations)).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(cancellationToken),
            RestrictableRecordTypes.FieldContact => await db.FieldContacts.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .WhereNotExpired(access, r => r.Id, r => r.ContactedAtUtc)
                .Where(r => r.RecordNumber == number && (!r.IsDeleted || deletedFieldContacts)).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(cancellationToken),
            // A case is found by its incident's number, as its print and its page find it. The case's own Visibility filter
            // decides; its incident is read to decide (past its own, which a reader of the case may not pass) (a case is covered by
            // the unit it is assigned to as well as by its incident's: owner, 6 December 2026, 15:41 UTC).
            RecordAccess.CaseRecordType => await db.Cases.Where(c => caseIncidents.Any(i => i.Id == c.IncidentId && i.RecordNumber == number))
                .Select(c => (Guid?)c.Id).FirstOrDefaultAsync(cancellationToken),
            _ => null,
        };
        var kind = type switch
        {
            InvolvementOwnerTypes.Arrest => ScopedKind.Arrest,
            InvolvementOwnerTypes.Citation => ScopedKind.Citation,
            RecordAccess.CaseRecordType => ScopedKind.Case,
            RestrictableRecordTypes.FieldContact => ScopedKind.FieldContact,
            _ => ScopedKind.Incident,
        };
        return id is { } found
            ? new ScopedRecord(kind, found)
            : throw new InvalidOperationException($"{(kind == ScopedKind.Case ? "Case" : RestrictableRecordTypes.Title(type ?? "Incident"))} record not found.");
    }

    private static async Task<bool> CoveredAsync(
        IApplicationDbContext db, RecordAccess access, PermissionScope scope, ScopedRecord record, CancellationToken cancellationToken)
    {
        var id = record.Id;
        // Resolved already (a deleted one only for a user who sees deleted ones), so the soft-delete filter is not asked again.
        return record.Kind switch
        {
            ScopedKind.Incident => await db.Incidents.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(r => r.Id == id)
                .WhereInScope(access, scope, r => r.Id, r => r.OwningUnitId).AnyAsync(cancellationToken),
            ScopedKind.Arrest => await db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(r => r.Id == id)
                .WhereInScope(access, scope, r => r.Id, r => r.OwningUnitId).AnyAsync(cancellationToken),
            ScopedKind.Citation => await db.Citations.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(r => r.Id == id)
                .WhereInScope(access, scope, r => r.Id, r => r.OwningUnitId).AnyAsync(cancellationToken),
            ScopedKind.FieldContact => await db.FieldContacts.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(r => r.Id == id)
                .WhereInScope(access, scope, r => r.Id, r => r.OwningUnitId).AnyAsync(cancellationToken),
            ScopedKind.Case => await db.Cases.Where(c => c.Id == id)
                .WhereCaseInScope(access, scope, c => c.IncidentId, c => c.AssignedUnitId).AnyAsync(cancellationToken),
            // The shared index has no owning unit and no author grant (D25, D9).
            ScopedKind.Index => scope >= PermissionScope.Unit,
            ScopedKind.Unit => scope switch
            {
                PermissionScope.Agency => true,
                PermissionScope.Division => access.DivisionSubtree.Contains(id),
                PermissionScope.Unit => access.UnitSubtree.Contains(id),
                _ => false,
            },
            _ => false,
        };
    }

    /// <summary>
    /// Whether the user can read <paramref name="record"/>, a target named for reading only (<see cref="RecordTarget.ReadSuffices"/>):
    /// as the handlers read an incident they link to, with its read permission and module, read scope and restrictions, and a
    /// deleted one only for a user who sees deleted incidents (D30).
    /// </summary>
    private static async Task<bool> ReadableAsync(
        IApplicationDbContext db, RecordAccess access, ScopedRecord record, CancellationToken cancellationToken)
    {
        if (record.Kind != ScopedKind.Incident)
            throw new NotSupportedException($"Only an incident is named for reading only, not a {record.Kind}.");
        var id = record.Id;
        return await db.Incidents.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(r => r.Id == id)
            .WhereVisibleTo(access).AnyAsync(cancellationToken);
    }

    /// <summary>The refusal, in words: which permission, how far it reaches, and that this record or unit is beyond it.</summary>
    private static string Refusal(string permission, PermissionScope scope, ScopedKind kind)
    {
        var reach = scope switch
        {
            PermissionScope.Own => "the records you wrote",
            PermissionScope.Assigned => "the records you wrote or are assigned to",
            PermissionScope.Unit => "your units' records and the units under them",
            _ => "your division's records and units",
        };
        var what = kind switch
        {
            ScopedKind.Unit => "That unit is",
            ScopedKind.Index => "A record of the shared index is",
            ScopedKind.FieldContact => "This field contact is",
            _ => $"This {kind.ToString().ToLowerInvariant()} is",
        };
        return $"Your {permission} permission reaches {reach}. {what} outside it.";
    }
}
