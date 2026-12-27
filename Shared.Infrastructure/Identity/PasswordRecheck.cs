using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Audit;
using Shared.Infrastructure.Identity.BannedPasswords;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// Whether a password that signs in may go on being used (roadmap 1.5 PR 6b, D14): compared again with the banned list that has
/// grown since it was set (CJIS IA-5(1)(a)(1), (15)), and with the agency's <c>PasswordMaxAgeDays</c> (IA-5 f). A password that
/// may not gives its account a reason to set a new one (<see cref="PasswordChangeReasons.Listed"/>,
/// <see cref="PasswordChangeReasons.Expired"/>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Two moments.</b> The password is in hand only at a sign-in's first step, so the list is looked up there
/// (<see cref="IsListedAsync"/>); the account is told only once the whole sign-in is done (<see cref="RequireAsync"/>), so whoever
/// holds the password alone learns nothing about it. Between them, for an account with a second factor, only the outcome
/// travels, in the encrypted cookie that already carries the sign-in to its second step (<see cref="Carry"/>): never the
/// password, and in a cookie of the same length whatever the outcome.
/// </para>
/// <para>
/// <b>Demo accounts (D16).</b> While the host runs the demo, and only then, the shared demo account and the visitors are asked for
/// nothing here, and neither is the demo's administrator, whose password follows <c>Demo:AdminPassword</c>.
/// </para>
/// </remarks>
public sealed class PasswordRecheck(
    UserManager<ApplicationUser> users,
    AuthDbContext accounts,
    BannedPasswordList bannedList,
    PwnedPasswordsRangeCheck rangeCheck,
    IAccountRules rules,
    IOptions<DemoModeOptions> demoMode,
    IServiceProvider services,
    TimeProvider clock,
    ILogger<PasswordRecheck> logger)
{
    /// <summary>
    /// A password found not on the list is compared again after this long, or as soon as the list is another version: every
    /// quarter, as IA-5(1)(a)(1) asks, where the account signs in that often.
    /// </summary>
    public static readonly TimeSpan RecheckAfter = TimeSpan.FromDays(90);

    /// <summary>
    /// The length of <see cref="ApplicationUser.PasswordListVersion"/>'s column; a version is a date ("2026-12-12"), with
    /// <see cref="WithRangeCheck"/> after it where that was asked too.
    /// </summary>
    public const int ListVersionMaxLength = 32;

    /// <summary>Ends the version kept for a password the range API answered about as well as the bundled list.</summary>
    internal const string WithRangeCheck = "+range";

    /// <summary>The second step's cookie: whether the first step's password was listed, and of which password that is said.</summary>
    internal const string CarriedClaimType = "password_listed";

    /// <summary>Saves of the account another request got ahead of, before the sign-in gives up.</summary>
    private const int Attempts = 3;

    private static readonly object OutcomeKey = new();

    /// <summary>
    /// Whether <paramref name="password"/>, which has just proved right for <paramref name="user"/>, is on the banned list, or,
    /// where the host turned it on, in the Pwned Passwords range API's. Looked up only when the list is another version than the
    /// last time, the range API is to be asked and has not answered yet, the password is newer than the last look (which was of the
    /// one before it), or that look was <see cref="RecheckAfter"/> ago; false otherwise. A password that is not listed has that recorded, so the next look waits; one that is listed is found
    /// again at each sign-in until it is changed.
    /// </summary>
    public async Task<bool> IsListedAsync(ApplicationUser user, string password)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var whole = rangeCheck.Enabled ? bannedList.Version + WithRangeCheck : bannedList.Version;
        var due = !string.Equals(user.PasswordListVersion, whole, StringComparison.Ordinal)
            || user.PasswordListCheckedUtc is not { } last || now - last >= RecheckAfter || user.PasswordChangedUtc > last;
        if (!due || await IsExemptAsync(user))
            return false;

        // The range API is asked only about a password the bundled list does not hold. When it cannot be reached the bundled
        // list alone decides, as it does when a password is set (D13); the check logs a warning, and the next sign-in asks again.
        if (bannedList.Contains(password))
            return true;
        var breached = await rangeCheck.IsBreachedAsync(password);
        if (breached == true)
            return true;
        var asked = breached is null ? bannedList.Version : whole;

        // Of the password it was asked about: nothing is recorded once the account has another, whose stamp is another too.
        var recorded = await accounts.Users
            .Where(u => u.Id == user.Id && u.SecurityStamp == user.SecurityStamp)
            .ExecuteUpdateAsync(set => set
                .SetProperty(u => u.PasswordListCheckedUtc, (DateTime?)now)
                .SetProperty(u => u.PasswordListVersion, asked));
        if (recorded == 1)
            accounts.Entry(user).Property(u => u.PasswordListCheckedUtc).CurrentValue = now;
        return false;
    }

    /// <summary>
    /// Why <paramref name="user"/>, whose sign-in is done but for its session, must set a new password first, or null when they
    /// need not: the reason the account holds already, else <see cref="PasswordChangeReasons.Listed"/> when its password was
    /// <paramref name="listed"/>, else <see cref="PasswordChangeReasons.Expired"/> when it is too old. A reason found here is saved on
    /// the account, with its <c>Account</c> row. A password of no known age starts to age at the look the list had of it, this
    /// sign-in's or one before it, else now.
    /// </summary>
    /// <exception cref="AuditUnavailableException">The reason could not be saved: no session is issued.</exception>
    /// <exception cref="AccountChangedException">The account's password changed while it signed in: no session is issued.</exception>
    public async Task<string?> RequireAsync(ApplicationUser user, bool listed)
    {
        var stamp = user.SecurityStamp;
        for (var attempt = 1; ; attempt++)
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var held = string.IsNullOrEmpty(user.PasswordChangeRequired) ? null : user.PasswordChangeRequired;
            var found = held is not null ? null
                : listed ? PasswordChangeReasons.Listed
                : await IsTooOldAsync(user, now) ? PasswordChangeReasons.Expired
                : null;
            var starts = held is null && found is null && user.PasswordChangedUtc is null;
            var nothing = held is null && found is null && !starts;
            if (nothing || await IsExemptAsync(user))
                return null;
            if (held is not null)
                return held;

            // From the look at it, not later, or the next sign-in would take it for a newer password than the one looked at.
            var changedUtc = user.PasswordChangedUtc;
            (user.PasswordChangeRequired, user.PasswordChangedUtc) =
                (found, starts ? user.PasswordListCheckedUtc is { } looked && looked < now ? looked : now : changedUtc);
            var saved = await SaveAsync(user);
            if (saved.Succeeded)
                return found;
            (user.PasswordChangeRequired, user.PasswordChangedUtc) = (null, changedUtc);

            // As it is now. With another security stamp than it signed in with, its password changed or an administrator reset it
            // meanwhile: a session issued with the new stamp would outlive the change meant to end it.
            await ((AuditingUserManager)users).ReadAgainAsync(user);
            if (!string.Equals(user.SecurityStamp, stamp, StringComparison.Ordinal))
                throw new AccountChangedException();

            // Another request saved the account in between: decide again by what it holds now.
            if (attempt < Attempts && saved.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure)))
                continue;

            var codes = string.Join(", ", saved.Errors.Select(e => e.Code));
            if (found is null)
            {
                // Nothing is asked of the user, so nothing is refused: the next sign-in starts the age.
                logger.LogWarning("The age of user {UserId}'s password could not be started ({Codes}).", user.Id, codes);
                return null;
            }

            logger.LogError("User {UserId} must set a new password ({Reason}), but the account could not be saved ({Codes}), so no " +
                "session was issued.", user.Id, found, codes);
            throw new AuditUnavailableException("Your account could not be updated, so you were not signed in. Sign in again.");
        }
    }

    /// <summary>
    /// Saves <paramref name="user"/>, whose <c>Account</c> row names nobody as its actor and no session: the sign-in found the reason,
    /// and has no session yet. Left to the request, the row would name whoever is still signed in to this browser.
    /// </summary>
    private async Task<IdentityResult> SaveAsync(ApplicationUser user)
    {
        var origin = services.GetService<IAuditOrigin>() ?? SystemAuditOrigin.Instance;
        using (AccountAuditContext.Begin(new((null, null, null), origin.Source, origin.ClientAddress, SessionId: null, Guid.NewGuid())))
            return await users.UpdateAsync(user);
    }

    /// <summary>The account got another security stamp, a new password's for one, while it signed in.</summary>
    internal sealed class AccountChangedException : Exception;

    private async Task<bool> IsTooOldAsync(ApplicationUser user, DateTime now) =>
        user.PasswordChangedUtc is { } changed
        && now >= changed.AddDays(await rules.PasswordMaxAgeDaysAsync(user.AgencyId));

    /// <summary>D16: a demo account, or the demo's administrator, while the host runs the demo.</summary>
    private async Task<bool> IsExemptAsync(ApplicationUser user)
    {
        if (!demoMode.Value.Enabled)
            return false;

        var demoEmail = DemoUserMatching.ResolveDemoEmail(services.GetService<IConfiguration>()?[DemoUserMatching.LoginEmailConfigKey]);
        return DemoUserMatching.IsDemoAdministrator(user.Email)
            || await DemoAccounts.IsDemoAsync(users, user, demoEmail);
    }

    // ---- From the first step to the second ----

    /// <summary>Keeps the first step's outcome for the cookie <paramref name="context"/>'s request is about to issue (<see cref="Carry"/>).</summary>
    internal static void Remember(HttpContext context, ApplicationUser user, bool listed) =>
        context.Items[OutcomeKey] = Carried(user, listed);

    /// <summary>
    /// Adds the outcome to the second step's cookie as it is issued (the two-factor scheme's <c>OnSigningIn</c>): the one place it is
    /// kept until the code comes, encrypted, for the few minutes that cookie lasts.
    /// </summary>
    internal static Task Carry(HttpContext context, ClaimsPrincipal? principal)
    {
        if (context.Items.TryGetValue(OutcomeKey, out var value) && value is string carried
            && principal?.Identities.FirstOrDefault() is { } identity)
            identity.AddClaim(new Claim(CarriedClaimType, carried));
        return Task.CompletedTask;
    }

    /// <summary>
    /// Whether the first step found <paramref name="user"/>'s password listed, as the second step's cookie says; null when the
    /// cookie is not about the account as it is now: its password, or what else its security stamp stands for, changed since, or
    /// the cookie is from before this was kept. That sign-in starts again, since nobody has proved the password it has now.
    /// </summary>
    internal static async Task<bool?> WasListedAsync(HttpContext context, ApplicationUser user)
    {
        var step = await context.AuthenticateAsync(IdentityConstants.TwoFactorUserIdScheme);
        var carried = step?.Principal?.FindFirstValue(CarriedClaimType);
        return string.Equals(carried, Carried(user, listed: true), StringComparison.Ordinal) ? true
            : string.Equals(carried, Carried(user, listed: false), StringComparison.Ordinal) ? false
            : null;
    }

    /// <summary>Whether the second step's cookie says anything of the first's password: not one a version before this issued.</summary>
    internal static async Task<bool> IsCarriedAsync(HttpContext context) =>
        (await context.AuthenticateAsync(IdentityConstants.TwoFactorUserIdScheme))?.Principal?.HasClaim(c => c.Type == CarriedClaimType) == true;

    /// <summary>
    /// One character for the outcome, and which password it is about: a hash of the account's security stamp, which every new
    /// password changes. The same length either way, so the cookie's says nothing.
    /// </summary>
    private static string Carried(ApplicationUser user, bool listed) =>
        (listed ? "1" : "0") + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user.SecurityStamp ?? string.Empty)));
}
