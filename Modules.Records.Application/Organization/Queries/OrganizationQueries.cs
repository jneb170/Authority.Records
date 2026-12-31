using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions.Audit;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Users;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities.Organization;

namespace Modules.Records.Application.Organization.Queries;

/// <summary>
/// One unit of the agency's structure. <see cref="Depth"/> is 0 at the top. <see cref="Version"/> is what
/// <c>UpdateOrgUnitCommand</c> expects back. <see cref="DefaultRestriction"/> is <c>Sensitive</c> or <c>Internal</c> when the
/// records it owns carry that restriction from their creation (roadmap 1.3, PR 4c), else null; its reason is in the audit
/// trail and on each record's ledger, not here.
/// </summary>
public sealed record OrgUnitDto(
    Guid Id,
    Guid? ParentId,
    string Name,
    string? Code,
    OrgUnitKind Kind,
    string? TypeLabel,
    bool IsActive,
    int Depth,
    long Version,
    string? DefaultRestriction);

/// <summary>One of the agency's shifts.</summary>
public sealed record ShiftDto(Guid Id, string Name, TimeOnly StartsAt, TimeOnly EndsAt, bool CrossesMidnight, bool IsActive, long Version);

/// <summary>
/// One dated assignment, with its unit's and shift's names. <see cref="Version"/> is what ending or cancelling it sends back: that of
/// all the person's assignments together, so any change of them since this was read is seen.
/// </summary>
public sealed record UnitAssignmentDto(
    Guid Id,
    Guid UserId,
    Guid UnitId,
    string UnitName,
    AssignmentPosition Position,
    AssignmentKind Kind,
    Guid? ShiftId,
    string? ShiftName,
    DateOnly StartsOn,
    DateOnly? EndsOn,
    bool IsCancelled,
    bool IsCurrent,
    long Version);

/// <summary>
/// One of the agency's users with the unit of their primary assignment today, if any. <see cref="Email"/> and
/// <see cref="Roles"/> are given only to a reader who also holds <c>admin.users</c>, as on the Users page: managing the
/// structure does not need to know who holds which role. <see cref="BadgeNumber"/> is their badge or ID number in the
/// agency (officers of record, post-MVP item 1), or null. <see cref="UnitEndsOn"/> is the nearest last day, today or later, of any
/// unit assignment of theirs, one still to start included, and <see cref="RoleEndsOn"/> that of the roles assigned to them (the
/// owner's ruling of 9 December, 1.3R); null when none ends, and the roles' for a reader without <c>admin.users</c> as well.
/// <see cref="Affiliation"/> says whether they are agency personnel (CJIS IA-4(4), 1.3R PR 5c), null while nobody has, and for a reader
/// without <c>admin.users</c>, who sets it. <see cref="HasHomeAgency"/> is false for a jurisdiction administrator, a member of the agency
/// whom only Super users manage: nobody gives one a role for dates, or marks one. It says what they hold, so it is null for a reader
/// without <c>admin.users</c>, as their roles are withheld.
/// </summary>
public sealed record PersonnelDto(
    Guid UserId,
    string DisplayName,
    string? Email,
    bool IsActive,
    IReadOnlyList<string> Roles,
    Guid? PrimaryUnitId,
    string? PrimaryUnitName,
    string? BadgeNumber = null,
    DateOnly? UnitEndsOn = null,
    DateOnly? RoleEndsOn = null,
    UserAffiliation? Affiliation = null,
    bool? HasHomeAgency = null);

/// <summary>A member of a unit on a date.</summary>
public sealed record UnitMemberDto(Guid UserId, string DisplayName, UnitAssignmentDto Assignment);

/// <summary>The active agency's units as a tree, parents before children, siblings by name (roadmap 1.3).</summary>
[RequiresPermission(Permissions.ConfigRead)]
[Audited(AuditKind.Reference)]
public sealed record GetOrgUnitsQuery(bool IncludeInactive = false) : IRequest<IReadOnlyList<OrgUnitDto>>;

/// <summary>The active agency's shifts, by start time.</summary>
[RequiresPermission(Permissions.ConfigRead)]
[Audited(AuditKind.Reference)]
public sealed record GetShiftsQuery(bool IncludeInactive = false) : IRequest<IReadOnlyList<ShiftDto>>;

/// <summary>The agency's users, assigned or not, with their primary unit today (roadmap 1.3), for the unit setup screen.</summary>
[RequiresPermission(Permissions.AdminOrg)]
[Audited(AuditKind.Admin)]
public sealed record GetPersonnelQuery : IRequest<IReadOnlyList<PersonnelDto>>;

/// <summary>
/// One of the agency's users as <see cref="GetPersonnelQuery"/> lists them, for the person screen (the owner's ruling of 13 December, Q3,
/// 1.3R). Anybody the list does not name is "User not found.".
/// </summary>
[RequiresPermission(Permissions.AdminOrg)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.User, SubjectKey = nameof(UserId))]
public sealed record GetPersonQuery(Guid UserId) : IRequest<PersonnelDto>;

/// <summary>Every assignment of one user in the active agency, cancelled ones included, newest first.</summary>
[RequiresPermission(Permissions.AdminOrg)]
[Audited(AuditKind.Admin)]
public sealed record GetUserAssignmentsQuery(Guid UserId) : IRequest<IReadOnlyList<UnitAssignmentDto>>;

/// <summary>Who is assigned to a unit on <paramref name="On"/> (today when null), with units beneath it when asked.</summary>
[RequiresPermission(Permissions.AdminOrg)]
[Audited(AuditKind.Admin)]
public sealed record GetUnitMembersQuery(Guid UnitId, DateOnly? On = null, bool IncludeUnitsBeneath = false) : IRequest<IReadOnlyList<UnitMemberDto>>;

public sealed class GetOrgUnitsHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<GetOrgUnitsQuery, IReadOnlyList<OrgUnitDto>>
{
    public async Task<IReadOnlyList<OrgUnitDto>> Handle(GetOrgUnitsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var units = await db.OrgUnits.AsNoTracking()
            .Where(u => u.AgencyId == agencyId && (request.IncludeInactive || u.IsActive))
            .ToListAsync(cancellationToken);
        return OrganizationDtos.InTreeOrder(units).Select(OrganizationDtos.ToDto).ToList();
    }
}

public sealed class GetShiftsHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<GetShiftsQuery, IReadOnlyList<ShiftDto>>
{
    public async Task<IReadOnlyList<ShiftDto>> Handle(GetShiftsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var shifts = await db.Shifts.AsNoTracking()
            .Where(s => s.AgencyId == agencyId && (request.IncludeInactive || s.IsActive))
            .ToListAsync(cancellationToken);
        return shifts.OrderBy(s => s.StartsAt).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Select(s => new ShiftDto(s.Id, s.Name, s.StartsAt, s.EndsAt, s.CrossesMidnight, s.IsActive, s.Version))
            .ToList();
    }
}

public sealed class GetPersonQueryValidator : AbstractValidator<GetPersonQuery>
{
    public GetPersonQueryValidator() => RuleFor(q => q.UserId).NotEqual(Guid.Empty);
}

public sealed class GetPersonnelHandler(PersonnelReading reading) : IRequestHandler<GetPersonnelQuery, IReadOnlyList<PersonnelDto>>
{
    public Task<IReadOnlyList<PersonnelDto>> Handle(GetPersonnelQuery request, CancellationToken cancellationToken) =>
        reading.ReadAsync(_ => true, cancellationToken);
}

public sealed class GetPersonHandler(PersonnelReading reading) : IRequestHandler<GetPersonQuery, PersonnelDto>
{
    public async Task<PersonnelDto> Handle(GetPersonQuery request, CancellationToken cancellationToken) =>
        (await reading.ReadAsync(u => u.UserId == request.UserId, cancellationToken)).SingleOrDefault() ?? throw UserAccountRefusals.NotFound();
}

/// <summary>
/// The agency's users as an <c>admin.org</c> holder reads them, all (<see cref="GetPersonnelQuery"/>) or one (<see cref="GetPersonQuery"/>):
/// the one copy of what such a reader is not shown.
/// </summary>
public sealed class PersonnelReading(
    IApplicationDbContext db, ITenantProvider tenant, IUserDirectory users, IUserOrganization organization,
    IUserAffiliations affiliations, ICurrentUserContext currentUser)
{
    public async Task<IReadOnlyList<PersonnelDto>> ReadAsync(Func<AgencyUserDto, bool> which, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var people = (await users.GetAgencyUsersAsync(agencyId, cancellationToken)).Where(which).ToList();
        if (people.Count == 0)
            return [];
        var unitNames = await db.OrgUnits.AsNoTracking().Where(u => u.AgencyId == agencyId)
            .ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken);

        var today = organization.TodayIn(agencyId);
        var records = await db.Personnel.AsNoTracking().Where(p => p.AgencyId == agencyId)
            .ToDictionaryAsync(p => p.UserId, cancellationToken);

        var managesUsers = currentUser.HasPermission(Permissions.AdminUsers);
        var markers = managesUsers ? await affiliations.GetAllAsync(agencyId, cancellationToken) : null;
        return people.Select(p =>
        {
            var primary = organization.For(agencyId, p.UserId).PrimaryUnitId;
            var name = OrganizationDtos.ShownName(p, managesUsers);
            var record = records.GetValueOrDefault(p.UserId);
            return new PersonnelDto(p.UserId, name, managesUsers ? p.Email : null, p.IsActive, managesUsers ? p.Roles : [],
                primary, primary is { } id ? unitNames.GetValueOrDefault(id) : null, record?.BadgeNumber,
                UnitEndsOn: record?.Assignments.Where(a => !a.IsCancelled && a.EndsOn >= today).Min(a => a.EndsOn),
                RoleEndsOn: managesUsers ? p.HeldFromToday.Min(h => h.EndsOn) : null,
                Affiliation: markers is not null && markers.TryGetValue(p.UserId, out var marker) ? marker : null,
                HasHomeAgency: managesUsers ? p.HasHomeAgency : null);
        })
        // By the name shown: the directory's order would place a row with no name by the email it does not show.
        .OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.UserId).ToList();
    }
}

public sealed class GetUserAssignmentsHandler(IApplicationDbContext db, ITenantProvider tenant, IUserOrganization organization)
    : IRequestHandler<GetUserAssignmentsQuery, IReadOnlyList<UnitAssignmentDto>>
{
    public async Task<IReadOnlyList<UnitAssignmentDto>> Handle(GetUserAssignmentsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var personnel = await db.Personnel.AsNoTracking()
            .FirstOrDefaultAsync(p => p.AgencyId == agencyId && p.UserId == request.UserId, cancellationToken);
        if (personnel is null)
            return [];

        var names = await OrganizationDtos.NamesAsync(db, agencyId, cancellationToken);
        var today = organization.TodayIn(agencyId);
        return personnel.Assignments
            .OrderByDescending(a => a.StartsOn).ThenBy(a => a.Kind)
            .Select(a => OrganizationDtos.ToDto(personnel, a, names, today))
            .ToList();
    }
}

public sealed class GetUnitMembersHandler(
    IApplicationDbContext db, ITenantProvider tenant, IUserDirectory users, IUserOrganization organization,
    ICurrentUserContext currentUser)
    : IRequestHandler<GetUnitMembersQuery, IReadOnlyList<UnitMemberDto>>
{
    public async Task<IReadOnlyList<UnitMemberDto>> Handle(GetUnitMembersQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var unit = await db.OrgUnits.AsNoTracking().FirstOrDefaultAsync(u => u.Id == request.UnitId && u.AgencyId == agencyId, cancellationToken)
                   ?? throw new InvalidOperationException("Unit record not found.");
        var on = request.On ?? organization.TodayIn(agencyId);

        var path = unit.Path;
        var unitIds = request.IncludeUnitsBeneath
            ? (await db.OrgUnits.AsNoTracking().Where(u => u.AgencyId == agencyId && u.Path.StartsWith(path)).Select(u => u.Id).ToListAsync(cancellationToken)).ToHashSet()
            : [unit.Id];

        var personnel = await db.Personnel.AsNoTracking().Where(p => p.AgencyId == agencyId).ToListAsync(cancellationToken);
        var names = await OrganizationDtos.NamesAsync(db, agencyId, cancellationToken);
        var managesUsers = currentUser.HasPermission(Permissions.AdminUsers);
        var people = (await users.GetAgencyUsersAsync(agencyId, cancellationToken))
            .ToDictionary(u => u.UserId, u => OrganizationDtos.ShownName(u, managesUsers));

        return personnel
            .SelectMany(p => p.Assignments.Where(a => unitIds.Contains(a.UnitId) && a.IsCurrentOn(on)).Select(a => (Person: p, a)))
            .Select(x => new UnitMemberDto(x.Person.UserId, people.GetValueOrDefault(x.Person.UserId) ?? "Unknown user",
                OrganizationDtos.ToDto(x.Person, x.a, names, organization.TodayIn(agencyId))))
            .OrderByDescending(m => m.Assignment.Position).ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

internal static class OrganizationDtos
{
    public const string UserWithoutName = "User without a name";

    /// <summary>
    /// A user's name as an <c>admin.org</c> holder sees it. A user with no name is listed by the directory's fallback, their
    /// email or sign-in name (often an email too); without <c>admin.users</c>, which shows emails, that would leak the
    /// email the lists otherwise hide, so they read "User without a name".
    /// </summary>
    public static string ShownName(AgencyUserDto user, bool managesUsers) =>
        managesUsers ? user.DisplayName : (user.HasName ? NameButNoEmail(user.DisplayName) : null) ?? UserWithoutName;

    /// <summary>
    /// A name as it is told to a reader who is not shown emails: null when it holds one. An account from before both names were
    /// required can have an email for a name, and not always the one it signs in with now; no person's name has an @.
    /// </summary>
    public static string? NameButNoEmail(string? name) => name is null || name.Contains('@') ? null : name;

    public static OrgUnitDto ToDto(OrgUnit u) => new(
        u.Id, u.ParentId, u.Name, u.Code, u.Kind, u.TypeLabel, u.IsActive, u.AncestorsAndSelf().Count - 1, u.Version,
        u.DefaultRestriction == Domain.Common.RecordRestrictions.None ? null : u.DefaultRestriction.ToString());

    /// <summary>Parents before children, siblings by name: a depth-first walk of the tree.</summary>
    public static IEnumerable<OrgUnit> InTreeOrder(IReadOnlyCollection<OrgUnit> units)
    {
        var byParent = units.ToLookup(u => u.ParentId);
        var ids = units.Select(u => u.Id).ToHashSet();
        // A unit whose parent is not in the list (inactive, filtered out) is shown at the top.
        var roots = units.Where(u => u.ParentId is null || !ids.Contains(u.ParentId.Value));
        foreach (var root in roots.OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase))
            foreach (var unit in Walk(root, byParent))
                yield return unit;
    }

    private static IEnumerable<OrgUnit> Walk(OrgUnit unit, ILookup<Guid?, OrgUnit> byParent)
    {
        yield return unit;
        foreach (var child in byParent[unit.Id].OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase))
            foreach (var descendant in Walk(child, byParent))
                yield return descendant;
    }

    public static async Task<(IReadOnlyDictionary<Guid, string> Units, IReadOnlyDictionary<Guid, string> Shifts)> NamesAsync(
        IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var units = await db.OrgUnits.AsNoTracking().Where(u => u.AgencyId == agencyId).ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken);
        var shifts = await db.Shifts.AsNoTracking().Where(s => s.AgencyId == agencyId).ToDictionaryAsync(s => s.Id, s => s.Name, cancellationToken);
        return (units, shifts);
    }

    public static UnitAssignmentDto ToDto(
        Personnel person, UnitAssignment a, (IReadOnlyDictionary<Guid, string> Units, IReadOnlyDictionary<Guid, string> Shifts) names, DateOnly today)
        => new(a.Id, person.UserId, a.UnitId, names.Units.GetValueOrDefault(a.UnitId) ?? "Unknown unit", a.Position, a.Kind,
            a.ShiftId, a.ShiftId is { } s ? names.Shifts.GetValueOrDefault(s) : null, a.StartsOn, a.EndsOn, a.IsCancelled, a.IsCurrentOn(today), person.Version);
}
