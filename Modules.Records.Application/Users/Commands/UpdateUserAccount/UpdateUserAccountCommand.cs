using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Roles;

namespace Modules.Records.Application.Users.Commands.UpdateUserAccount;

/// <summary>
/// Saves a user's account (classic B1a, <c>PUT /api/v1/users/{id}</c>) as the Users page's one Save does: names, e-mail,
/// active, home agency, agencies and roles, every field replaced (one left out is cleared, so send back what was read). The
/// user service keeps its rules: nobody changes their own roles (D27); a role or agency given must be one the administrator
/// holds there (D37); agencies outside the administrator's are kept as they are; changing the e-mail a reset goes to is held
/// to the account-takeover rule; restricted access given is recorded first; a change of access ends the user's sessions.
/// The roles are given and taken away as <c>SetUserRolesCommand</c> does (roadmap 1.3 PR 7b, <see cref="UserRoleAssignment"/>):
/// every rule is checked before anything is written, and the roles are written after the account. Only what no check can
/// foresee fails between the two (the warning row of restricted access given that cannot be written, 503; a change by
/// someone else meanwhile; a store error): the account is then saved and the roles are not, and the refusal says the grant
/// was not made, so saving again gives them. The warning row of a role given is not written ahead of the account, since the
/// account's own refusals (another user's e-mail address, an agency out of reach) would leave a row naming a grant never made;
/// a reactivation's is (below), since the account's save is the grant. Deactivating is refused for one's own
/// account and for a user whose roles grant more than the administrator holds (the owner's Q6 and Q2 of 13 December, #702),
/// and so are reactivating such a user and taking a role away from them (the owner's ruling of 13 December, about 14:29,
/// #705), and a deactivation or a role taken away that leaves one of the user's agencies with no administrator
/// (<see cref="LastAdministratorRule"/>).
/// A demo account is not deactivated while the demo runs (the owner's ruling of 12 December), nor its e-mail address changed
/// (the owner's ruling of 13 December, #702): any address other than the one stored, surrounding spaces aside, a change of
/// letter case included (the stored address and user name would take the new casing); nor its roles changed (the ruling of
/// about 14:29, #705, by the role writer's check); nor its agencies or home agency (the ruling of about 16:09, Q4).
/// The agency's separation rules apply to the whole change (roadmap 1.3 PR 7c, D27): no conflict an agency of the user's
/// enforces is added to, by roles, agencies or a reactivation; and a reactivation that gives back restricted access the
/// administrator does not hold is recorded first as the warning row of D27's Warn mode, or refused where an agency enforces
/// the rule (the ruling of about 16:09, Q3), as a role given is.
/// </summary>
[RequiresPermission(Permissions.AdminUsers)]
[PrivilegedFunction]
[Audited(AuditKind.Admin, Subject = AuditSubjects.User, SubjectKey = nameof(UserId))]
public sealed record UpdateUserAccountCommand(
    Guid UserId,
    [property: AuditRedact(AuditMask.Omit)] string FirstName,
    [property: AuditRedact(AuditMask.Omit)] string LastName,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.Email)] string Email,
    bool IsActive,
    Guid PrimaryAgencyId,
    [property: AuditKeep] IReadOnlyList<string> Roles,
    IReadOnlyList<Guid> AgencyIds) : IRequest<Unit>;

public sealed class UpdateUserAccountCommandValidator : AbstractValidator<UpdateUserAccountCommand>
{
    public UpdateUserAccountCommandValidator()
    {
        RuleFor(x => x.UserId).NotEqual(Guid.Empty);
        this.AddAccountRules(x => x.FirstName, x => x.LastName, x => x.Email, x => x.PrimaryAgencyId, x => x.Roles, x => x.AgencyIds);
    }
}

public sealed class UpdateUserAccountHandler(
    IUserAccountAdministration users,
    IUserRoleStore store,
    UserRoleAssignment assignment,
    IUserOrganization organization,
    LastAdministratorRule administrators) : IRequestHandler<UpdateUserAccountCommand, Unit>
{
    public async Task<Unit> Handle(UpdateUserAccountCommand request, CancellationToken cancellationToken)
    {
        var requestedAgencies = UserAccountInputRules.Agencies(request.AgencyIds);
        await using var serialized = await administrators.EnterForUserAsync(
            request.UserId, requestedAgencies.Append(request.PrimaryAgencyId), cancellationToken);

        // Only a user the administrator manages: any other is "not found", before any refusal could say they exist.
        var current = await users.FindManageableAsync(request.UserId) ?? throw UserAccountRefusals.NotFound();
        var deactivating = current.IsActive && !request.IsActive;
        var reactivating = !current.IsActive && request.IsActive;
        var emailChanged = !string.Equals(current.Email, request.Email.Trim(), StringComparison.Ordinal);
        var account = await store.FindAsync(request.UserId, cancellationToken) ?? throw UserAccountRefusals.NotFound();
        var (caller, reach) = await assignment.CallerAsync(cancellationToken);
        var agenciesChanged = AgenciesChange(account, current, request.PrimaryAgencyId, requestedAgencies, reach);
        if ((deactivating || emailChanged || agenciesChanged) && await users.IsProtectedDemoAccountAsync(request.UserId))
            throw new DemoAccountRefusedException(
                deactivating ? UserAccountRefusals.DemoAccountNotDeactivated
                : emailChanged ? UserAccountRefusals.DemoAccountEmailNotChanged
                : UserAccountRefusals.DemoAccountAgenciesNotChanged);

        if (deactivating)
        {
            // Not one's own account (Q6), nor one whose roles grant more than the administrator holds (Q2).
            assignment.ThrowIfOwnAccount(request.UserId, UserAccountRefusals.OwnDeactivation);
            await assignment.ThrowIfHoldsMoreAsync(account, UserRoleAssignmentRule.HoldsMore, cancellationToken);
        }
        else if (reactivating)
        {
            // Nor reactivated when their roles grant more (the owner's ruling of 13 December, about 14:29, #705): it would give
            // back everything those roles grant.
            await assignment.ThrowIfReactivatesMoreAsync(account, cancellationToken);
        }

        // The agencies the save takes the user out of, where every role they hold stops acting and one assigned to them ends (1.3R,
        // R29): not when their roles there grant more than the administrator holds (the owner's ruling of 13 December, about 16:09,
        // Q1, #706).
        var homeAfter = reach.Contains(account.HomeAgencyId) ? request.PrimaryAgencyId : account.HomeAgencyId;
        var leaving = account.Agencies
            .Where(a => reach.Contains(a) && a != homeAfter && !requestedAgencies.Contains(a))
            .ToList();
        if (leaving.Count > 0)
            await assignment.ThrowIfHoldsMoreInAsync(account, leaving, UserRoleAssignmentRule.HoldsMoreAgencyTakenAway, cancellationToken);

        // The roles are checked before anything is written, in every agency the user may belong to after the save: those they
        // belong to now and those the body adds where the administrator holds admin.users (one outside is refused by the save).
        var desiredRoles = UserAccountInputRules.Roles(request.Roles);
        var agenciesAfter = account.Agencies
            .Concat(requestedAgencies.Append(request.PrimaryAgencyId).Where(reach.Contains))
            .Distinct()
            .ToList();
        var change = await assignment.CheckAsync(account, desiredRoles, agenciesAfter, cancellationToken);

        // The separation rules over the whole change (PR 7c): the roles the user keeps, those assigned to them for dates with them,
        // given back by a reactivation in the agencies they belong to now, and given in each agency added (a role given is CheckAsync's), are refused where an
        // agency enforces user-admin-restricted; and no conflict an agency enforces is added to.
        var kept = account.Roles.Intersect(desiredRoles, StringComparer.Ordinal).ToList();
        var givenBack = reactivating ? UserRoleAssignmentRule.HeldBy(account with { Roles = kept }, organization) : [];
        await assignment.ThrowIfRestrictedAccessEnforcedAsync(caller, givenBack, RestrictedAccessGrant.Reactivation, cancellationToken);
        await assignment.ThrowIfRestrictedAccessEnforcedAsync(
            caller, Grants(kept, agenciesAfter.Except(account.Agencies)), RestrictedAccessGrant.RoleGiven, cancellationToken);
        await assignment.ThrowIfConflictsAsync(
            account, change.After with { IsActive = request.IsActive, Agencies = agenciesAfter }, cancellationToken);

        await administrators.ThrowIfLeftWithoutAsync(
            account,
            change.After with { IsActive = request.IsActive, HomeAgencyId = homeAfter, Agencies = account.Agencies.Except(leaving).ToList() },
            cancellationToken);

        // A reactivation that gives back restricted access the administrator does not hold is recorded first, as a role given
        // is (D27's Warn mode; the owner's ruling of 13 December, about 16:09, Q3): before the save, so the grant is never made
        // unrecorded; a refusal of the save after it leaves a warning about a reactivation not made, which errs on the side of
        // the record.
        await assignment.RecordRestrictedAccessGivenAsync(caller, request.UserId, givenBack, RestrictedAccessGrant.Reactivation, cancellationToken);

        var refusals = await users.UpdateAsync(request.UserId, new UserAccountChanges(
            request.FirstName.Trim(),
            request.LastName.Trim(),
            request.Email.Trim(),
            request.IsActive,
            request.PrimaryAgencyId,
            requestedAgencies));

        // Past the check above, an agency refused is one the body names.
        UserAccountRefusals.ThrowIfAny(refusals, UserAccountRefusals.OutsideAgency.IsTheBodys);

        if (change.IsChange)
        {
            // Then the roles, checked again against the agencies the user now belongs to, which are also those the warning row
            // of restricted access given names.
            var saved = await store.FindAsync(request.UserId, cancellationToken) ?? throw UserAccountRefusals.NotFound();
            await assignment.ApplyAsync(await assignment.CheckAsync(saved, desiredRoles, saved.Agencies, cancellationToken), cancellationToken);
        }

        return Unit.Value;
    }

    /// <summary>Each of <paramref name="roleNames"/> in each of <paramref name="agencyIds"/>.</summary>
    private static List<(string Role, Guid AgencyId)> Grants(IEnumerable<string> roleNames, IEnumerable<Guid> agencyIds)
    {
        var agencyList = agencyIds.Where(a => a != Guid.Empty).Distinct().ToList();
        return roleNames.SelectMany(role => agencyList.Select(agency => (role, agency))).ToList();
    }

    /// <summary>
    /// Whether the save changes the user's agencies or home agency, as the user service will apply it: the agencies the caller
    /// reaches are replaced by those the body names there (one the body names outside them, that the user is not in, is refused
    /// by the service, so it counts as a change), the others are kept; the home agency changes only when it is one the caller
    /// reaches.
    /// </summary>
    private static bool AgenciesChange(
        UserRoleAccount account, ManagedUserDto current, Guid requestedHome, IReadOnlyCollection<Guid> requested, IReadOnlySet<Guid> reach)
    {
        if (account.HomeAgencyId != requestedHome && reach.Contains(account.HomeAgencyId))
            return true;
        var memberships = current.AgencyIds.ToHashSet();
        if (requested.Any(a => !reach.Contains(a) && !memberships.Contains(a)))
            return true;
        return !requested.Where(reach.Contains).ToHashSet().SetEquals(memberships.Where(reach.Contains));
    }
}
