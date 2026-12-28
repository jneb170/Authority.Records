using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Modules.Records.UI.Services;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Demo;

/// <summary>
/// Keeps a scope of the seeder signed in as its account while the seeder works in it for minutes with the app open to everyone (the year
/// of history), until disposed.
/// </summary>
/// <remarks>
/// The scope's provider (<see cref="RevalidatingIdentityAuthenticationStateProvider"/>) checks its user every minute, and a changed
/// security stamp signs the scope out for good. A browser then signs in again; the seeder has none, so the demo admin's first sign-in,
/// which sets up an authenticator and so changes the stamp, ended the history part-way and nothing wrote the rest.
/// <para>
/// That check stays as it is for everyone. This signs the scope in again, more often than the check comes round, as the account stands
/// at that moment: the seeder goes on with the claims and roles the account holds now, never with ones it has lost. An account the check
/// would refuse whatever its stamp (deactivated, gone, or due to set a new password) is signed out here, for good too, and so is one
/// moved to another agency, where the rest of the work does not belong.
/// </para>
/// </remarks>
internal sealed class DemoSeederSignIn : IAsyncDisposable
{
    /// <summary>Well inside the provider's minute: setting the user starts the minute again, so its check meets a user signed in by then.</summary>
    public static readonly TimeSpan RenewalInterval = ActiveUserSecurityStampValidator.ValidationInterval / 4;

    private readonly IServiceScopeFactory _scopes;
    private readonly IHostEnvironmentAuthenticationStateProvider _authentication;
    private readonly ClaimsPrincipal _user;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _renewing;

    private DemoSeederSignIn(IServiceProvider scope, ClaimsPrincipal user, ILogger logger, TimeSpan? every)
    {
        _scopes = scope.GetRequiredService<IServiceScopeFactory>();
        _authentication = HostSet(scope);
        _user = user;
        _logger = logger;
        _renewing = RenewAsync(every ?? RenewalInterval);
    }

    /// <summary>Keeps a scope signed in as the account <see cref="SignInAsync"/> signed it in as.</summary>
    /// <param name="scope">The seeder's scope.</param>
    /// <param name="logger">Told when a renewal fails or the account may no longer work.</param>
    /// <param name="every"><see cref="RenewalInterval"/> unless a test asks for less.</param>
    public static async Task<DemoSeederSignIn> KeepAsync(IServiceProvider scope, ILogger logger, TimeSpan? every = null) =>
        new(scope, (await scope.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync()).User, logger, every);

    /// <summary>Signs a scope in as the account, as a Blazor circuit would be, so the tenant, user and modification contexts read it.</summary>
    public static async Task SignInAsync(IServiceProvider scope, ApplicationUser account)
    {
        var principal = await scope.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>().CreateAsync(account);
        HostSet(scope).SetAuthenticationState(Task.FromResult(new AuthenticationState(principal)));
    }

    /// <summary>Signs the scope in again as the account stands now, or out when it may no longer work; whether it may.</summary>
    internal async Task<bool> RenewOnceAsync()
    {
        // Runs beside the seeder's own work, so in a scope (and an accounts context) of its own.
        await using var scope = _scopes.CreateAsyncScope();
        var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
        var account = await signIn.UserManager.GetUserAsync(_user);
        var may = account is not null
            && WorksIn("jurisdiction", account.JurisdictionId) && WorksIn("agency", account.AgencyId)
            && await RevalidatingIdentityAuthenticationStateProvider.MayStaySignedInAsync(scope.ServiceProvider, signIn, account);
        var principal = may ? await signIn.CreateUserPrincipalAsync(account!) : new ClaimsPrincipal(new ClaimsIdentity());
        _authentication.SetAuthenticationState(Task.FromResult(new AuthenticationState(principal)));
        return may;

        bool WorksIn(string claim, Guid now) => _user.HasClaim(claim, now.ToString());
    }

    private async Task RenewAsync(TimeSpan every)
    {
        using var timer = new PeriodicTimer(every);
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token))
            {
                try
                {
                    if (await RenewOnceAsync())
                        continue;
                    _logger.LogWarning("Demo dataset: the account {UserId} may no longer do the seeder's work, so what it was to write is left out.",
                        _user.FindFirstValue(ClaimTypes.NameIdentifier));
                    return;
                }
                catch (Exception ex)
                {
                    // The scope keeps the user it has, and the provider's own check still comes round.
                    _logger.LogWarning(ex, "Demo dataset: could not renew the sign-in of the account {UserId}.",
                        _user.FindFirstValue(ClaimTypes.NameIdentifier));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Disposed: the work is done.
        }
    }

    private static IHostEnvironmentAuthenticationStateProvider HostSet(IServiceProvider scope) =>
        scope.GetRequiredService<AuthenticationStateProvider>() as IHostEnvironmentAuthenticationStateProvider
        ?? throw new InvalidOperationException("The authentication state provider does not accept a host-set user.");

    /// <summary>Ends the renewals; a scope must not be signed in after it is disposed, so this comes first.</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _renewing;
        _stop.Dispose();
    }
}
