using System.Text.Json.Serialization;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Organization.Queries;
using Modules.Records.Application.Users;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles.Queries.GetUserRoleAssignments;

/// <summary>
/// The roles of one of the agency's people there (roadmap 1.3R PR 5b): their standing roles, held in every agency of theirs on every
/// day, and every role assigned to them in this agency for dates, what is over, revoked or cancelled included; and whether they are
/// agency personnel (PR 5c), which whoever manages them sets. A user the caller does not manage, or who is not of the agency, is "User
/// not found.".
/// </summary>
[RequiresPermission(Permissions.AdminUsers)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.User, SubjectKey = nameof(UserId))]
public sealed record GetUserRoleAssignmentsQuery(Guid UserId) : IRequest<UserRoleAssignmentsDto>;

/// <summary>A person's roles in the agency.</summary>
/// <param name="Today">Today in the agency's time zone, which each <see cref="RoleAssignmentDto.State"/> is told by.</param>
/// <param name="Assignments">Latest start first.</param>
/// <param name="Affiliation">Whether they are agency personnel (R27, CJIS IA-4(4)); null while nobody has said.</param>
/// <param name="DisplayName">"User without a name" for somebody with none set, never the account's email field. An old account whose
/// first name is its email reads as that to whoever manages users, and as "User without a name" to the access review.</param>
/// <param name="IsActive">False for a deactivated account, which signs in to nothing whatever it holds.</param>
/// <param name="HasHomeAgency">False for a jurisdiction administrator, whom only Super users manage.</param>
/// <param name="IsProtectedDemoAccount">A demo account while the demo is on: its roles and its marker are not changed.</param>
public sealed record UserRoleAssignmentsDto(
    Guid UserId,
    string DisplayName,
    bool IsActive,
    bool HasHomeAgency,
    bool IsProtectedDemoAccount,
    DateOnly Today,
    IReadOnlyList<StandingRoleDto> StandingRoles,
    IReadOnlyList<RoleAssignmentDto> Assignments,
    UserAffiliation? Affiliation);

/// <summary>A role held for good, in every agency of the person's.</summary>
/// <param name="IsRetired">The agency retired it: it grants nothing there.</param>
public sealed record StandingRoleDto(string Role, string DisplayName, bool IsRetired);

/// <summary>Where an assignment stands today.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoleAssignmentState>))]
public enum RoleAssignmentState
{
    /// <summary>It starts on a later day.</summary>
    Upcoming,

    /// <summary>Today is one of its days.</summary>
    Current,

    /// <summary>Its last day has passed.</summary>
    Ended,

    /// <summary>It was stopped at once, on its last day as given here.</summary>
    Revoked,

    /// <summary>It was called off before it started, or on the day it did.</summary>
    Cancelled,
}

/// <summary>A role given to somebody in the agency from <paramref name="StartsOn"/> to <paramref name="EndsOn"/>, its last day; for good when null.</summary>
/// <param name="IsInactive">The agency retired the role, or no longer has it: it grants nothing.</param>
/// <param name="AssignedBy">Who gave it; null for somebody with no name set, or no longer there, and to the access review for an old
/// account whose name is an email.</param>
/// <param name="ChangedBy">Who revoked or cancelled it, or else last set its last day nearer; null when nobody did, or as for <paramref name="AssignedBy"/>.</param>
/// <param name="ChangedAtUtc">When they did; null when nobody did.</param>
/// <param name="Version">What a change of it sends back.</param>
public sealed record RoleAssignmentDto(
    Guid Id,
    string Role,
    string DisplayName,
    bool IsInactive,
    DateOnly StartsOn,
    DateOnly? EndsOn,
    RoleAssignmentState State,
    string? AssignedBy,
    DateTime AssignedAtUtc,
    string? ChangedBy,
    DateTime? ChangedAtUtc,
    long Version);

public sealed class GetUserRoleAssignmentsQueryValidator : AbstractValidator<GetUserRoleAssignmentsQuery>
{
    public GetUserRoleAssignmentsQueryValidator() => RuleFor(q => q.UserId).NotEqual(Guid.Empty);
}

public sealed class GetUserRoleAssignmentsHandler(ITenantProvider tenant, RoleAssignmentRequests requests, UserRoleReading reading)
    : IRequestHandler<GetUserRoleAssignmentsQuery, UserRoleAssignmentsDto>
{
    public async Task<UserRoleAssignmentsDto> Handle(GetUserRoleAssignmentsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var user = await requests.FindUserAsync(agencyId, request.UserId, cancellationToken) ?? throw UserAccountRefusals.NotFound();
        return await reading.ReadAsync(agencyId, user, cancellationToken);
    }
}

/// <summary>
/// A person's roles in an agency, standing and for dates, for whoever manages them (<see cref="GetUserRoleAssignmentsQuery"/>) and
/// whoever reviews access (<c>GetReviewPersonRolesQuery</c>), who each find the person first.
/// </summary>
public sealed class UserRoleReading(
    ITenantProvider tenant,
    IRoleAssignments assignments,
    IAgencyRolePermissions roles,
    IUserOrganization organization,
    IUserAffiliations affiliations,
    IUserAccountAdministration accounts,
    IUserLookupService names)
{
    public async Task<UserRoleAssignmentsDto> ReadAsync(Guid agencyId, UserRoleAccount user, CancellationToken cancellationToken)
    {
        var today = organization.TodayIn(agencyId);
        var active = roles.ActiveRoles(agencyId).ToHashSet(StringComparer.Ordinal);
        var assigned = await assignments.OfUserAsync(agencyId, user.UserId, cancellationToken);
        // As held: whoever manages users may tell an account with an email for a name by it, and the access review's read
        // (GetReviewPersonRolesHandler) takes such a name out again.
        var people = await names.GetNamesAsHeldAsync(
            assigned.SelectMany(a => new[] { a.AssignedByUserId, ChangeOf(a).By ?? Guid.Empty }).Where(id => id != Guid.Empty)
                .Append(user.UserId).Distinct(),
            tenant.GetJurisdictionId(), cancellationToken);

        return new UserRoleAssignmentsDto(
            user.UserId,
            people.GetValueOrDefault(user.UserId) ?? OrganizationDtos.UserWithoutName,
            user.IsActive,
            user.HomeAgencyId != Guid.Empty,
            await accounts.IsProtectedDemoAccountAsync(user.UserId),
            today,
            user.Roles.Select(role => new StandingRoleDto(role, roles.NameOf(agencyId, role), !active.Contains(role))).ToList(),
            assigned.Select(a =>
            {
                var (changedBy, changedAt) = ChangeOf(a);
                return new RoleAssignmentDto(a.Id, a.Role, roles.NameOf(agencyId, a.Role), !active.Contains(a.Role), a.StartsOn, a.EndsOn,
                    StateOf(a, today), people.GetValueOrDefault(a.AssignedByUserId), a.AssignedAtUtc,
                    changedBy is { } by ? people.GetValueOrDefault(by) : null, changedAt, a.Version);
            }).ToList(),
            await affiliations.GetAsync(agencyId, user.UserId, cancellationToken));
    }

    private static (Guid? By, DateTime? AtUtc) ChangeOf(RoleAssignmentDetails a) =>
        a.CancelledAtUtc is not null ? (a.CancelledByUserId, a.CancelledAtUtc)
        : a.RevokedAtUtc is not null ? (a.RevokedByUserId, a.RevokedAtUtc)
        : (a.EndedByUserId, a.EndedAtUtc);

    private static RoleAssignmentState StateOf(RoleAssignmentDetails a, DateOnly today) =>
        a.CancelledAtUtc is not null ? RoleAssignmentState.Cancelled
        : a.RevokedAtUtc is not null ? RoleAssignmentState.Revoked
        : a.EndsOn < today ? RoleAssignmentState.Ended
        : a.StartsOn > today ? RoleAssignmentState.Upcoming
        : RoleAssignmentState.Current;
}
