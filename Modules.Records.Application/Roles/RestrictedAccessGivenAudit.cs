using System.Text.Json;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;

namespace Modules.Records.Application.Roles;

/// <summary>
/// The warning row of restricted access given under D27's default mode, Warn (roadmap 1.3): giving a user a role that holds
/// a restricted-access permission the administrator does not hold is allowed, because user administration and restricted
/// access are separate duties, so the row is the control, written before anything is saved; if it cannot be written the
/// grant is refused, as a read is when its row cannot be (roadmap 1.4, D9). One copy for every path that gives access: the
/// role writes of <see cref="UserRoleAssignment"/>, and the user service's agency grants and sign-in resets.
/// </summary>
public static class RestrictedAccessGivenAudit
{
    /// <summary>The refusal's text when a grant's row could not be written.</summary>
    public const string GrantNotRecorded =
        "The audit trail could not record this grant of restricted access, so it was not made. Try again.";

    /// <summary>The refusal's text when a sign-in reset's row could not be written.</summary>
    public const string ResetNotRecorded =
        "The audit trail could not record this reset of a user who holds restricted access, so it was not made. Try again.";

    /// <summary>
    /// Writes an access-audit row (category <c>Account</c>, action <c>RestrictedAccessGiven</c>, a warning) for each agency
    /// where <paramref name="grants"/> give the user a restricted-access permission the caller does not hold. Null when
    /// there was none to write or every row was written; otherwise the refusal's text (nothing may be saved). The rows are
    /// written one agency at a time, so a failure part-way leaves the rows already written: a warning about a grant that was
    /// then refused, which errs on the side of the record.
    /// </summary>
    /// <param name="callerIsInRole">The caller's roles, as stored.</param>
    /// <param name="caller">The caller's jurisdiction and id, for the row.</param>
    /// <param name="origin">The caller's own origin (the circuit's or the request's), so a person's grant over the web is
    /// not recorded as System, with no address or session (CJIS AU-3).</param>
    /// <param name="signInReset">The roles are ones the user already holds and the caller is resetting their sign-in
    /// (password, authenticator app, or the email a reset goes to), which lets the caller act with that access: the same
    /// row, saying so.</param>
    public static async Task<string?> WriteAsync(
        IAuditWriter writer,
        IAgencyRolePermissions roles,
        Func<string, bool> callerIsInRole,
        (Guid? JurisdictionId, Guid? UserId) caller,
        IAuditOrigin origin,
        string targetUserId,
        IReadOnlyCollection<(string Role, Guid AgencyId)> grants,
        bool signInReset,
        ILogger logger)
    {
        if (grants.Count == 0)
            return null;

        var byAgency = grants
            .GroupBy(g => g.AgencyId)
            .Select(g => (AgencyId: g.Key, Roles: g.Select(x => x.Role).Distinct().ToList(),
                Permissions: UserRoleAssignmentRule.RestrictedAccessGiven(roles, callerIsInRole, g.ToList())))
            .Where(x => x.Permissions.Count > 0)
            .ToList();
        if (byAgency.Count == 0)
            return null;

        try
        {
            foreach (var (agencyId, given, permissions) in byAgency)
            {
                await writer.WriteAsync(new AuditAccessEntry
                {
                    Category = AuditCategories.Account,
                    ActionType = UserRoleAssignmentRule.RestrictedAccessGivenAction,
                    EventType = signInReset ? "UserSignInReset" : "UserRoleAssigned",
                    Outcome = AuditOutcomes.Succeeded,
                    Severity = "Warning",
                    OccurredOnUtc = DateTime.UtcNow,
                    JurisdictionId = caller.JurisdictionId,
                    AgencyId = agencyId,
                    UserId = caller.UserId,
                    Source = origin.Source,
                    ClientAddress = origin.ClientAddress,
                    SessionId = origin.SessionId,
                    RequestName = signInReset ? "UserManagement.ResetSignIn" : "UserManagement.AssignRoles",
                    // Joined to the administration call that gave the role, as its Account rows are (roadmap 1.4).
                    CorrelationId = AccountAuditContext.Current?.CorrelationId,
                    Message = signInReset
                        ? $"Sign-in reset for a user whose role {string.Join(", ", given)} holds restricted access the administrator "
                          + $"does not hold ({string.Join(", ", permissions)}), under D27's Warn mode."
                        : $"Role {string.Join(", ", given)} given with restricted access the administrator does not hold "
                          + $"({string.Join(", ", permissions)}), under D27's Warn mode.",
                    Payload = JsonSerializer.Serialize(new { targetUserId, roles = given, permissions }),
                }, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The audit trail could not record a grant of restricted access, so it was refused.");
            return signInReset ? ResetNotRecorded : GrantNotRecorded;
        }
        return null;
    }
}
