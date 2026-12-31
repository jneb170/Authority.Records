using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

using Modules.Records.Application.Common.Scopes;

namespace Modules.Records.Application.Restrictions;

// Restrictions applied by a person and the access list (roadmap 1.3, PR 4c). Every request acts on an incident, arrest,
// citation or field contact (roadmap 1.17, D18) of the active agency that its user can see now: a record they cannot see is answered as one that does not
// exist, whatever its restrictions (D17). None of them lets anyone see more than its user may now, as nobody gives a
// role a permission they do not hold (D37): lifting a category needs that category's permission, and an access list is set
// only by a user who holds the permission for every category the record carries, not one who sees it through their part
// in it. A list exists only while a person's restriction is on the record: it is refused on a record without one, and lifting
// the last one ends it, so no entry waits on a record for a restriction to come (a Juvenile one, say).

/// <summary>A category a person may apply, as the requests carry it: <c>Sensitive</c> or <c>Internal</c>.</summary>
public static class RestrictionCategories
{
    public const string Sensitive = nameof(RecordRestrictions.Sensitive);
    public const string Internal = nameof(RecordRestrictions.Internal);

    public static readonly IReadOnlyList<string> ByHand = [Sensitive, Internal];

    /// <summary>The flag for a category name (case-insensitive), or null for one a person may not apply.</summary>
    public static RecordRestrictions? Parse(string? category) =>
        string.Equals(category, Sensitive, StringComparison.OrdinalIgnoreCase) ? RecordRestrictions.Sensitive
        : string.Equals(category, Internal, StringComparison.OrdinalIgnoreCase) ? RecordRestrictions.Internal
        : null;

    /// <summary>The category names a record carries, those no person applies included, in a fixed order.</summary>
    public static IReadOnlyList<string> Names(RecordRestrictions flags) =>
        new[]
            {
                RecordRestrictions.Juvenile, RecordRestrictions.Sealed, RecordRestrictions.Sensitive, RecordRestrictions.Internal,
                RecordRestrictions.HeldForCourtOrder, RecordRestrictions.Nondisclosed,
            }
            .Where(c => flags.HasFlag(c)).Select(c => c.ToString()).ToList();
}

/// <summary>A record's restrictions, the ledger of those people applied and lifted, and its access list.</summary>
/// <param name="Categories">What the record carries now: Juvenile (computed), Sensitive, Internal, and a court order's (Sealed, HeldForCourtOrder, Nondisclosed).</param>
/// <param name="CanRestrict">The reader may mark it and set its list: they hold <c>record.restrict</c> and every category it carries.</param>
/// <param name="CanLift">The categories applied to it that the reader may lift: none without <c>record.restrict</c>, else those whose permission they hold.</param>
/// <param name="DetailsWithheld">
/// The record carries a mark whose reason, with who applied it and when, or whose list this reader is not given, since they
/// see the record only through their part in it (<see cref="RestrictionDetails"/>). An entry already lifted is left out without
/// a word, or the answer would tell them of a mark they never knew of.
/// </param>
/// <param name="OpensByRole">
/// Of the marks a person puts on (Sensitive, Internal), those the reader's role opens on this record, its scope counted: with
/// another they would keep the record through its list alone, and are not told of one lifted before.
/// </param>
public sealed record RecordRestrictionsDto(
    string RecordType,
    Guid RecordId,
    long? RecordNumber,
    IReadOnlyList<string> Categories,
    IReadOnlyList<RecordRestrictionEntryDto> Ledger,
    IReadOnlyList<RecordAccessListUserDto> Users,
    IReadOnlyList<RecordAccessListUnitDto> Units,
    bool CanRestrict,
    IReadOnlyList<string> CanLift,
    bool DetailsWithheld,
    IReadOnlyList<string> OpensByRole);

/// <summary>What a record's own page says of its restrictions before anybody asks for more: which it carries, and whether the reader may mark it.</summary>
/// <param name="Categories">As <see cref="RecordRestrictionsDto.Categories"/>.</param>
/// <param name="CanRestrict">As <see cref="RecordRestrictionsDto.CanRestrict"/>.</param>
public sealed record RecordRestrictionMarksDto(IReadOnlyList<string> Categories, bool CanRestrict);

/// <summary>Whom a record's access list may name: the agency's active users, by name, and its active units.</summary>
public sealed record AccessListChoicesDto(IReadOnlyList<AccessListUserChoiceDto> Users, IReadOnlyList<AccessListUnitChoiceDto> Units);

/// <param name="BadgeNumber">Their badge or ID number in the agency, which tells two people of one name apart; null when none is kept.</param>
public sealed record AccessListUserChoiceDto(Guid UserId, string Name, string? BadgeNumber);

/// <param name="Within">The unit it is directly beneath, by name, which tells two units of one name apart; null at the top.</param>
public sealed record AccessListUnitChoiceDto(Guid UnitId, string Name, string? Within);

/// <param name="LiftedBy">
/// Null while it is in force, and, with the name and the reason, to whoever put the mark on and is given the entry for that
/// alone (<see cref="RestrictionDetails"/>): <paramref name="LiftedAtUtc"/> still says that it was lifted.
/// </param>
public sealed record RecordRestrictionEntryDto(
    Guid Id,
    string Category,
    string Reason,
    Guid AppliedBy,
    string AppliedByName,
    DateTime AppliedAtUtc,
    Guid? LiftedBy,
    string? LiftedByName,
    DateTime? LiftedAtUtc,
    string? LiftReason);

/// <param name="LimitedTo">
/// The categories the user is let past when only those (the list came with a field contact from the record it was made from,
/// roadmap 1.17, A9): while the contact carries another, being listed does not show it to them. Null for a user a person listed,
/// whom it lets past every category. Setting the list keeps such an entry as it is while the user stays on it.
/// </param>
public sealed record RecordAccessListUserDto(Guid UserId, string Name, DateTime AddedAtUtc, IReadOnlyList<string>? LimitedTo);

/// <param name="LimitedTo">
/// The categories the unit's members are let past when only those (the unit's default restriction put it on the list, PR 4c,
/// third part, or the list came with a field contact from the record it was made from), as <see cref="RestrictionCategories.Names"/>
/// gives them; null for a unit a person listed, which lets them past every category. Setting the list keeps such an entry as it
/// is while the unit stays on it.
/// </param>
public sealed record RecordAccessListUnitDto(Guid UnitId, string Name, DateTime AddedAtUtc, IReadOnlyList<string>? LimitedTo);

/// <summary>
/// A record's restrictions, ledger and access list. Needs the record's read permission (checked in the handler, as one
/// attribute cannot name three) and sight of the record; a record the user cannot see is "not found".
/// </summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.View)]
public sealed record GetRecordRestrictionsQuery(string RecordType, Guid RecordId) : IRequest<RecordRestrictionsDto?>, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(RecordType), RecordId)];
}

/// <summary>
/// Which restrictions a record carries, for the line at the top of its own page (roadmap 1.3R PR 10), and whether the reader may
/// mark it: no reason, no names and no list, which <see cref="GetRecordRestrictionsQuery"/> answers, as a view of the record. The
/// page has read the record already, and that read is its view, so this one is recorded only when it is refused or finds
/// nothing. A record the user cannot see is "not found".
/// </summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.Reference)]
public sealed record GetRecordRestrictionMarksQuery(string RecordType, Guid RecordId) : IRequest<RecordRestrictionMarksDto?>, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(RecordType), RecordId)];
}

/// <summary>
/// The users and units an access list may name (roadmap 1.3R PR 10), as <see cref="SetRecordAccessListCommand"/> takes them.
/// Names and badge numbers only, as whoever writes a report is given to choose its officers
/// (<c>GetOfficerChoicesQuery</c>); demo visitor accounts are left out, as in every list of the agency's users.
/// </summary>
[ScopeCheckedInHandler("Names no record: it lists the agency's users and units an access list can name.")]
[RequiresPermission(Permissions.RecordRestrict)]
[Audited(AuditKind.Reference)]
public sealed record GetAccessListChoicesQuery : IRequest<AccessListChoicesDto>;

/// <summary>
/// Applies Sensitive or Internal to a record the user can see, with a reason; the user goes on its access list, so they must
/// hold the permission for every category the record carries already.
/// </summary>
[RequiresPermission(Permissions.RecordRestrict)]
[Audited(AuditKind.Change)]
public sealed record RestrictRecordCommand(string RecordType, Guid RecordId, string Category, string Reason) : IRequest, IAuditSubjectSource, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Owner(RecordType, RecordId)];

    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(RecordType), RecordId)];
}

/// <summary>
/// Lifts Sensitive or Internal from a record the user can see, with a reason; the user must hold the category's permission.
/// The ledger keeps the entry. Lifting the last one a person applied ends the record's access list.
/// </summary>
[RequiresPermission(Permissions.RecordRestrict)]
[Audited(AuditKind.Change)]
public sealed record LiftRecordRestrictionCommand(string RecordType, Guid RecordId, string Category, string Reason) : IRequest, IAuditSubjectSource, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Owner(RecordType, RecordId)];

    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(RecordType), RecordId)];
}

/// <summary>
/// Replaces a record's access list with <paramref name="UserIds"/> (users of the active agency) and
/// <paramref name="UnitIds"/> (its active units). A user on the list sees the record whatever its restrictions; a unit
/// covers those assigned to it or to a unit beneath it, on the day they look. Only on a record marked Sensitive or Internal,
/// and only by a user who holds the permission for every category it carries. A unit its default restriction put on the
/// list for that category only, or a user or unit whose entry came from the record a field contact was made from
/// (<see cref="RecordAccessListEntry.LimitedTo"/>), stays so while it stays on the list; taken off and named again, it covers
/// every category, as any this request lists.
/// </summary>
/// <param name="FromUserIds">
/// The users on the list the change started from, with <paramref name="FromUnitIds"/> its units (roadmap 1.3R PR 10). When
/// either is given and the list is no longer that one, nothing is saved (<see cref="RecordAccessListCodes.Changed"/>):
/// the whole list is replaced, so somebody taken off meanwhile would be back on it without a word. Null asks for no such check.
/// </param>
[RequiresPermission(Permissions.RecordRestrict)]
[Audited(AuditKind.Change)]
public sealed record SetRecordAccessListCommand(string RecordType, Guid RecordId, IReadOnlyList<Guid> UserIds, IReadOnlyList<Guid> UnitIds,
    IReadOnlyList<Guid>? FromUserIds = null, IReadOnlyList<Guid>? FromUnitIds = null)
    : IRequest, IAuditSubjectSource, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Owner(RecordType, RecordId)];

    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(RecordType), RecordId)];
}

public sealed class GetRecordRestrictionsValidator : AbstractValidator<GetRecordRestrictionsQuery>
{
    public GetRecordRestrictionsValidator()
    {
        RuleFor(c => c.RecordType).Must(t => RestrictableRecordTypes.All.Contains(t)).WithMessage(RestrictableRecordTypes.ChooseOne);
        RuleFor(c => c.RecordId).NotEmpty();
    }
}

public sealed class GetRecordRestrictionMarksValidator : AbstractValidator<GetRecordRestrictionMarksQuery>
{
    public GetRecordRestrictionMarksValidator()
    {
        RuleFor(c => c.RecordType).Must(t => RestrictableRecordTypes.All.Contains(t)).WithMessage(RestrictableRecordTypes.ChooseOne);
        RuleFor(c => c.RecordId).NotEmpty();
    }
}

public sealed class RestrictRecordValidator : AbstractValidator<RestrictRecordCommand>
{
    public RestrictRecordValidator()
    {
        RuleFor(c => c.RecordType).Must(t => RestrictableRecordTypes.All.Contains(t)).WithMessage(RestrictableRecordTypes.ChooseOne);
        RuleFor(c => c.RecordId).NotEmpty();
        RuleFor(c => c.Category).Must(c => RestrictionCategories.Parse(c) is not null)
            .WithMessage("Choose Sensitive or Internal. Juvenile is worked out from the record, and Sealed follows a court order.");
        RuleFor(c => c.Reason).NotEmpty().WithMessage("Give the reason.").MaximumLength(RecordRestriction.ReasonMaxLength);
    }
}

public sealed class LiftRecordRestrictionValidator : AbstractValidator<LiftRecordRestrictionCommand>
{
    public LiftRecordRestrictionValidator()
    {
        RuleFor(c => c.RecordType).Must(t => RestrictableRecordTypes.All.Contains(t)).WithMessage(RestrictableRecordTypes.ChooseOne);
        RuleFor(c => c.RecordId).NotEmpty();
        RuleFor(c => c.Category).Must(c => RestrictionCategories.Parse(c) is not null)
            .WithMessage("Choose Sensitive or Internal. Juvenile is worked out from the record, and Sealed follows a court order.");
        RuleFor(c => c.Reason).NotEmpty().WithMessage("Give the reason.").MaximumLength(RecordRestriction.ReasonMaxLength);
    }
}

public sealed class SetRecordAccessListValidator : AbstractValidator<SetRecordAccessListCommand>
{
    /// <summary>More than this many entries is a mistake, not a need-to-know list.</summary>
    public const int MaxEntries = 200;

    public SetRecordAccessListValidator()
    {
        RuleFor(c => c.RecordType).Must(t => RestrictableRecordTypes.All.Contains(t)).WithMessage(RestrictableRecordTypes.ChooseOne);
        RuleFor(c => c.RecordId).NotEmpty();
        RuleFor(c => c.UserIds).Cascade(CascadeMode.Stop).NotNull().Must(ids => ids.Count <= MaxEntries).WithMessage($"Name at most {MaxEntries} users.");
        RuleFor(c => c.UnitIds).Cascade(CascadeMode.Stop).NotNull().Must(ids => ids.Count <= MaxEntries).WithMessage($"Name at most {MaxEntries} units.");
        RuleForEach(c => c.UserIds).NotEmpty();
        RuleForEach(c => c.UnitIds).NotEmpty();
        RuleFor(c => c.FromUserIds).Must(ids => ids is null || ids.Count <= MaxEntries).WithMessage($"Name at most {MaxEntries} users.");
        RuleFor(c => c.FromUnitIds).Must(ids => ids is null || ids.Count <= MaxEntries).WithMessage($"Name at most {MaxEntries} units.");
    }
}

public static class RecordAccessListCodes
{
    /// <summary>The list is not the one its change started from (409): read it again.</summary>
    public const string Changed = "record.access-list.changed";
}

/// <summary>The record a restriction request names, as its user can see it.</summary>
internal sealed record RestrictableRecord(string RecordType, Guid Id, Guid JurisdictionId, Guid AgencyId, long? RecordNumber, Guid? OwningUnitId = null);

internal static class RestrictableRecords
{
    /// <summary>
    /// The record, if it is of the active agency, of a type the user can read, and visible to them now (its restrictions
    /// and their part in it); otherwise "not found", answered as for an id that does not exist (D17).
    /// </summary>
    public static async Task<RestrictableRecord> FindAsync(IApplicationDbContext db, string recordType, Guid recordId, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var record = recordType switch
        {
            RestrictableRecordTypes.Incident => await db.Incidents.AsNoTracking().WhereVisibleTo(access).Where(r => r.Id == recordId)
                .Select(r => new RestrictableRecord(RestrictableRecordTypes.Incident, r.Id, r.JurisdictionId, r.AgencyId, r.RecordNumber, r.OwningUnitId))
                .FirstOrDefaultAsync(cancellationToken),
            RestrictableRecordTypes.Arrest => await db.Arrests.AsNoTracking().WhereVisibleTo(access).Where(r => r.Id == recordId)
                .Select(r => new RestrictableRecord(RestrictableRecordTypes.Arrest, r.Id, r.JurisdictionId, r.AgencyId, r.RecordNumber, r.OwningUnitId))
                .FirstOrDefaultAsync(cancellationToken),
            RestrictableRecordTypes.Citation => await db.Citations.AsNoTracking().WhereVisibleTo(access).Where(r => r.Id == recordId)
                .Select(r => new RestrictableRecord(RestrictableRecordTypes.Citation, r.Id, r.JurisdictionId, r.AgencyId, (long?)r.RecordNumber, r.OwningUnitId))
                .FirstOrDefaultAsync(cancellationToken),
            RestrictableRecordTypes.FieldContact => await db.FieldContacts.AsNoTracking().WhereVisibleTo(access).Where(r => r.Id == recordId)
                .Select(r => new RestrictableRecord(RestrictableRecordTypes.FieldContact, r.Id, r.JurisdictionId, r.AgencyId, (long?)r.RecordNumber, r.OwningUnitId))
                .FirstOrDefaultAsync(cancellationToken),
            _ => null,
        };
        if (record is null || record.AgencyId != access.AgencyId)
            throw new InvalidOperationException($"{RestrictableRecordTypes.Title(recordType)} record not found.");
        return record;
    }

    /// <summary>The record as <see cref="FindAsync"/> finds it, or null for one it does not: what a read answers as "not found".</summary>
    public static async Task<RestrictableRecord?> FindOrNullAsync(IApplicationDbContext db, string recordType, Guid recordId, CancellationToken cancellationToken)
    {
        try
        {
            return await FindAsync(db, recordType, recordId, cancellationToken);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether the user holds <c>record.restrict</c> at a scope covering the record, as the pipeline checks it for the commands
    /// (roadmap 1.3, PR 5), so a screen offers nothing the server refuses. The categories it carries are the caller's to check.
    /// </summary>
    public static Task<bool> MayRestrictAsync(IApplicationDbContext db, ICurrentUserContext currentUser, RestrictableRecord record, CancellationToken cancellationToken) =>
        RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.RecordRestrict, RecordTarget.Owner(record.RecordType, record.Id), cancellationToken);

    /// <summary>A change row for the record, as the restriction stamper writes the Juvenile flag's.</summary>
    public static AuditLogReadModel ChangeRow(RestrictableRecord record, string action, string message, object payload, Guid userId, DateTime now) =>
        AuditLogReadModel.CreateAccess(new AuditAccessEntry
        {
            Category = AuditCategories.Change,
            ActionType = action,
            EventType = action,
            Outcome = AuditOutcomes.Succeeded,
            Severity = "Information",
            OccurredOnUtc = now,
            JurisdictionId = record.JurisdictionId,
            AgencyId = record.AgencyId,
            UserId = userId,
            Source = AuditSources.System,
            Subjects = [new AuditSubject(record.RecordType, record.Id, record.RecordNumber)],
            Message = message,
            Payload = System.Text.Json.JsonSerializer.Serialize(payload),
        }, userDisplayName: null);

    public const string NoListCode = "record.access-list.not-restricted";

    /// <summary>The record's flags as stored now (Juvenile computed, the ledger's categories, Sealed).</summary>
    public static async Task<RecordRestrictions> FlagsAsync(IApplicationDbContext db, Guid recordId, CancellationToken cancellationToken) =>
        (RecordRestrictions)(await db.RestrictedRecords
            .Where(r => r.RecordId == recordId)
            .Select(r => (int?)r.Restrictions)
            .FirstOrDefaultAsync(cancellationToken) ?? 0);

    /// <summary>
    /// Refuses unless the user holds the permission for every category in <paramref name="categories"/> at a scope that
    /// reaches the record (D37: nobody gives what they do not hold): agency-wide, or at unit or division scope for a record
    /// their unit or division owns, or no unit owns (roadmap 1.3, PR 5, third part, now that <c>record.restrict</c> takes a
    /// scope and the pipeline checks it against the record). A part in the record (author, contributor, a place on its list)
    /// does not count.
    /// </summary>
    public static void RequireQualifies(RecordAccess access, RecordRestrictions categories, RestrictableRecord record, string what)
    {
        if (access.UnqualifiedOn((int)categories, record.OwningUnitId) != 0)
            throw new UnauthorizedAccessException(
                $"You can {what} only for a record whose restrictions you hold the permissions for, at a scope that reaches it ({string.Join(", ", RestrictionCategories.Names(categories))}).");
    }

    /// <summary>
    /// Releases the record's lock when its holder may no longer see it (spec, "Categories and who qualifies": applying a
    /// restriction releases the record's lock if its holder no longer qualifies). Run after the change is saved, so the
    /// holder's sight is decided by the flags, grants and list that save stamped; the release is a save of its own, audited
    /// by its lock event and by a row naming the holder. A holder who may still see the record keeps their lock.
    /// </summary>
    /// <remarks>
    /// The record is read past the Visibility filter: the user whose change this is may have lost sight of it themselves
    /// (lifting the last restriction ends a list they saw it through), and the holder's lock must still go.
    /// </remarks>
    public static async Task ReleaseLockIfHolderCannotSeeAsync(
        IApplicationDbContext db, IUserRecordAccess users, RestrictableRecord record, Guid userId, CancellationToken cancellationToken)
    {
        (Guid? Holder, Action<Guid> Release)? target = record.RecordType switch
        {
            RestrictableRecordTypes.Incident => await db.Incidents.IgnoreQueryFilters([QueryFilterNames.Visibility])
                .FirstOrDefaultAsync(r => r.Id == record.Id && r.AgencyId == record.AgencyId, cancellationToken) is { } incident
                ? (incident.LockedByUserId, incident.ReleaseLockOfHolderWhoCannotSee) : null,
            RestrictableRecordTypes.Arrest => await db.Arrests.IgnoreQueryFilters([QueryFilterNames.Visibility])
                .FirstOrDefaultAsync(r => r.Id == record.Id && r.AgencyId == record.AgencyId, cancellationToken) is { } arrest
                ? (arrest.LockedByUserId, arrest.ReleaseLockOfHolderWhoCannotSee) : null,
            RestrictableRecordTypes.Citation => await db.Citations.IgnoreQueryFilters([QueryFilterNames.Visibility])
                .FirstOrDefaultAsync(r => r.Id == record.Id && r.AgencyId == record.AgencyId, cancellationToken) is { } citation
                ? (citation.LockedByUserId, citation.ReleaseLockOfHolderWhoCannotSee) : null,
            RestrictableRecordTypes.FieldContact => await db.FieldContacts.IgnoreQueryFilters([QueryFilterNames.Visibility])
                .FirstOrDefaultAsync(r => r.Id == record.Id && r.AgencyId == record.AgencyId, cancellationToken) is { } contact
                ? (contact.LockedByUserId, contact.ReleaseLockOfHolderWhoCannotSee) : null,
            _ => null,
        };
        if (target is not { Holder: { } holder } || holder == Guid.Empty)
            return;

        // The record's own read model carries its owning unit, which decides the holder's unit and division grants (PR 5).
        var access = (await users.ForAsync(record.AgencyId, holder, cancellationToken))
            .WithRestrictionSources(db.RestrictedRecords, db.RecordAccessGrants, db.RecordAccessListEntries,
                // A contact past its period that a report or a hold keeps is one the holder still sees (1.17, D19).
                fieldContactKeeping: db.Access.FieldContactKeeping);
        var sees = record.RecordType switch
        {
            RestrictableRecordTypes.Incident => await db.IncidentReadModels.AsNoTracking().WhereVisibleTo(access)
                .AnyAsync(r => r.Id == record.Id, cancellationToken),
            RestrictableRecordTypes.Arrest => await db.ArrestReadModels.AsNoTracking().WhereVisibleTo(access)
                .AnyAsync(r => r.Id == record.Id, cancellationToken),
            RestrictableRecordTypes.Citation => await db.CitationReadModels.AsNoTracking().WhereVisibleTo(access)
                .AnyAsync(r => r.Id == record.Id, cancellationToken),
            _ => await db.FieldContactReadModels.AsNoTracking().WhereVisibleTo(access)
                .AnyAsync(r => r.Id == record.Id, cancellationToken),
        };
        if (sees)
            return;

        target.Value.Release(userId);
        db.AuditLogReadModels.Add(ChangeRow(record, "RecordLockReleased",
            $"The {RestrictableRecordTypes.Noun(record.RecordType)}'s lock was released: the user who held it may no longer see it.",
            new { lockHolderUserId = holder }, userId, DateTime.UtcNow));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // The holder renewed or released the lock as this ran. The change is made already and must not be answered
            // as a conflict; the lock stays, their next save is refused as "not found", and it lapses on its own.
        }
    }

    public static Guid RequireUser(ITenantProvider tenant)
    {
        var userId = tenant.GetUserId();
        return userId == Guid.Empty ? throw new UnauthorizedAccessException("Sign in to change who may see a record.") : userId;
    }
}

/// <summary>
/// Who is told why a record is restricted (roadmap 1.3R PR 10). Whoever took part in a record, its author first, still opens it
/// once it is marked, and is told that it is: a reason ("complaint against the reporting officer"), who gave it and who else
/// may look are for the people whose role opens that kind of record, by the test that decides who may lift it
/// (<see cref="RecordAccess.UnqualifiedOn"/>), and for whoever lifted the mark themselves. Whoever applied it keeps what they
/// wrote, and is not told who lifted it or why. A part in the record or a place on its list does not count.
/// </summary>
internal static class RestrictionDetails
{
    /// <summary>
    /// The names of people on a record's list and history. Whoever manages users (<c>admin.users</c>, which shows emails)
    /// tells an account with an email for a name by it, so as to take the right one off the list.
    /// </summary>
    public static Task<Dictionary<Guid, string>> ListNamesAsync(
        IUserLookupService users, ICurrentUserContext currentUser, IReadOnlyList<Guid> userIds, Guid jurisdictionId,
        CancellationToken cancellationToken) =>
        currentUser.HasPermission(Permissions.AdminUsers)
            ? users.GetNamesAsHeldAsync(userIds, jurisdictionId, cancellationToken)
            : users.GetNamesInJurisdictionAsync(userIds, jurisdictionId, cancellationToken);

    /// <summary>Whether the reader is given this entry of the ledger, one already lifted included.</summary>
    public static bool Shows(RecordAccess access, Guid readerId, RecordRestriction entry, Guid? owningUnitId) =>
        (readerId != Guid.Empty && entry.AppliedBy == readerId) || ShowsLift(access, readerId, entry, owningUnitId);

    /// <summary>Whether the reader is given who lifted the entry and why, of one they are shown.</summary>
    public static bool ShowsLift(RecordAccess access, Guid readerId, RecordRestriction entry, Guid? owningUnitId) =>
        (readerId != Guid.Empty && entry.LiftedBy == readerId) || Opens(access, entry.Flag, owningUnitId);

    /// <summary>Whether the reader's role opens a mark of this kind on the record.</summary>
    public static bool Opens(RecordAccess access, RecordRestrictions mark, Guid? owningUnitId) =>
        access.UnqualifiedOn((int)mark, owningUnitId) == 0;

    /// <summary>Whether the reader is given the list: their role opens every mark a person put on the record.</summary>
    public static bool ShowsList(RecordAccess access, RecordRestrictions carried, Guid? owningUnitId) =>
        access.UnqualifiedOn((int)(carried & (RecordRestrictions.Sensitive | RecordRestrictions.Internal)), owningUnitId) == 0;
}

public sealed class GetRecordRestrictionMarksHandler(IApplicationDbContext db, ICurrentUserContext currentUser)
    : IRequestHandler<GetRecordRestrictionMarksQuery, RecordRestrictionMarksDto?>
{
    public async Task<RecordRestrictionMarksDto?> Handle(GetRecordRestrictionMarksQuery request, CancellationToken cancellationToken)
    {
        if (await RestrictableRecords.FindOrNullAsync(db, request.RecordType, request.RecordId, cancellationToken) is not { } record)
            return null;
        var flags = await RestrictableRecords.FlagsAsync(db, record.Id, cancellationToken);
        return new RecordRestrictionMarksDto(
            RestrictionCategories.Names(flags),
            db.Access.UnqualifiedOn((int)flags, record.OwningUnitId) == 0
                && await RestrictableRecords.MayRestrictAsync(db, currentUser, record, cancellationToken));
    }
}

public sealed class GetAccessListChoicesHandler(IApplicationDbContext db, ITenantProvider tenant, IUserDirectory directory)
    : IRequestHandler<GetAccessListChoicesQuery, AccessListChoicesDto>
{
    public async Task<AccessListChoicesDto> Handle(GetAccessListChoicesQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        if (agencyId == Guid.Empty)
            return new AccessListChoicesDto([], []);

        var users = await Roles.Queries.AgencyUsers.ListAsync(directory, tenant, cancellationToken);
        var badges = await db.Personnel.AsNoTracking().Where(p => p.AgencyId == agencyId && p.BadgeNumber != null)
            .ToDictionaryAsync(p => p.UserId, p => p.BadgeNumber, cancellationToken);
        // A unit's parent is active while it is (OrgUnit.Deactivate), so the active ones hold every name needed.
        var units = await db.OrgUnits.AsNoTracking().Where(u => u.AgencyId == agencyId && u.IsActive).ToListAsync(cancellationToken);
        var names = units.ToDictionary(u => u.Id, u => u.Name);

        return new AccessListChoicesDto(
            users.Where(u => u.IsActive && u.HasName)
                .OrderBy(u => u.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(u => u.UserId)
                .Select(u => new AccessListUserChoiceDto(u.UserId, u.DisplayName, badges.GetValueOrDefault(u.UserId)))
                .ToList(),
            Organization.Queries.OrganizationDtos.InTreeOrder(units)
                .Select(u => new AccessListUnitChoiceDto(u.Id, u.Name, u.ParentId is { } parent ? names.GetValueOrDefault(parent) : null))
                .ToList());
    }
}

public sealed class GetRecordRestrictionsHandler(
    IApplicationDbContext db,
    ICurrentUserContext currentUser,
    ITenantProvider tenant,
    IUserLookupService users) : IRequestHandler<GetRecordRestrictionsQuery, RecordRestrictionsDto?>
{
    public async Task<RecordRestrictionsDto?> Handle(GetRecordRestrictionsQuery request, CancellationToken cancellationToken)
    {
        if (await RestrictableRecords.FindOrNullAsync(db, request.RecordType, request.RecordId, cancellationToken) is not { } record)
            return null;

        // The list before the marks: one put on in between then withholds the list, rather than showing whom it brought.
        var listed = await db.RecordAccessListEntries.AsNoTracking()
            .Where(e => e.RecordId == record.Id && e.AgencyId == record.AgencyId)
            .OrderBy(e => e.AddedAtUtc)
            .ToListAsync(cancellationToken);
        var flags = await RestrictableRecords.FlagsAsync(db, record.Id, cancellationToken);
        var ledger = await db.RecordRestrictionLedger.AsNoTracking()
            .Where(r => r.RecordId == record.Id && r.AgencyId == record.AgencyId)
            .OrderBy(r => r.AppliedAtUtc)
            .ToListAsync(cancellationToken);

        // What this reader is told of it (RestrictionDetails): the rest never leaves here, names included.
        var access = db.Access;
        var readerId = tenant.GetUserId();
        var shown = ledger.Where(r => RestrictionDetails.Shows(access, readerId, r, record.OwningUnitId)).ToList();
        var showsList = RestrictionDetails.ShowsList(access, flags, record.OwningUnitId);
        bool LiftTold(RecordRestriction r) => r.LiftedBy is not null && RestrictionDetails.ShowsLift(access, readerId, r, record.OwningUnitId);
        // Whether or not anybody is on the list, or the answer would say that nobody is.
        var withheld = !showsList || ledger.Any(r => r.IsActive && !shown.Contains(r));
        if (!showsList)
            listed = [];

        var userIds = shown.Select(r => r.AppliedBy)
            .Concat(shown.Where(LiftTold).Select(r => r.LiftedBy!.Value))
            .Concat(listed.Where(e => e.UserId is not null).Select(e => e.UserId!.Value))
            .Distinct()
            .ToList();
        var names = await RestrictionDetails.ListNamesAsync(users, currentUser, userIds, record.JurisdictionId, cancellationToken);
        var unitIds = listed.Where(e => e.UnitId is not null).Select(e => e.UnitId!.Value).Distinct().ToList();
        var units = await db.OrgUnits.AsNoTracking()
            .Where(u => u.AgencyId == record.AgencyId && unitIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken);

        string Name(Guid id) => names.TryGetValue(id, out var name) ? name : "Unknown user";
        static IReadOnlyList<string>? LimitedTo(RecordAccessListEntry entry) =>
            entry.LimitedTo is { } only ? RestrictionCategories.Names((RecordRestrictions)only) : null;
        // As the commands check: record.restrict at a scope covering the record, and each category at a scope reaching it.
        var restricts = await RestrictableRecords.MayRestrictAsync(db, currentUser, record, cancellationToken);

        return new RecordRestrictionsDto(
            record.RecordType,
            record.Id,
            record.RecordNumber,
            RestrictionCategories.Names(flags),
            shown.Select(r => new RecordRestrictionEntryDto(
                r.Id, r.Flag.ToString(), r.Reason, r.AppliedBy, Name(r.AppliedBy), r.AppliedAtUtc,
                LiftTold(r) ? r.LiftedBy : null, LiftTold(r) ? Name(r.LiftedBy!.Value) : null, r.LiftedAtUtc, LiftTold(r) ? r.LiftReason : null)).ToList(),
            listed.Where(e => e.UserId is not null)
                .Select(e => new RecordAccessListUserDto(e.UserId!.Value, Name(e.UserId!.Value), e.AddedAtUtc, LimitedTo(e))).ToList(),
            listed.Where(e => e.UnitId is not null)
                .Select(e => new RecordAccessListUnitDto(e.UnitId!.Value, units.GetValueOrDefault(e.UnitId!.Value, "Unknown unit"), e.AddedAtUtc, LimitedTo(e))).ToList(),
            // The requests' own checks, so a screen offers nothing the server refuses.
            restricts && access.UnqualifiedOn((int)flags, record.OwningUnitId) == 0,
            restricts
                ? ledger.Where(r => r.IsActive && RestrictionDetails.Opens(access, r.Flag, record.OwningUnitId))
                    .Select(r => r.Flag.ToString()).Distinct().ToList()
                : [],
            withheld,
            RecordRestriction.ByHand.Where(m => RestrictionDetails.Opens(access, m, record.OwningUnitId)).Select(m => m.ToString()).ToList());
    }
}

public sealed class RestrictRecordHandler(IApplicationDbContext db, ITenantProvider tenant, IUserRecordAccess users) : IRequestHandler<RestrictRecordCommand>
{
    public async Task Handle(RestrictRecordCommand request, CancellationToken cancellationToken)
    {
        var userId = RestrictableRecords.RequireUser(tenant);
        var category = RestrictionCategories.Parse(request.Category)!.Value;
        var record = await RestrictableRecords.FindAsync(db, request.RecordType, request.RecordId, cancellationToken);

        // The person applying goes on the record's list (below), so, as for setting the list, they must hold every category
        // it carries already: someone who sees a Juvenile record only through their part in it cannot list themselves.
        var carried = await RestrictableRecords.FlagsAsync(db, record.Id, cancellationToken);
        RestrictableRecords.RequireQualifies(db.Access, carried, record, "mark it");

        var flag = (int)category;
        if (await db.RecordRestrictionLedger.AnyAsync(r => r.RecordId == record.Id && r.Category == flag && r.LiftedAtUtc == null, cancellationToken))
            throw new DomainException(RecordRestriction.AlreadyAppliedCode, $"This record is already {category}.");

        var now = DateTime.UtcNow;
        var entry = RecordRestriction.Apply(record.JurisdictionId, record.AgencyId, record.RecordType, record.Id, category, request.Reason, userId, now);
        db.RecordRestrictionLedger.Add(entry);

        // The person applying it keeps sight of it (spec, "Categories and who qualifies"): they go on the access list, and
        // the list's change is audited as any other is.
        var own = await db.RecordAccessListEntries.FirstOrDefaultAsync(e => e.RecordId == record.Id && e.UserId == userId, cancellationToken);
        if (own is null)
        {
            db.RecordAccessListEntries.Add(RecordAccessListEntry.ForUser(record.JurisdictionId, record.AgencyId, record.RecordType, record.Id, userId, userId, now));
            db.AuditLogReadModels.Add(RestrictableRecords.ChangeRow(record, "RecordAccessListChanged",
                $"The {RestrictableRecordTypes.Noun(record.RecordType)}'s access list changed: the person marking it was added.",
                new { usersAdded = new[] { userId }, usersRemoved = Array.Empty<Guid>(), unitsAdded = Array.Empty<Guid>(), unitsRemoved = Array.Empty<Guid>() },
                userId, now));
        }
        // One a copied list let past some categories only (roadmap 1.17, A9) is let past what the record carries from now on,
        // all of which they hold or are applying.
        else if (own.LimitedTo is { } limited && !((RecordRestrictions)limited).HasFlag(carried | category))
        {
            own.AlsoPast(carried | category);
            db.AuditLogReadModels.Add(RestrictableRecords.ChangeRow(record, "RecordAccessListChanged",
                $"The {RestrictableRecordTypes.Noun(record.RecordType)}'s access list changed: the person marking it, on it already, is let past more of its restrictions.",
                new
                {
                    listedUserId = userId,
                    limitedToBefore = RestrictionCategories.Names((RecordRestrictions)limited),
                    limitedToNow = RestrictionCategories.Names((RecordRestrictions)limited | carried | category),
                },
                userId, now));
        }

        // The reason stays in the ledger, for those whose role opens the category (RestrictionDetails); the audit row names the category.
        db.AuditLogReadModels.Add(RestrictableRecords.ChangeRow(record, "RecordRestrictionApplied",
            $"The {RestrictableRecordTypes.Noun(record.RecordType)} was marked {category}.",
            new { restriction = category.ToString(), computed = false, ledgerEntryId = entry.Id }, userId, now));
        await db.SaveChangesAsync(cancellationToken);
        await RestrictableRecords.ReleaseLockIfHolderCannotSeeAsync(db, users, record, userId, cancellationToken);
    }
}

public sealed class LiftRecordRestrictionHandler(IApplicationDbContext db, ITenantProvider tenant, IUserRecordAccess users) : IRequestHandler<LiftRecordRestrictionCommand>
{
    public async Task Handle(LiftRecordRestrictionCommand request, CancellationToken cancellationToken)
    {
        var userId = RestrictableRecords.RequireUser(tenant);
        var category = RestrictionCategories.Parse(request.Category)!.Value;
        var record = await RestrictableRecords.FindAsync(db, request.RecordType, request.RecordId, cancellationToken);

        // Lifting opens the record to everyone the category kept out, so only a holder of its permission lifts it.
        RestrictableRecords.RequireQualifies(db.Access, category, record, $"lift {category}");

        var flag = (int)category;
        var active = await db.RecordRestrictionLedger
            .Where(r => r.RecordId == record.Id && r.LiftedAtUtc == null)
            .ToListAsync(cancellationToken);
        var entry = active.FirstOrDefault(r => r.Category == flag)
            ?? throw new DomainException(RecordRestriction.NotAppliedCode, $"This record is not {category}.");

        var now = DateTime.UtcNow;
        entry.Lift(request.Reason, userId, now);
        db.AuditLogReadModels.Add(RestrictableRecords.ChangeRow(record, "RecordRestrictionLifted",
            $"The {RestrictableRecordTypes.Noun(record.RecordType)} is no longer {category}.",
            new { restriction = category.ToString(), computed = false, ledgerEntryId = entry.Id }, userId, now));

        // The last restriction a person applied is lifted: its access list ends with it, so nobody keeps a place on it
        // that a later restriction (a computed Juvenile one) would honour.
        if (active.Count == 1)
        {
            var listed = await db.RecordAccessListEntries
                .Where(e => e.RecordId == record.Id && e.AgencyId == record.AgencyId)
                .ToListAsync(cancellationToken);
            if (listed.Count > 0)
            {
                db.RecordAccessListEntries.RemoveRange(listed);
                db.AuditLogReadModels.Add(RestrictableRecords.ChangeRow(record, "RecordAccessListChanged",
                    $"The {RestrictableRecordTypes.Noun(record.RecordType)}'s access list ended with its last restriction.",
                    new
                    {
                        usersAdded = Array.Empty<Guid>(),
                        usersRemoved = listed.Where(e => e.UserId is not null).Select(e => e.UserId),
                        unitsAdded = Array.Empty<Guid>(),
                        unitsRemoved = listed.Where(e => e.UnitId is not null).Select(e => e.UnitId),
                    }, userId, now));
            }
        }
        else
        {
            // Entries that let their user or unit past some categories only (a unit's default, a copied list) let nobody past the
            // one lifted any more, and one left with nothing goes: it showed nobody the record since, and named the mark.
            var limited = await db.RecordAccessListEntries
                .Where(e => e.RecordId == record.Id && e.AgencyId == record.AgencyId && (e.LimitedTo & flag) != 0)
                .ToListAsync(cancellationToken);
            var ended = limited.Where(e => !e.NoLongerPast(category)).ToList();
            if (ended.Count > 0)
            {
                db.RecordAccessListEntries.RemoveRange(ended);
                db.AuditLogReadModels.Add(RestrictableRecords.ChangeRow(record, "RecordAccessListChanged",
                    $"The {RestrictableRecordTypes.Noun(record.RecordType)}'s access list changed: what let past {category} only ended with it.",
                    new
                    {
                        usersAdded = Array.Empty<Guid>(),
                        usersRemoved = ended.Where(e => e.UserId is not null).Select(e => e.UserId),
                        unitsAdded = Array.Empty<Guid>(),
                        unitsRemoved = ended.Where(e => e.UnitId is not null).Select(e => e.UnitId),
                    }, userId, now));
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        // The list ending with the last restriction can take a listed holder's sight of a record that is also Juvenile.
        await RestrictableRecords.ReleaseLockIfHolderCannotSeeAsync(db, users, record, userId, cancellationToken);
    }
}

public sealed class SetRecordAccessListHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IUserLookupService users,
    IUserDirectory directory,
    IUserRecordAccess access,
    ICurrentUserContext currentUser) : IRequestHandler<SetRecordAccessListCommand>
{
    public async Task Handle(SetRecordAccessListCommand request, CancellationToken cancellationToken)
    {
        var userId = RestrictableRecords.RequireUser(tenant);
        var record = await RestrictableRecords.FindAsync(db, request.RecordType, request.RecordId, cancellationToken);

        // A list belongs to a restriction a person applied, and is set only by someone who holds every category the
        // record carries now: it gives no one more than its setter may see. (A list stays when a computed restriction is
        // added later, as the spec's table has it: its users then see a record its setter may not, until it is lifted.)
        if (!await db.RecordRestrictionLedger.AnyAsync(r => r.RecordId == record.Id && r.LiftedAtUtc == null, cancellationToken))
            throw new DomainException(RestrictableRecords.NoListCode,
                "Only a record marked Sensitive or Internal has an access list. Mark it first.");
        RestrictableRecords.RequireQualifies(db.Access, await RestrictableRecords.FlagsAsync(db, record.Id, cancellationToken), record,
            "change who may see it");

        var wantedUsers = request.UserIds.Distinct().ToList();
        var wantedUnits = request.UnitIds.Distinct().ToList();

        var current = await db.RecordAccessListEntries
            .Where(e => e.RecordId == record.Id && e.AgencyId == record.AgencyId)
            .ToListAsync(cancellationToken);
        if ((request.FromUserIds is { } fromUsers && !fromUsers.ToHashSet().SetEquals(current.Where(e => e.UserId is not null).Select(e => e.UserId!.Value)))
            || (request.FromUnitIds is { } fromUnits && !fromUnits.ToHashSet().SetEquals(current.Where(e => e.UnitId is not null).Select(e => e.UnitId!.Value))))
            throw new DomainException(RecordAccessListCodes.Changed,
                "Somebody else changed this list since you opened it. Nothing was saved.");

        // Only the agency's own users and active units: an access list never reaches outside the agency. A user who works here
        // without it being their home agency is one of them, as the person marking a record goes on its list whatever theirs is.
        var strangers = new List<Guid>();
        foreach (var id in wantedUsers)
        {
            if (await users.GetAgencyIdAsync(id, cancellationToken) != record.AgencyId
                && !await directory.BelongsToAgencyAsync(id, record.AgencyId, cancellationToken))
                strangers.Add(id);
        }
        var activeUnits = await db.OrgUnits.AsNoTracking()
            .Where(u => u.AgencyId == record.AgencyId && u.IsActive && wantedUnits.Contains(u.Id))
            .Select(u => u.Id)
            .ToListAsync(cancellationToken);
        var closedUnits = wantedUnits.Except(activeUnits).ToList();
        if (strangers.Count + closedUnits.Count > 0)
            throw new ValidationException(await RefusalsAsync(record, current, strangers, closedUnits, cancellationToken));

        var now = DateTime.UtcNow;
        var removedUsers = current.Where(e => e.UserId is { } u && !wantedUsers.Contains(u)).ToList();
        var removedUnits = current.Where(e => e.UnitId is { } u && !wantedUnits.Contains(u)).ToList();
        var addedUsers = wantedUsers.Where(u => !current.Any(e => e.UserId == u)).ToList();
        var addedUnits = wantedUnits.Where(u => !current.Any(e => e.UnitId == u)).ToList();
        if (removedUsers.Count + removedUnits.Count + addedUsers.Count + addedUnits.Count == 0)
            return;

        foreach (var entry in removedUsers.Concat(removedUnits))
            db.RecordAccessListEntries.Remove(entry);
        foreach (var id in addedUsers)
            db.RecordAccessListEntries.Add(RecordAccessListEntry.ForUser(record.JurisdictionId, record.AgencyId, record.RecordType, record.Id, id, userId, now));
        foreach (var id in addedUnits)
            db.RecordAccessListEntries.Add(RecordAccessListEntry.ForUnit(record.JurisdictionId, record.AgencyId, record.RecordType, record.Id, id, userId, now));

        db.AuditLogReadModels.Add(RestrictableRecords.ChangeRow(record, "RecordAccessListChanged",
            $"The {RestrictableRecordTypes.Noun(record.RecordType)}'s access list changed.",
            new
            {
                usersAdded = addedUsers,
                usersRemoved = removedUsers.Select(e => e.UserId),
                unitsAdded = addedUnits,
                unitsRemoved = removedUnits.Select(e => e.UnitId),
            }, userId, now));
        await db.SaveChangesAsync(cancellationToken);
        await RestrictableRecords.ReleaseLockIfHolderCannotSeeAsync(db, access, record, userId, cancellationToken);
    }

    /// <summary>
    /// What is wrong with the list sent. Somebody who left the agency, or a unit since closed, may be on it from before: they are
    /// named, as the list names them to whoever may set it, so the person saving it knows whom to take off. An id that was not
    /// on the list is told of no further than that it cannot be chosen.
    /// </summary>
    private async Task<IReadOnlyList<FluentValidation.Results.ValidationFailure>> RefusalsAsync(
        RestrictableRecord record, IReadOnlyList<RecordAccessListEntry> current, IReadOnlyList<Guid> strangers, IReadOnlyList<Guid> closedUnits,
        CancellationToken cancellationToken)
    {
        var refusals = new List<FluentValidation.Results.ValidationFailure>();
        var left = strangers.Where(id => current.Any(e => e.UserId == id)).ToList();
        if (left.Count < strangers.Count)
            refusals.Add(new(nameof(SetRecordAccessListCommand.UserIds), "Choose users of your agency."));
        if (left.Count > 0)
        {
            var names = await RestrictionDetails.ListNamesAsync(users, currentUser, left, record.JurisdictionId, cancellationToken);
            refusals.AddRange(left.Select(id => new FluentValidation.Results.ValidationFailure(nameof(SetRecordAccessListCommand.UserIds),
                $"{names.GetValueOrDefault(id, "Somebody on the list")} is no longer a user of your agency. Take them off the list.")));
        }
        var ended = closedUnits.Where(id => current.Any(e => e.UnitId == id)).ToList();
        if (ended.Count < closedUnits.Count)
            refusals.Add(new(nameof(SetRecordAccessListCommand.UnitIds), "Choose active units of your agency."));
        if (ended.Count > 0)
        {
            var names = await db.OrgUnits.AsNoTracking()
                .Where(u => u.AgencyId == record.AgencyId && ended.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken);
            refusals.AddRange(ended.Select(id => new FluentValidation.Results.ValidationFailure(nameof(SetRecordAccessListCommand.UnitIds),
                $"{names.GetValueOrDefault(id, "A unit on the list")} is no longer an active unit. Take it off the list.")));
        }
        return refusals;
    }
}
