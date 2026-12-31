using Modules.Records.Application.Common;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Organization.Queries;
using Modules.Records.Application.Roles.Queries.GetAgencyRoles;
using Modules.Records.Application.Roles.Queries.GetEffectiveAccess;
using Modules.Records.Application.Roles.Queries.GetRoleHolders;
using Modules.Records.Application.Roles.Queries.GetUserRoleAssignments;
using Modules.Records.Application.Users;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Roles.Queries.AccessReview;

// Who may do what in the agency, for whoever reviews it and changes none of it (roadmap 1.3R PR 5b, question 11; CJIS AC-2, AC-6(7)):
// the holders of audit.read, such as Command and Auditor. Each is a request of its own, since a request needs one permission, and
// answers as the one that admin.roles or admin.users opens does. The people are those of the other reviews (AgencyUsers).

/// <summary>
/// The agency's roles with what each holds, in <see cref="IAgencyRolePermissions.ActiveRoles"/> order, retired ones last and only when
/// asked for.
/// </summary>
[RequiresPermission(Permissions.AuditRead)]
[Audited(AuditKind.Admin)]
public sealed record GetReviewRolesQuery(bool IncludeRetired = false) : IRequest<IReadOnlyList<ReviewRoleDto>>;

/// <summary>A role under review: <see cref="AgencyRoleDto"/> without what only its editor needs.</summary>
/// <param name="Role">Its key, which never changes.</param>
/// <param name="Kind"><c>Default</c> or <c>Custom</c>.</param>
/// <param name="BasedOn">The default role a custom one was copied from; null when it was made empty, and for a default role.</param>
/// <param name="IsCustomized">What it holds is not the product's default.</param>
/// <param name="Grants">What it holds, a retired one too, which grants none of it.</param>
public sealed record ReviewRoleDto(
    string Role, string DisplayName, string Description, string Kind, string? BasedOn, bool IsRetired, bool IsCustomized,
    IReadOnlyList<ReviewGrantDto> Grants);

/// <summary>
/// A permission of a role under review, at its scope as <see cref="RoleGrantDto"/> has it, with the catalogue's words for it and the module it
/// belongs to: whoever reviews access does not read the catalogue itself, which only a role's editor needs.
/// </summary>
public sealed record ReviewGrantDto(string Permission, string Scope, string Description, string Module, string ModuleName);

/// <summary>Who holds one of the agency's roles on a day, today or later, as <see cref="GetRoleHoldersQuery"/> answers.</summary>
[RequiresPermission(Permissions.AuditRead)]
[Audited(AuditKind.Admin)]
public sealed record GetReviewRoleHoldersQuery([property: AuditKeep] string Role, DateOnly? On = null) : IRequest<RoleHoldersDto>;

/// <summary>
/// The agency's people, active and not, a page at a time, each with the roles they hold today and from later days (the owner's
/// ruling of 9 December: whoever reviews access has no other list to reach a person from). Everybody on the page is named in the audit row.
/// </summary>
[RequiresPermission(Permissions.AuditRead)]
[Audited(AuditKind.Admin)]
public sealed record GetReviewPeopleQuery(int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<ReviewPersonDto>>;

/// <summary>One of the agency's people under review.</summary>
/// <param name="DisplayName">"User without a name" for somebody with none set, unless the reader holds <c>admin.users</c>, which alone shows emails.</param>
/// <param name="IsActive">False for a deactivated account, which signs in to nothing whatever it holds.</param>
/// <param name="HasHomeAgency">False for a member with no home agency of their own, whom only Super users manage.</param>
/// <param name="Affiliation">Whether they are agency personnel (R27, CJIS IA-4(4)); null while nobody has said.</param>
public sealed record ReviewPersonDto(
    Guid UserId, string DisplayName, bool IsActive, bool HasHomeAgency, IReadOnlyList<HeldRoleDto> HeldRoles, UserAffiliation? Affiliation)
    : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.User, UserId);
}

/// <summary>
/// The roles of one of the agency's people there, with every one ever assigned to them for dates and who gave and took it, as
/// <see cref="GetUserRoleAssignmentsQuery"/> answers for whoever manages them.
/// </summary>
[RequiresPermission(Permissions.AuditRead)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.User, SubjectKey = nameof(UserId))]
public sealed record GetReviewPersonRolesQuery(Guid UserId) : IRequest<UserRoleAssignmentsDto>;

/// <summary>What one of the agency's people may do there, as <see cref="GetEffectiveAccessQuery"/> answers.</summary>
[RequiresPermission(Permissions.AuditRead)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.User, SubjectKey = nameof(UserId))]
public sealed record GetReviewPersonAccessQuery(Guid UserId) : IRequest<EffectiveAccessDto>;

public sealed class GetReviewRoleHoldersQueryValidator : AbstractValidator<GetReviewRoleHoldersQuery>
{
    public GetReviewRoleHoldersQueryValidator() => RuleFor(q => q.Role).NotEmpty();
}

public sealed class GetReviewPeopleQueryValidator : AbstractValidator<GetReviewPeopleQuery>
{
    public GetReviewPeopleQueryValidator() => this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
}

public sealed class GetReviewPersonRolesQueryValidator : AbstractValidator<GetReviewPersonRolesQuery>
{
    public GetReviewPersonRolesQueryValidator() => RuleFor(q => q.UserId).NotEqual(Guid.Empty);
}

public sealed class GetReviewPersonAccessQueryValidator : AbstractValidator<GetReviewPersonAccessQuery>
{
    public GetReviewPersonAccessQueryValidator() => RuleFor(q => q.UserId).NotEqual(Guid.Empty);
}

public sealed class GetReviewRolesHandler(IRequestHandler<GetAgencyRolesQuery, IReadOnlyList<AgencyRoleDto>> roles)
    : IRequestHandler<GetReviewRolesQuery, IReadOnlyList<ReviewRoleDto>>
{
    public async Task<IReadOnlyList<ReviewRoleDto>> Handle(GetReviewRolesQuery request, CancellationToken cancellationToken) =>
        [.. (await roles.Handle(new GetAgencyRolesQuery(request.IncludeRetired), cancellationToken))
            .OrderBy(r => r.IsRetired)
            .Select(r => new ReviewRoleDto(
                r.Name, r.DisplayName, r.Description, r.Kind, r.BasedOn, r.IsRetired, r.IsCustomized, [.. r.Grants.Select(InWords)]))];

    private static ReviewGrantDto InWords(RoleGrantDto grant)
    {
        var module = ModuleCatalog.ForPermission(grant.Permission)
                     ?? throw new InvalidOperationException($"The permission {grant.Permission} belongs to no module.");
        return new ReviewGrantDto(grant.Permission, grant.Scope, UserAccessReading.InfoOf(grant.Permission).Description, module.Key, module.Name);
    }
}

public sealed class GetReviewRoleHoldersHandler(IRequestHandler<GetRoleHoldersQuery, RoleHoldersDto> holders)
    : IRequestHandler<GetReviewRoleHoldersQuery, RoleHoldersDto>
{
    public Task<RoleHoldersDto> Handle(GetReviewRoleHoldersQuery request, CancellationToken cancellationToken) =>
        holders.Handle(new GetRoleHoldersQuery(request.Role, request.On), cancellationToken);
}

public sealed class GetReviewPeopleHandler(
    ITenantProvider tenant, IUserDirectory users, IAgencyRolePermissions roles, IUserAffiliations affiliations, ICurrentUserContext currentUser)
    : IRequestHandler<GetReviewPeopleQuery, PagedResult<ReviewPersonDto>>
{
    public async Task<PagedResult<ReviewPersonDto>> Handle(GetReviewPeopleQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var managesUsers = currentUser.HasPermission(Permissions.AdminUsers);
        // By the name shown, so its place in the list says nothing of an email that is not.
        var all = (await AgencyUsers.ListAsync(users, tenant, cancellationToken))
            .Select(u => (User: u, Name: OrganizationDtos.ShownName(u, managesUsers)))
            .OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(u => u.User.UserId)
            .ToList();

        var markers = await affiliations.GetAllAsync(agencyId, cancellationToken);
        var lastPage = Math.Max(1, (int)Math.Ceiling(all.Count / (double)request.PageSize));
        var page = Math.Clamp(request.PageNumber, 1, lastPage);
        return new PagedResult<ReviewPersonDto>(
            all.Skip((page - 1) * request.PageSize).Take(request.PageSize)
                .Select(u => new ReviewPersonDto(
                    u.User.UserId, u.Name, u.User.IsActive, u.User.HasHomeAgency, UserAccessReading.RolesOf(roles, agencyId, u.User),
                    markers.TryGetValue(u.User.UserId, out var marker) ? marker : null))
                .ToList(),
            all.Count, page, request.PageSize);
    }
}

public sealed class GetReviewPersonRolesHandler(ITenantProvider tenant, IUserDirectory users, IUserRoleStore store, UserRoleReading reading)
    : IRequestHandler<GetReviewPersonRolesQuery, UserRoleAssignmentsDto>
{
    public async Task<UserRoleAssignmentsDto> Handle(GetReviewPersonRolesQuery request, CancellationToken cancellationToken)
    {
        var user = await AgencyUsers.FindAsync(users, tenant, request.UserId, cancellationToken);
        var account = await store.FindAsync(request.UserId, cancellationToken) ?? throw UserAccountRefusals.NotFound();
        var read = await reading.ReadAsync(tenant.GetAgencyId(), account, cancellationToken);
        // Never by an email, neither them nor whoever gave or changed a role, even to a reader who also manages users and whom the
        // list may show one: an account whose name is an email reads as one with no name.
        return read with
        {
            DisplayName = OrganizationDtos.ShownName(user, managesUsers: false),
            Assignments = [.. read.Assignments.Select(a => a with
            {
                AssignedBy = AccountNames.NameButNoEmail(a.AssignedBy),
                ChangedBy = AccountNames.NameButNoEmail(a.ChangedBy),
            })],
        };
    }
}

public sealed class GetReviewPersonAccessHandler(IRequestHandler<GetEffectiveAccessQuery, EffectiveAccessDto> access)
    : IRequestHandler<GetReviewPersonAccessQuery, EffectiveAccessDto>
{
    public Task<EffectiveAccessDto> Handle(GetReviewPersonAccessQuery request, CancellationToken cancellationToken) =>
        access.Handle(new GetEffectiveAccessQuery(request.UserId), cancellationToken);
}
