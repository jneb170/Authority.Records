using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Roles;

namespace Modules.Records.Application.Users;

/// <summary>
/// How a request under <c>Users/</c> answers a refusal of user administration (classic B1a). A refusal is thrown, never
/// returned: <c>AuditBehavior</c> takes a request's outcome from an exception, so a refusal answered as a value would be
/// recorded as a success. Each is thrown as the exception <c>/api/v1</c> maps (<c>ApiProblems.ForException</c>):
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>a user who is missing, in none of the caller's agencies, or managed by Super users only: one "User not found."
/// (404 <c>not-found</c>) for all three, so an answer never tells a user who exists elsewhere from one who does not;</item>
/// <item><c>RoleNotHeld</c>, <c>OwnRoles</c>, <c>AccountTakeover</c>, <c>HoldsMore</c>, and <c>OutsideAgency</c> about the
/// agencies a body names: <see cref="UnauthorizedAccessException"/> with the Users page's text (403 <c>forbidden</c>; the code
/// is the same for each, the message says which), as are an administrator's deactivation and deletion of their own account
/// (<see cref="OwnDeactivation"/>, <see cref="OwnDeletion"/>) and mark of themselves (<see cref="OwnAffiliation"/>);</item>
/// <item>a change that would leave an agency with no administrator: <see cref="LastAdministratorRefusedException"/> (409
/// <c>last-administrator</c>), thrown by the requests themselves;</item>
/// <item><c>OwnPassword</c>: <see cref="OwnPasswordResetRefusedException"/> (403 <c>own-password-reset</c>);</item>
/// <item><c>OwnAuthenticator</c>: <see cref="OwnAuthenticatorResetRefusedException"/> (403 <c>own-authenticator-reset</c>);</item>
/// <item><c>DemoAccount</c>: <see cref="DemoAccountRefusedException"/> (403 with the problem code <c>DemoAccount</c>, as the
/// owner's ruling of 12 December names it; a demo account's roles too, by the ruling of 13 December, about 14:29);</item>
/// <item><c>AuditUnavailable</c> (the Warn-mode row of restricted access given, D27, could not be written, so nothing was
/// changed): <see cref="AuditUnavailableException"/> (503 <c>audit-unavailable</c>);</item>
/// <item><c>SeparationOfDuties</c> (an agency enforces the separation of user administration from restricted access, 1.3 PR
/// 7c): <see cref="SeparationOfDutiesRefusedException"/> (403 <c>separation-of-duties</c>);</item>
/// <item><c>UnknownRole</c>, and Identity's refusal of the e-mail as a user name (taken, or not a valid one):
/// <see cref="ValidationException"/> on <c>Roles</c> or <c>Email</c> (400 <c>validation</c>);</item>
/// <item>Identity's concurrency failure: <see cref="DbUpdateConcurrencyException"/> (409 <c>concurrency</c>);</item>
/// <item>anything else: <see cref="InvalidOperationException"/> with Identity's text (422 <c>refused</c>).</item>
/// </list>
/// </remarks>
public static class UserAccountRefusals
{
    /// <summary>The port's code for a user who is not there.</summary>
    public const string NotFoundCode = "UserNotFound";

    /// <summary>The not-found message <c>ApiProblems</c> answers as a 404 for a user.</summary>
    public const string NotFoundMessage = "User not found.";

    /// <summary>The user service's code for an act on a user or an agency outside the caller's agencies (#118).</summary>
    public const string OutsideAgencyCode = "OutsideAgency";

    /// <summary>A demo account, protected while the demo runs (the owner's ruling of 12 December, #690).</summary>
    public const string DemoAccountCode = "DemoAccount";

    public const string DemoAccountNotDeactivated = "A demo account can't be deactivated while the demo is on.";

    public const string DemoAccountNotDeleted = "A demo account can't be deleted while the demo is on.";

    public const string DemoAccountAuthenticatorNotReset = "A demo account's authenticator app can't be reset while the demo is on.";

    /// <summary>
    /// A demo account's e-mail address, which is its user name, is not changed while the demo runs (the owner's ruling of
    /// 13 December, #702): the shared account's is the address every visitor signs in with.
    /// </summary>
    public const string DemoAccountEmailNotChanged = "A demo account's e-mail address can't be changed while the demo is on.";

    /// <summary>
    /// A demo account's roles are not changed while the demo runs (the owner's ruling of 13 December, about 14:29, #705): a
    /// role given or taken away, by the role writer (<c>UserRoleAssignment</c>, every request that writes a user's roles) and
    /// by the user service for a Super user. The shared account's roles are what every visitor signs in with.
    /// </summary>
    public const string DemoAccountRolesNotChanged = "A demo account's roles can't be changed while the demo is on.";

    /// <summary>
    /// A demo account's agencies and home agency are not changed while the demo runs (the owner's ruling of 13 December, about
    /// 16:09, Q4): by the update request and by the user service for a Super user. Its agencies are where its visitors work.
    /// </summary>
    public const string DemoAccountAgenciesNotChanged = "A demo account's agencies can't be changed while the demo is on.";

    /// <summary>A demo account is not marked agency or non-agency personnel while the demo runs (roadmap 1.3R PR 5c), as its roles are not changed.</summary>
    public const string DemoAccountAffiliationNotChanged =
        "A demo account can't be marked as agency or non-agency personnel while the demo is on.";

    /// <summary>An administrator's mark of themselves as agency or non-agency personnel (roadmap 1.3R PR 5c): 403.</summary>
    public const string OwnAffiliation =
        "You can't mark yourself as agency or non-agency personnel. Ask another administrator to do it.";

    /// <summary>An administrator's deactivation of their own account (the owner's ruling of 13 December, Q6, #702): 403.</summary>
    public const string OwnDeactivation =
        "You can't deactivate your own account. Ask another administrator to do it.";

    /// <summary>An administrator's deletion of their own account (the owner's ruling of 13 December, Q6, #702): 403.</summary>
    public const string OwnDeletion =
        "You can't delete your own account. Ask another administrator to do it.";

    /// <summary>The user service's code for an administrator's reset of their own password (the owner's ruling of 13 December).</summary>
    public const string OwnPasswordCode = "OwnPassword";

    /// <summary>The user service's code for an administrator's reset of their own authenticator app (the owner's ruling of 13 December, #702).</summary>
    public const string OwnAuthenticatorCode = "OwnAuthenticator";

    /// <summary>Whose agencies an <c>OutsideAgency</c> refusal is about.</summary>
    public enum OutsideAgency
    {
        /// <summary>The user the request names shares none of the caller's agencies: answered as not found.</summary>
        IsTheUsers,

        /// <summary>The body names an agency that is not the caller's to grant: a 403.</summary>
        IsTheBodys,
    }

    private static readonly HashSet<string> Forbidden = new(StringComparer.Ordinal)
    {
        UserRoleAssignmentRule.RoleNotHeldCode,
        UserRoleAssignmentRule.OwnRolesCode,
        UserRoleAssignmentRule.AccountTakeoverCode,
        UserRoleAssignmentRule.HoldsMoreCode,
    };

    /// <summary>Identity's refusals of the e-mail address, which is also the user name.</summary>
    private static readonly HashSet<string> AboutTheEmail = new(StringComparer.Ordinal)
    {
        "DuplicateUserName", "DuplicateEmail", "InvalidEmail", "InvalidUserName",
    };

    /// <summary>The user is not there for the caller.</summary>
    public static InvalidOperationException NotFound() => new(NotFoundMessage);

    /// <summary>Throws for <paramref name="refusals"/>, as the remarks say; returns when there are none.</summary>
    public static void ThrowIfAny(IReadOnlyList<UserAccountRefusal> refusals, OutsideAgency outsideAgency)
    {
        if (refusals.Count == 0)
            return;

        if (refusals.Any(r => r.Code is NotFoundCode or UserRoleAssignmentRule.ManagedBySuperOnlyCode
                              || (r.Code == OutsideAgencyCode && outsideAgency == OutsideAgency.IsTheUsers)))
            throw NotFound();

        var refusal = refusals[0];
        if (refusal.Code == OwnPasswordCode)
            throw new OwnPasswordResetRefusedException();
        if (refusal.Code == OwnAuthenticatorCode)
            throw new OwnAuthenticatorResetRefusedException();
        if (refusal.Code == DemoAccountCode)
            throw new DemoAccountRefusedException(refusal.Message);
        if (refusal.Code == OutsideAgencyCode || Forbidden.Contains(refusal.Code))
            throw new UnauthorizedAccessException(refusal.Message);
        if (refusal.Code == UserRoleAssignmentRule.AuditUnavailableCode)
            throw new AuditUnavailableException(refusal.Message);
        if (refusal.Code == UserRoleAssignmentRule.SeparationOfDutiesCode)
            throw new SeparationOfDutiesRefusedException(SeparationRules.UserAdminRestricted, refusal.Message);
        if (refusal.Code == UserRoleAssignmentRule.UnknownRoleCode)
            throw Invalid(refusals.Where(r => r.Code == UserRoleAssignmentRule.UnknownRoleCode), "Roles");
        if (refusals.Any(r => AboutTheEmail.Contains(r.Code)))
            throw Invalid(refusals.Where(r => AboutTheEmail.Contains(r.Code)), "Email");
        if (refusal.Code == "ConcurrencyFailure")
            throw new DbUpdateConcurrencyException(refusal.Message);

        throw new InvalidOperationException(string.Join(" ", refusals.Select(r => r.Message)));
    }

    private static ValidationException Invalid(IEnumerable<UserAccountRefusal> refusals, string property) =>
        new(refusals.Select(r => new ValidationFailure(property, r.Message) { ErrorCode = r.Code }).ToList());
}

/// <summary>
/// A demo account (the shared demo sign-in account or a demo visitor's) is not reset, deactivated or deleted while the demo
/// runs (the owner's ruling of 12 December, #690), nor its e-mail address changed (the owner's ruling of 13 December, #702),
/// nor its roles (the ruling of about 14:29, #705). <c>/api/v1</c> answers 403 with the problem code <see cref="Code"/>.
/// </summary>
public sealed class DemoAccountRefusedException(string message) : UnauthorizedAccessException(message)
{
    /// <summary>The problem code of this refusal, as the ruling names it.</summary>
    public const string Code = "DemoAccount";
}

/// <summary>
/// An administrator may not reset their own password from user administration (the owner's ruling of 13 December, #700):
/// the reset would sidestep the check of their current password that their own change asks for (roadmap 1.5, D15). They
/// change it on their account's password page. The user service refuses it too (<see cref="OwnPasswordCode"/>); the
/// request refuses it first, before it looks the user up. <c>/api/v1</c> answers 403 with the code <see cref="Code"/> and
/// <c>setPasswordPath</c>.
/// </summary>
public sealed class OwnPasswordResetRefusedException() : UnauthorizedAccessException(Text)
{
    /// <summary>The problem code of this refusal.</summary>
    public const string Code = "own-password-reset";

    /// <summary>The refusal's text.</summary>
    public const string Text =
        "You can't reset your own password from user administration: that would skip the check of your current password. "
        + "Change it on your password page (/account/set-password).";
}

/// <summary>
/// An administrator may not reset their own authenticator app from user administration (the owner's ruling of 13 December,
/// #702), as they may not reset their own password there: the reset would skip the check of their second factor that their own
/// two-step sign-in page asks for (CJIS IA-5 n). They reset it on that page. The user service refuses it too
/// (<see cref="UserAccountRefusals.OwnAuthenticatorCode"/>); the request refuses it first, before it looks the user up.
/// <c>/api/v1</c> answers 403 with the code <see cref="Code"/> and <c>mfaPath</c>.
/// </summary>
public sealed class OwnAuthenticatorResetRefusedException() : UnauthorizedAccessException(Text)
{
    /// <summary>The problem code of this refusal.</summary>
    public const string Code = "own-authenticator-reset";

    /// <summary>The refusal's text.</summary>
    public const string Text =
        "You can't reset your own authenticator app from user administration: that would skip the check of your second factor. "
        + "Reset it on your two-step sign-in page (/account/mfa).";
}
