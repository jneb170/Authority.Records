using System.Text.Json;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Roles;

/// <summary>
/// How restricted access reaches a user through an administrator (roadmap 1.3): the kinds of grant the warning row of
/// <see cref="RestrictedAccessGivenAudit"/> records.
/// </summary>
public enum RestrictedAccessGrant
{
    /// <summary>A role given, or an agency added to a user who holds roles.</summary>
    RoleGiven,

    /// <summary>
    /// A reset of the sign-in of a user who holds the roles (password, authenticator app, or the email a reset goes to), which
    /// lets the caller act with that access.
    /// </summary>
    SignInReset,

    /// <summary>
    /// A reactivation of a user who holds the roles, which gives back everything they grant (the owner's ruling of 13
    /// December, about 16:09, Q3).
    /// </summary>
    Reactivation,
}

/// <summary>
/// The warning row of restricted access given under D27's default mode, Warn (roadmap 1.3): giving a user a role that holds
/// a restricted-access permission the administrator does not hold is allowed, because user administration and restricted
/// access are separate duties, so the row is the control, written before anything is saved; if it cannot be written the
/// grant is refused, as a read is when its row cannot be (roadmap 1.4, D9). One copy for every path that gives access: the
/// role writes of <see cref="UserRoleAssignment"/>, a reactivation, and the user service's agency grants and sign-in resets.
/// The agency's <see cref="SeparationRules.UserAdminRestricted"/> mode decides (roadmap 1.3 PR 7c): Enforce refuses the grant
/// instead (403, <see cref="SeparationOfDutiesRefusedException"/>), before any row is written; Off writes no row. One role is
/// apart (roadmap 1.20; 3.3 D18): an administrator can always give <see cref="RoleNames.CustodianOfRecords"/>, whatever the mode,
/// because an agency without a custodian can carry out no sealing order, and the row is written in every mode.
/// </summary>
public static class RestrictedAccessGivenAudit
{
    /// <summary>The refusal's text when a grant's row could not be written.</summary>
    public const string GrantNotRecorded =
        "The audit trail could not record this grant of restricted access, so it was not made. Try again.";

    /// <summary>The refusal's text when a sign-in reset's row could not be written.</summary>
    public const string ResetNotRecorded =
        "The audit trail could not record this reset of a user who holds restricted access, so it was not made. Try again.";

    /// <summary>The refusal's text when a reactivation's row could not be written.</summary>
    public const string ReactivationNotRecorded =
        "The audit trail could not record this reactivation of a user who holds restricted access, so it was not made. Try again.";

    /// <summary>
    /// The days the caller must hold the access for (roadmap 1.3R PR 5b): for good to give a standing role, which has no end, and
    /// today to reset the sign-in of somebody who holds it or reactivate them. A role assigned for dates has its own.
    /// </summary>
    public static Func<Guid, RoleDays> DaysOf(RestrictedAccessGrant kind, IUserOrganization organization) =>
        kind == RestrictedAccessGrant.RoleGiven ? RoleDays.ForGood(organization) : RoleDays.Today(organization);

    /// <summary>
    /// The refusal of <paramref name="grants"/> where an agency enforces <see cref="SeparationRules.UserAdminRestricted"/> and
    /// they give a restricted-access permission the caller does not hold there (or holds narrower); null when there is none. The
    /// custodian of records given to a user is never refused (not a sign-in reset or a reactivation, which would hand over more).
    /// Writes nothing.
    /// </summary>
    /// <param name="days">The days the caller must hold the access for in each agency (<see cref="DaysOf"/>, or the assignment's own).</param>
    public static async Task<SeparationOfDutiesRefusedException?> EnforcedRefusalAsync(
        IAgencyRolePermissions roles,
        ISeparationOfDuties separation,
        UserRoleAccount? assigner,
        IReadOnlyCollection<(string Role, Guid AgencyId)> grants,
        RestrictedAccessGrant kind,
        Func<Guid, RoleDays> days,
        CancellationToken cancellationToken)
    {
        var enforced = new List<(IReadOnlyList<string> Roles, IReadOnlyList<string> Permissions)>();
        var refusable = grants.Where(g => !IsCustodianGiven(g.Role, kind)).ToList();
        foreach (var given in ByAgency(roles, assigner, refusable, days))
        {
            if ((await separation.ReadAsync(given.AgencyId, cancellationToken)).UserAdminRestrictedMode == SeparationModes.Enforce)
                enforced.Add((given.Roles.Select(r => UserRoleAssignmentRule.Named(roles, given.AgencyId, r)).ToList(), given.Permissions));
        }
        if (enforced.Count == 0)
            return null;

        var roleNames = string.Join(", ", enforced.SelectMany(e => e.Roles).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        var permissions = string.Join(", ", enforced.SelectMany(e => e.Permissions).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        var title = SeparationRules.Find(SeparationRules.UserAdminRestricted)!.Title;
        return new SeparationOfDutiesRefusedException(SeparationRules.UserAdminRestricted, kind switch
        {
            RestrictedAccessGrant.SignInReset =>
                $"This agency enforces \"{title}\", so you can't reset the sign-in of a user whose role {roleNames} grants restricted "
                + $"access you don't hold ({permissions}).",
            RestrictedAccessGrant.Reactivation =>
                $"This agency enforces \"{title}\", so you can't reactivate a user whose role {roleNames} grants restricted access "
                + $"you don't hold ({permissions}).",
            _ =>
                $"This agency enforces \"{title}\", so you can't give restricted access you don't hold yourself: the {roleNames} role "
                + $"grants {permissions}.",
        });
    }

    /// <summary>
    /// Writes an access-audit row (category <c>Account</c>, action <c>RestrictedAccessGiven</c>, a warning) for each agency
    /// where <paramref name="grants"/> give the user a restricted-access permission the caller does not hold, and the agency's
    /// <see cref="SeparationRules.UserAdminRestricted"/> mode is Warn, or the role given is the custodian of records'. Null when there was none to write or every row was
    /// written; otherwise the refusal (nothing may be saved): <see cref="SeparationOfDutiesRefusedException"/> where an agency
    /// enforces the rule (checked before any row is written), or <see cref="AuditUnavailableException"/> when a row could not
    /// be written. The rows are written one agency at a time, so a failure part-way leaves the rows already written: a
    /// warning about a grant that was then refused, which errs on the side of the record.
    /// </summary>
    /// <param name="assigner">The caller as stored; null, who holds nothing, when the store has no account for them.</param>
    /// <param name="caller">The caller's jurisdiction and id, for the row.</param>
    /// <param name="origin">The caller's own origin (the circuit's or the request's), so a person's grant over the web is
    /// not recorded as System, with no address or session (CJIS AU-3).</param>
    /// <param name="kind">How the access reaches the user: a role given, or the roles they already hold through a sign-in
    /// reset or a reactivation, each of which lets the caller act with that access or gives it back.</param>
    /// <param name="days">As for <see cref="EnforcedRefusalAsync"/>.</param>
    public static async Task<Exception?> WriteAsync(
        IAuditWriter writer,
        IAgencyRolePermissions roles,
        ISeparationOfDuties separation,
        UserRoleAccount? assigner,
        (Guid? JurisdictionId, Guid? UserId) caller,
        IAuditOrigin origin,
        string targetUserId,
        IReadOnlyCollection<(string Role, Guid AgencyId)> grants,
        RestrictedAccessGrant kind,
        Func<Guid, RoleDays> days,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        if (grants.Count == 0)
            return null;
        if (await EnforcedRefusalAsync(roles, separation, assigner, grants, kind, days, cancellationToken) is { } enforced)
            return enforced;

        var byAgency = new List<(Guid AgencyId, IReadOnlyList<string> Roles, IReadOnlyList<string> Permissions, string Mode)>();
        foreach (var given in ByAgency(roles, assigner, grants, days))
        {
            var mode = (await separation.ReadAsync(given.AgencyId, cancellationToken)).UserAdminRestrictedMode;
            if (mode == SeparationModes.Warn || given.Roles.Any(r => IsCustodianGiven(r, kind)))
                byAgency.Add((given.AgencyId, given.Roles, given.Permissions, mode));
        }
        if (byAgency.Count == 0)
            return null;

        try
        {
            foreach (var (agencyId, given, permissions, mode) in byAgency)
            {
                // A role of the agency's own by its key and its name, as the assignment's own row names it (1.3R, R24).
                var named = string.Join(", ", given.Select(r =>
                    UserRoleAssignmentRule.Named(roles, agencyId, r) is var name && name == r ? r : $"{r} (\"{name}\")"));
                await writer.WriteAsync(new AuditAccessEntry
                {
                    Category = AuditCategories.Account,
                    ActionType = UserRoleAssignmentRule.RestrictedAccessGivenAction,
                    EventType = kind switch
                    {
                        RestrictedAccessGrant.SignInReset => "UserSignInReset",
                        RestrictedAccessGrant.Reactivation => "UserReactivated",
                        _ => "UserRoleAssigned",
                    },
                    Outcome = AuditOutcomes.Succeeded,
                    Severity = "Warning",
                    OccurredOnUtc = DateTime.UtcNow,
                    JurisdictionId = caller.JurisdictionId,
                    AgencyId = agencyId,
                    UserId = caller.UserId,
                    Source = origin.Source,
                    ClientAddress = origin.ClientAddress,
                    SessionId = origin.SessionId,
                    RequestName = kind switch
                    {
                        RestrictedAccessGrant.SignInReset => "UserManagement.ResetSignIn",
                        RestrictedAccessGrant.Reactivation => "UserManagement.Reactivate",
                        _ => "UserManagement.AssignRoles",
                    },
                    // Joined to the administration call that gave the role, as its Account rows are (roadmap 1.4).
                    CorrelationId = AccountAuditContext.Current?.CorrelationId,
                    Message = kind switch
                    {
                        RestrictedAccessGrant.SignInReset =>
                            $"Sign-in reset for a user whose role {named} holds restricted access the administrator "
                            + $"does not hold ({string.Join(", ", permissions)}), under D27's Warn mode.",
                        RestrictedAccessGrant.Reactivation =>
                            $"Account reactivated for a user whose role {named} holds restricted access the "
                            + $"administrator does not hold ({string.Join(", ", permissions)}), under D27's Warn mode.",
                        _ =>
                            $"Role {named} given with restricted access the administrator does not hold "
                            + $"({string.Join(", ", permissions)}), under D27's {mode} mode.",
                    },
                    Payload = JsonSerializer.Serialize(new { targetUserId, roles = given, permissions }),
                }, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The audit trail could not record a grant of restricted access, so it was refused.");
            return new AuditUnavailableException(kind switch
            {
                RestrictedAccessGrant.SignInReset => ResetNotRecorded,
                RestrictedAccessGrant.Reactivation => ReactivationNotRecorded,
                _ => GrantNotRecorded,
            });
        }
        return null;
    }

    /// <summary>True for the custodian of records given to a user (3.3 D18): never refused, and always recorded.</summary>
    private static bool IsCustodianGiven(string role, RestrictedAccessGrant kind)
        => kind == RestrictedAccessGrant.RoleGiven && role == RoleNames.CustodianOfRecords;

    /// <summary>For each agency of <paramref name="grants"/>, the roles given there and the restricted access they give that the caller lacks.</summary>
    private static IEnumerable<(Guid AgencyId, IReadOnlyList<string> Roles, IReadOnlyList<string> Permissions)> ByAgency(
        IAgencyRolePermissions roles, UserRoleAccount? assigner, IReadOnlyCollection<(string Role, Guid AgencyId)> grants,
        Func<Guid, RoleDays> days) =>
        grants
            .Where(g => g.AgencyId != Guid.Empty)
            .GroupBy(g => g.AgencyId)
            .Select(g => (AgencyId: g.Key, Roles: (IReadOnlyList<string>)g.Select(x => x.Role).Distinct().ToList(),
                Permissions: UserRoleAssignmentRule.RestrictedAccessGiven(roles, assigner, g.ToList(), days)))
            .Where(x => x.Permissions.Count > 0)
            .ToList();
}
