using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Modules.Records.Application.Abstractions.Audit;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Services;

public sealed record ActiveAgencyOption(Guid Id, string Name, string Code);

/// <summary>How a choice of agency in the classic header ended (classic B0, D19).</summary>
public enum AgencySelectionResult
{
    /// <summary>Nothing changed: the agency is the one the page shows, or a page holds the selection lock.</summary>
    Unchanged,

    /// <summary>
    /// The session works in another agency than the one the page was loaded for: the choice moved it, or it moved or ended
    /// meanwhile, or the agency chosen is not one the account may work in now. The page reloads from the server, which
    /// loads it where the session works.
    /// </summary>
    Reload,

    /// <summary>The switch could not be recorded, so it did not happen (D8): the session is where it was.</summary>
    NotRecorded,
}

public interface IActiveAgencyContext
{
    event Action? Changed;

    IReadOnlyList<ActiveAgencyOption> AvailableAgencies { get; }
    Guid ActiveAgencyId { get; }
    string? ActiveAgencyName { get; }
    bool HasLoaded { get; }
    bool HasAvailableAgencies { get; }
    bool HasSelectedAgency { get; }
    bool IsSelectionLocked { get; }

    Task EnsureLoadedAsync();

    /// <summary>Moves the session to <paramref name="agencyId"/> through the one switch the API uses too (D6 to D8).</summary>
    Task<AgencySelectionResult> SetActiveAgencyAsync(Guid agencyId);

    /// <summary>
    /// Whether the session still works in the agency this page was loaded for (D19): false once another tab, the React app or
    /// a reset has moved it, or the session has ended. True before the context has loaded.
    /// </summary>
    Task<bool> MatchesSessionAsync();

    IDisposable AcquireSelectionLock();
}

/// <summary>
/// The classic header's agency (classic B0, D19): the agency the signed-in session works in, which the React app and every
/// other tab share. It is the server's own record of the session, resolved and checked against the account's agencies
/// as every request's is (D4, D5), and a choice in the header moves the session through <see cref="ActiveAgencySwitcher"/>,
/// audited in both agencies (D6 to D8). Nothing the browser stores or sends takes part.
/// </summary>
/// <remarks>
/// <para>
/// A request (a page's prerender, a PDF page) takes the answer <c>SessionStateMiddleware</c> put on it, so the request has
/// one answer throughout. A circuit has no request of its own: it reads the session through the switcher when it loads, and
/// again at each navigation (<see cref="MatchesSessionAsync"/>), where the layout reloads the page from the server when the
/// two differ. Until then the circuit keeps the agency its header shows, so the screen and its actions agree.
/// </para>
/// <para>
/// It reads no profile or agency through the management services: their interfaces are behind recording proxies (roadmap
/// 1.4, D15), which need <c>ITenantProvider</c>, and <c>BlazorTenantProvider</c> needs this context.
/// </para>
/// </remarks>
public sealed class ActiveAgencyContext(
    AuthenticationStateProvider authStateProvider,
    IHttpContextAccessor httpContextAccessor,
    ActiveAgencySwitcher switcher) : IActiveAgencyContext
{
    /// <summary>Names a circuit's check in the row a reset of the session's agency writes (D5).</summary>
    public const string CircuitStep = "ClassicHeader";

    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private List<ActiveAgencyOption> _availableAgencies = [];
    private Guid _activeAgencyId;
    private bool _hasLoaded;
    private int _selectionLockCount;

    public event Action? Changed;

    public IReadOnlyList<ActiveAgencyOption> AvailableAgencies => _availableAgencies;
    public Guid ActiveAgencyId => _activeAgencyId;
    public string? ActiveAgencyName => _availableAgencies.FirstOrDefault(x => x.Id == _activeAgencyId)?.Name;
    public bool HasLoaded => _hasLoaded;
    public bool HasAvailableAgencies => _availableAgencies.Count > 0;
    public bool HasSelectedAgency => _activeAgencyId != Guid.Empty;
    public bool IsSelectionLocked => _selectionLockCount > 0;

    public async Task EnsureLoadedAsync()
    {
        if (_hasLoaded)
            return;

        await _loadGate.WaitAsync();
        try
        {
            if (_hasLoaded)
                return;

            // A request has the middleware's answer (none for one that is anonymous or a Super user's); a circuit reads the
            // session.
            Apply(httpContextAccessor.HttpContext is { } http
                ? http.Features.Get<ActiveAgencyFeature>()
                : await SessionAgencyAsync(await UserAsync()));
            _hasLoaded = true;
        }
        finally
        {
            _loadGate.Release();
        }

        NotifyChanged();
    }

    public async Task<AgencySelectionResult> SetActiveAgencyAsync(Guid agencyId)
    {
        await EnsureLoadedAsync();

        if (IsSelectionLocked || agencyId == _activeAgencyId)
            return AgencySelectionResult.Unchanged;

        // Whatever the header sent, even an agency it did not offer: the switch decides, and records a refusal.
        ActiveAgencySwitchResult result;
        try
        {
            result = await switcher.SwitchAsync(await UserAsync(), agencyId, CancellationToken.None);
        }
        catch (AuditUnavailableException)
        {
            return AgencySelectionResult.NotRecorded;
        }

        // Where the session works now, whatever the outcome: the circuit follows it until the page reloads.
        var before = _activeAgencyId;
        Apply(result.Active);
        NotifyChanged();
        return result.Outcome is ActiveAgencySwitchOutcome.AlreadyActive && result.Active.AgencyId == before
            ? AgencySelectionResult.Unchanged
            : AgencySelectionResult.Reload;
    }

    public async Task<bool> MatchesSessionAsync()
    {
        if (!_hasLoaded)
            return true;

        var now = await SessionAgencyAsync(await UserAsync());
        return (now?.AgencyId ?? Guid.Empty) == _activeAgencyId;
    }

    public IDisposable AcquireSelectionLock()
    {
        Interlocked.Increment(ref _selectionLockCount);
        NotifyChanged();
        return new SelectionLockHandle(this);
    }

    private async Task<ClaimsPrincipal> UserAsync() => (await authStateProvider.GetAuthenticationStateAsync()).User;

    /// <summary>The agency the session works in now, read from the session itself; null for a user who works in none.</summary>
    private Task<ActiveAgencyFeature?> SessionAgencyAsync(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
            ? switcher.CurrentAsync(user, CircuitStep, CancellationToken.None)
            : Task.FromResult<ActiveAgencyFeature?>(null);

    private void Apply(ActiveAgencyFeature? active)
    {
        _availableAgencies = active?.Agencies.Select(a => new ActiveAgencyOption(a.Id, a.Name, a.Code)).ToList() ?? [];
        _activeAgencyId = active?.AgencyId ?? Guid.Empty;
    }

    private void ReleaseSelectionLock()
    {
        var updatedValue = Interlocked.Decrement(ref _selectionLockCount);
        if (updatedValue < 0)
            Interlocked.Exchange(ref _selectionLockCount, 0);

        NotifyChanged();
    }

    private void NotifyChanged() => Changed?.Invoke();

    private sealed class SelectionLockHandle(ActiveAgencyContext owner) : IDisposable
    {
        private ActiveAgencyContext? _owner = owner;

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.ReleaseSelectionLock();
        }
    }
}
