using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Domain.Abstractions;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// The registered <see cref="UserManager{TUser}"/> (roadmap 1.4, D14; CJIS AU-2 c (3)): it records the password
/// changes, resets and additions that Identity refuses, which never reach a save, as
/// <see cref="AccountActions.PasswordChangeFailed"/> rows. One that succeeds is recorded by
/// <see cref="AccountAuditInterceptor"/>, which reads <see cref="PasswordStep"/> to say which it was.
/// </summary>
/// <remarks>
/// Every attempt also tells <see cref="AccountChangeWatch"/> that the account layer recorded it, for a caller that watches
/// (a user's own change is no longer an administration call since roadmap 1.5 PR 6b: <c>OwnPasswordChange</c> makes it).
/// </remarks>
public sealed class AuditingUserManager(
    IUserStore<ApplicationUser> store,
    IOptions<IdentityOptions> optionsAccessor,
    IPasswordHasher<ApplicationUser> passwordHasher,
    IEnumerable<IUserValidator<ApplicationUser>> userValidators,
    IEnumerable<IPasswordValidator<ApplicationUser>> passwordValidators,
    ILookupNormalizer keyNormalizer,
    IdentityErrorDescriber errors,
    IServiceProvider services,
    ILogger<UserManager<ApplicationUser>> logger)
    : UserManager<ApplicationUser>(store, optionsAccessor, passwordHasher, userValidators, passwordValidators, keyNormalizer, errors, services, logger)
{
    /// <summary>The kind of password change in progress, as <see cref="PasswordStep"/> gives it.</summary>
    public static class PasswordSteps
    {
        /// <summary>The user changed it, giving the current password.</summary>
        public const string Changed = "Changed";

        /// <summary>Replaced with a reset token: an administrator's reset or a reset link.</summary>
        public const string Reset = "Reset";

        /// <summary>Set on an account that had none.</summary>
        public const string Added = "Added";

        /// <summary>The same password, re-hashed in a newer format when it was checked.</summary>
        public const string Rehashed = "Rehashed";
    }

    private static readonly AsyncLocal<string?> Step = new();

    /// <summary>The password change in progress on this flow, or null when none is.</summary>
    public static string? PasswordStep => Step.Value;

    public override Task<IdentityResult> ChangePasswordAsync(ApplicationUser user, string currentPassword, string newPassword) =>
        RecordedAsync(PasswordSteps.Changed, user, () => base.ChangePasswordAsync(user, currentPassword, newPassword));

    public override Task<IdentityResult> ResetPasswordAsync(ApplicationUser user, string token, string newPassword) =>
        RecordedAsync(PasswordSteps.Reset, user, () => base.ResetPasswordAsync(user, token, newPassword));

    public override Task<IdentityResult> AddPasswordAsync(ApplicationUser user, string password) =>
        RecordedAsync(PasswordSteps.Added, user, () => base.AddPasswordAsync(user, password));

    /// <summary>
    /// A check that finds the password hashed in an older format saves it re-hashed: the same password, so the row says
    /// so rather than "Password changed" (the demo seeder checks its administrator's password on every start).
    /// </summary>
    public override async Task<bool> CheckPasswordAsync(ApplicationUser user, string password)
    {
        Step.Value ??= PasswordSteps.Rehashed;
        return await base.CheckPasswordAsync(user, password);
    }

    /// <summary>
    /// Reads the account again, so that a check in its turn (<see cref="AccountCheckGate"/>) starts from the failed tries counted
    /// and the lockout set since it was first read, and can save its own.
    /// </summary>
    internal async Task ReadAgainAsync(ApplicationUser user)
    {
        var entry = services.GetRequiredService<AuthDbContext>().Entry(user);
        if (entry.State != EntityState.Detached)
            await entry.ReloadAsync(CancellationToken);
    }

    /// <summary>One of the account's Identity tokens as the database has it now, whatever this unit of work read before.</summary>
    internal Task<string?> StoredTokenAsync(ApplicationUser user, string loginProvider, string name) =>
        services.GetRequiredService<AuthDbContext>().UserTokens.AsNoTracking()
            .Where(t => t.UserId == user.Id && t.LoginProvider == loginProvider && t.Name == name)
            .Select(t => t.Value)
            .SingleOrDefaultAsync(CancellationToken);

    /// <summary>
    /// A new authenticator key's codes were never used, so the last step used goes with the key it was a code of (roadmap 1.5
    /// PR 5a, <see cref="RecordsAuthenticatorTokenProvider"/>): the new app's first code works at once, and an administrator's
    /// reset is a way back for an account whose stored step is ahead of the server's clock. After the save, so a reset that fails
    /// leaves used codes used, and only the step read before it, so a code of the new key accepted meanwhile stays used. A code
    /// of the old key still being checked is refused by the security stamp the reset changes.
    /// </summary>
    public override async Task<IdentityResult> ResetAuthenticatorKeyAsync(ApplicationUser user)
    {
        var accounts = services.GetRequiredService<AuthDbContext>();
        var before = await RecordsAuthenticatorTokenProvider.LastStepAsync(accounts, user.Id);
        var result = await base.ResetAuthenticatorKeyAsync(user);
        if (result.Succeeded && before is { } step)
            await RecordsAuthenticatorTokenProvider.ForgetStepAsync(accounts, user.Id, step);
        return result;
    }

    /// <summary>
    /// A right recovery code is told to whoever watches (<see cref="RecordsAuthenticatorTokenProvider.Watch"/>), also when it
    /// could not be used up because another request saved the account meanwhile: Identity has an error of its own for a wrong one.
    /// </summary>
    public override async Task<IdentityResult> RedeemTwoFactorRecoveryCodeAsync(ApplicationUser user, string code)
    {
        var result = await base.RedeemTwoFactorRecoveryCodeAsync(user, code);
        if (result.Errors.All(e => e.Code != nameof(IdentityErrorDescriber.RecoveryCodeRedemptionFailed)))
            RecordsAuthenticatorTokenProvider.NoteRecoveryCodeRight();
        return result;
    }

    /// <summary>
    /// Records a user's own change refused before it reached Identity (roadmap 1.5 PR 6b-1, <c>OwnPasswordChange</c>: a demo
    /// account, or the current password given as the new one) as the <see cref="AccountActions.PasswordChangeFailed"/> row
    /// Identity's own refusals get, with <paramref name="code"/> as its error.
    /// </summary>
    public Task RecordRefusedChangeAsync(ApplicationUser user, string code) =>
        RecordRefusalAsync(PasswordSteps.Changed, user, IdentityResult.Failed(new IdentityError { Code = code }));

    private async Task<IdentityResult> RecordedAsync(string step, ApplicationUser user, Func<Task<IdentityResult>> change)
    {
        AccountChangeWatch.MarkRecorded();

        // Set inside this async method, so it flows into the save below and is gone when the method returns.
        Step.Value = step;
        IdentityResult result;
        try
        {
            result = await change();
        }
        catch (Exception exception)
        {
            // A cancelled or failed attempt is recorded too: the watching proxy was told this layer records it.
            await RecordRefusalAsync(step, user, IdentityResult.Failed(new IdentityError { Code = exception.GetType().Name }));
            throw;
        }

        if (!result.Succeeded)
            await RecordRefusalAsync(step, user, result);
        return result;
    }

    private async Task RecordRefusalAsync(string step, ApplicationUser user, IdentityResult result)
    {
        var log = services.GetService<ILogger<AuditingUserManager>>();
        try
        {
            var context = services.GetRequiredService<AuthDbContext>();
            var tokenizer = services.GetService<IAuditIdentifierTokenizer>() ?? new NoAuditIdentifierTokenizer();
            using var timeout = new CancellationTokenSource(AuditWriteLimits.WriteTimeout);
            var rows = await new AccountChangeReader(context, tokenizer, Actor(), Origin(), AccountAuditContext.Current?.CorrelationId)
                .RefusedPasswordAsync(user, step, result, timeout.Token);

            // A scope of its own, for the reason AccountAuditInterceptor gives.
            await using var scope = services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
            var writer = scope.ServiceProvider.GetRequiredService<IAuditWriter>();
            foreach (var row in rows)
            {
                // Each agency's row on its own, so one that fails does not take the others with it.
                try
                {
                    using var rowTimeout = new CancellationTokenSource(AuditWriteLimits.WriteTimeout);
                    await writer.WriteAsync(row, rowTimeout.Token);
                }
                catch (Exception exception)
                {
                    log?.LogCritical(exception,
                        "Audit logging failed for a refused password change. CJIS AU-5 requires audit staff to be alerted.");
                }
            }
        }
        catch (Exception exception)
        {
            // The refusal stands whatever happens here.
            log?.LogCritical(exception,
                "Audit logging failed for a refused password change. CJIS AU-5 requires audit staff to be alerted.");
        }
    }

    /// <summary>The caller's actor first (<see cref="AccountAuditContext"/>), as <see cref="AccountAuditInterceptor"/> reads it.</summary>
    private (Guid? JurisdictionId, Guid? AgencyId, Guid? UserId) Actor()
    {
        if (AccountAuditContext.Current is { } caller)
            return caller.Actor;
        try
        {
            return services.GetService<ITenantProvider>() is { } tenant ? AuditActor.Of(tenant) : (null, null, null);
        }
        catch (Exception)
        {
            return (null, null, null);
        }
    }

    private IAuditOrigin Origin()
    {
        if (AccountAuditContext.Current is { } caller)
            return caller;
        try
        {
            return services.GetService<IAuditOrigin>() ?? SystemAuditOrigin.Instance;
        }
        catch (Exception)
        {
            return SystemAuditOrigin.Instance;
        }
    }
}
