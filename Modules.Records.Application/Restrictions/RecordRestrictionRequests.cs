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

namespace Modules.Records.Application.Restrictions;

// Restrictions applied by a person and the access list (roadmap 1.3, PR 4c). Every request acts on an incident, arrest
// or citation of the active agency that its user can see now: a record they cannot see is answered as one that does not
// exist, whatever its restrictions (D17). None of them gives sight of a record: the person who applies Sensitive or
// Internal is put on the access list of a record they could already see, so it stays visible to them.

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

    /// <summary>The category names a record carries, Juvenile and Sealed included, in a fixed order.</summary>
    public static IReadOnlyList<string> Names(RecordRestrictions flags) =>
        new[] { RecordRestrictions.Juvenile, RecordRestrictions.Sealed, RecordRestrictions.Sensitive, RecordRestrictions.Internal }
            .Where(c => flags.HasFlag(c)).Select(c => c.ToString()).ToList();
}

/// <summary>A record's restrictions, the ledger of those people applied and lifted, and its access list.</summary>
/// <param name="Categories">What the record carries now: Juvenile (computed), Sensitive, Internal, Sealed.</param>
public sealed record RecordRestrictionsDto(
    string RecordType,
    Guid RecordId,
    long? RecordNumber,
    IReadOnlyList<string> Categories,
    IReadOnlyList<RecordRestrictionEntryDto> Ledger,
    IReadOnlyList<RecordAccessListUserDto> Users,
    IReadOnlyList<RecordAccessListUnitDto> Units,
    bool CanRestrict);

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

public sealed record RecordAccessListUserDto(Guid UserId, string Name, DateTime AddedAtUtc);

public sealed record RecordAccessListUnitDto(Guid UnitId, string Name, DateTime AddedAtUtc);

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

/// <summary>Applies Sensitive or Internal to a record the user can see, with a reason; the user goes on its access list.</summary>
[RequiresPermission(Permissions.RecordRestrict)]
[Audited(AuditKind.Change)]
public sealed record RestrictRecordCommand(string RecordType, Guid RecordId, string Category, string Reason) : IRequest, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(RecordType), RecordId)];
}

/// <summary>Lifts Sensitive or Internal from a record the user can see, with a reason. The ledger keeps the entry.</summary>
[RequiresPermission(Permissions.RecordRestrict)]
[Audited(AuditKind.Change)]
public sealed record LiftRecordRestrictionCommand(string RecordType, Guid RecordId, string Category, string Reason) : IRequest, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(RecordType), RecordId)];
}

/// <summary>
/// Replaces a record's access list with <paramref name="UserIds"/> (users of the active agency) and
/// <paramref name="UnitIds"/> (its active units). A user on the list sees the record whatever its restrictions; a unit
/// covers those assigned to it or to a unit beneath it, on the day they look.
/// </summary>
[RequiresPermission(Permissions.RecordRestrict)]
[Audited(AuditKind.Change)]
public sealed record SetRecordAccessListCommand(string RecordType, Guid RecordId, IReadOnlyList<Guid> UserIds, IReadOnlyList<Guid> UnitIds)
    : IRequest, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(RecordType), RecordId)];
}

public sealed class GetRecordRestrictionsValidator : AbstractValidator<GetRecordRestrictionsQuery>
{
    public GetRecordRestrictionsValidator()
    {
        RuleFor(c => c.RecordType).Must(t => RestrictableRecordTypes.All.Contains(t)).WithMessage("Choose an incident, an arrest or a citation.");
        RuleFor(c => c.RecordId).NotEmpty();
    }
}

public sealed class RestrictRecordValidator : AbstractValidator<RestrictRecordCommand>
{
    public RestrictRecordValidator()
    {
        RuleFor(c => c.RecordType).Must(t => RestrictableRecordTypes.All.Contains(t)).WithMessage("Choose an incident, an arrest or a citation.");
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
        RuleFor(c => c.RecordType).Must(t => RestrictableRecordTypes.All.Contains(t)).WithMessage("Choose an incident, an arrest or a citation.");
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
        RuleFor(c => c.RecordType).Must(t => RestrictableRecordTypes.All.Contains(t)).WithMessage("Choose an incident, an arrest or a citation.");
        RuleFor(c => c.RecordId).NotEmpty();
        RuleFor(c => c.UserIds).NotNull().Must(ids => ids.Count <= MaxEntries).WithMessage($"Name at most {MaxEntries} users.");
        RuleFor(c => c.UnitIds).NotNull().Must(ids => ids.Count <= MaxEntries).WithMessage($"Name at most {MaxEntries} units.");
        RuleForEach(c => c.UserIds).NotEmpty();
        RuleForEach(c => c.UnitIds).NotEmpty();
    }
}

/// <summary>The record a restriction request names, as its user can see it.</summary>
internal sealed record RestrictableRecord(string RecordType, Guid Id, Guid JurisdictionId, Guid AgencyId, long? RecordNumber);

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
                .Select(r => new RestrictableRecord(RestrictableRecordTypes.Incident, r.Id, r.JurisdictionId, r.AgencyId, r.RecordNumber))
                .FirstOrDefaultAsync(cancellationToken),
            RestrictableRecordTypes.Arrest => await db.Arrests.AsNoTracking().WhereVisibleTo(access).Where(r => r.Id == recordId)
                .Select(r => new RestrictableRecord(RestrictableRecordTypes.Arrest, r.Id, r.JurisdictionId, r.AgencyId, r.RecordNumber))
                .FirstOrDefaultAsync(cancellationToken),
            RestrictableRecordTypes.Citation => await db.Citations.AsNoTracking().WhereVisibleTo(access).Where(r => r.Id == recordId)
                .Select(r => new RestrictableRecord(RestrictableRecordTypes.Citation, r.Id, r.JurisdictionId, r.AgencyId, (long?)r.RecordNumber))
                .FirstOrDefaultAsync(cancellationToken),
            _ => null,
        };
        if (record is null || record.AgencyId != access.AgencyId)
            throw new InvalidOperationException($"{recordType} record not found.");
        return record;
    }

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

    public static Guid RequireUser(ITenantProvider tenant)
    {
        var userId = tenant.GetUserId();
        return userId == Guid.Empty ? throw new UnauthorizedAccessException("Sign in to change who may see a record.") : userId;
    }
}

public sealed class GetRecordRestrictionsHandler(
    IApplicationDbContext db,
    ICurrentUserContext currentUser,
    IUserLookupService users) : IRequestHandler<GetRecordRestrictionsQuery, RecordRestrictionsDto?>
{
    public async Task<RecordRestrictionsDto?> Handle(GetRecordRestrictionsQuery request, CancellationToken cancellationToken)
    {
        RestrictableRecord record;
        try
        {
            record = await RestrictableRecords.FindAsync(db, request.RecordType, request.RecordId, cancellationToken);
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        var flags = (RecordRestrictions)(await db.RestrictedRecords.AsNoTracking()
            .Where(r => r.RecordId == record.Id)
            .Select(r => (int?)r.Restrictions)
            .FirstOrDefaultAsync(cancellationToken) ?? 0);
        var ledger = await db.RecordRestrictionLedger.AsNoTracking()
            .Where(r => r.RecordId == record.Id && r.AgencyId == record.AgencyId)
            .OrderBy(r => r.AppliedAtUtc)
            .ToListAsync(cancellationToken);
        var listed = await db.RecordAccessListEntries.AsNoTracking()
            .Where(e => e.RecordId == record.Id && e.AgencyId == record.AgencyId)
            .OrderBy(e => e.AddedAtUtc)
            .ToListAsync(cancellationToken);

        var userIds = ledger.Select(r => r.AppliedBy)
            .Concat(ledger.Where(r => r.LiftedBy is not null).Select(r => r.LiftedBy!.Value))
            .Concat(listed.Where(e => e.UserId is not null).Select(e => e.UserId!.Value))
            .Distinct()
            .ToList();
        var names = await users.GetNamesInJurisdictionAsync(userIds, record.JurisdictionId, cancellationToken);
        var unitIds = listed.Where(e => e.UnitId is not null).Select(e => e.UnitId!.Value).Distinct().ToList();
        var units = await db.OrgUnits.AsNoTracking()
            .Where(u => u.AgencyId == record.AgencyId && unitIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken);

        string Name(Guid id) => names.TryGetValue(id, out var name) ? name : "Unknown user";

        return new RecordRestrictionsDto(
            record.RecordType,
            record.Id,
            record.RecordNumber,
            RestrictionCategories.Names(flags),
            ledger.Select(r => new RecordRestrictionEntryDto(
                r.Id, r.Flag.ToString(), r.Reason, r.AppliedBy, Name(r.AppliedBy), r.AppliedAtUtc,
                r.LiftedBy, r.LiftedBy is { } by ? Name(by) : null, r.LiftedAtUtc, r.LiftReason)).ToList(),
            listed.Where(e => e.UserId is not null)
                .Select(e => new RecordAccessListUserDto(e.UserId!.Value, Name(e.UserId!.Value), e.AddedAtUtc)).ToList(),
            listed.Where(e => e.UnitId is not null)
                .Select(e => new RecordAccessListUnitDto(e.UnitId!.Value, units.GetValueOrDefault(e.UnitId!.Value, "Unknown unit"), e.AddedAtUtc)).ToList(),
            currentUser.HasPermission(Permissions.RecordRestrict));
    }
}

public sealed class RestrictRecordHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<RestrictRecordCommand>
{
    public async Task Handle(RestrictRecordCommand request, CancellationToken cancellationToken)
    {
        var userId = RestrictableRecords.RequireUser(tenant);
        var category = RestrictionCategories.Parse(request.Category)!.Value;
        var record = await RestrictableRecords.FindAsync(db, request.RecordType, request.RecordId, cancellationToken);

        var flag = (int)category;
        if (await db.RecordRestrictionLedger.AnyAsync(r => r.RecordId == record.Id && r.Category == flag && r.LiftedAtUtc == null, cancellationToken))
            throw new DomainException(RecordRestriction.AlreadyAppliedCode, $"This record is already {category}.");

        var now = DateTime.UtcNow;
        var entry = RecordRestriction.Apply(record.JurisdictionId, record.AgencyId, record.RecordType, record.Id, category, request.Reason, userId, now);
        db.RecordRestrictionLedger.Add(entry);

        // The person applying it keeps sight of it (spec, "Categories and who qualifies"): they go on the access list.
        if (!await db.RecordAccessListEntries.AnyAsync(e => e.RecordId == record.Id && e.UserId == userId, cancellationToken))
            db.RecordAccessListEntries.Add(RecordAccessListEntry.ForUser(record.JurisdictionId, record.AgencyId, record.RecordType, record.Id, userId, userId, now));

        // The reason stays in the ledger, which only those who see the record read; the audit row names the category.
        db.AuditLogReadModels.Add(RestrictableRecords.ChangeRow(record, "RecordRestrictionApplied",
            $"The {record.RecordType.ToLowerInvariant()} was marked {category}.",
            new { restriction = category.ToString(), computed = false, ledgerEntryId = entry.Id }, userId, now));
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class LiftRecordRestrictionHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<LiftRecordRestrictionCommand>
{
    public async Task Handle(LiftRecordRestrictionCommand request, CancellationToken cancellationToken)
    {
        var userId = RestrictableRecords.RequireUser(tenant);
        var category = RestrictionCategories.Parse(request.Category)!.Value;
        var record = await RestrictableRecords.FindAsync(db, request.RecordType, request.RecordId, cancellationToken);

        var flag = (int)category;
        var entry = await db.RecordRestrictionLedger
            .FirstOrDefaultAsync(r => r.RecordId == record.Id && r.Category == flag && r.LiftedAtUtc == null, cancellationToken)
            ?? throw new DomainException(RecordRestriction.NotAppliedCode, $"This record is not {category}.");

        var now = DateTime.UtcNow;
        entry.Lift(request.Reason, userId, now);
        db.AuditLogReadModels.Add(RestrictableRecords.ChangeRow(record, "RecordRestrictionLifted",
            $"The {record.RecordType.ToLowerInvariant()} is no longer {category}.",
            new { restriction = category.ToString(), computed = false, ledgerEntryId = entry.Id }, userId, now));
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class SetRecordAccessListHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IUserLookupService users) : IRequestHandler<SetRecordAccessListCommand>
{
    public async Task Handle(SetRecordAccessListCommand request, CancellationToken cancellationToken)
    {
        var userId = RestrictableRecords.RequireUser(tenant);
        var record = await RestrictableRecords.FindAsync(db, request.RecordType, request.RecordId, cancellationToken);

        var wantedUsers = request.UserIds.Distinct().ToList();
        var wantedUnits = request.UnitIds.Distinct().ToList();

        // Only the agency's own users and active units: an access list never reaches outside the agency.
        foreach (var id in wantedUsers)
        {
            if (await users.GetAgencyIdAsync(id, cancellationToken) != record.AgencyId)
                throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(request.UserIds), "Choose users of your agency.")]);
        }
        var activeUnits = await db.OrgUnits.AsNoTracking()
            .Where(u => u.AgencyId == record.AgencyId && u.IsActive && wantedUnits.Contains(u.Id))
            .Select(u => u.Id)
            .ToListAsync(cancellationToken);
        if (activeUnits.Count != wantedUnits.Count)
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(request.UnitIds), "Choose active units of your agency.")]);

        var current = await db.RecordAccessListEntries
            .Where(e => e.RecordId == record.Id && e.AgencyId == record.AgencyId)
            .ToListAsync(cancellationToken);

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
            $"The {record.RecordType.ToLowerInvariant()}'s access list changed.",
            new
            {
                usersAdded = addedUsers,
                usersRemoved = removedUsers.Select(e => e.UserId),
                unitsAdded = addedUnits,
                unitsRemoved = removedUnits.Select(e => e.UnitId),
            }, userId, now));
        await db.SaveChangesAsync(cancellationToken);
    }
}
