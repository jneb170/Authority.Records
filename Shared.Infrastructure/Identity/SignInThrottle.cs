using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Shared.Infrastructure.Interfaces.Keys;

namespace Shared.Infrastructure.Identity;

/// <summary>What somebody is trying to do with a password or a code. Each has limits of its own (<see cref="SignInThrottle"/>).</summary>
public enum SignInTryKind
{
    /// <summary>Signing in: the password step, or the code step after it.</summary>
    SignIn,

    /// <summary>Unlocking a session, confirming the password in an open one, or changing one's own password.</summary>
    Reauthentication,
}

/// <summary>
/// The limits on wrong passwords and codes from one place (roadmap 1.5 PR 7a, D17): in a minute, at most
/// <see cref="TriesPerAccount"/> for one account from one client address, and at most <see cref="TriesPerAddress"/> from one
/// client address whatever the account. Past either, a try is refused before anything it holds is looked at, until the minute is
/// over. In memory, for the one process that serves sign-in.
/// </summary>
/// <remarks>
/// <para>
/// It stands in front of the account lockout (CJIS AC-7) and never counts for it: a refused try reaches no password check, uses up
/// no code and leaves <c>AccessFailedCount</c> as it was. The lockout is the one count kept for an account; this one is about where
/// tries come from, so a stranger's tries elsewhere never use up an officer's.
/// </para>
/// <para>
/// <b>A right password or code gives its try back</b> (<see cref="SignInTry.GiveBack"/>). A station whose people all reach the server
/// from one address can sign in together, however many they are; only wrong tries add up. A try counts while it is being checked, so
/// a burst of guesses sent at once is counted whole.
/// </para>
/// <para>
/// Signing in and re-authenticating are counted apart. Whoever floods the sign-in page from an address a station shares can hold up
/// its new sign-ins for as long as the flood lasts, and never the people already at work, who only unlock or confirm.
/// </para>
/// <para>
/// The address is the connection's, after the forwarded-headers middleware: behind a proxy whose <c>X-Forwarded-For</c> the server does
/// not read, everybody has the proxy's, and a warning says so. An IPv6 address counts as its /64, which one machine can hold whole.
/// Accounts are held as digests, because a password is often typed in the name's box.
/// </para>
/// </remarks>
public sealed class SignInThrottle(TimeProvider time, ILogger<SignInThrottle> logger)
{
    /// <summary>Wrong tries for one account from one address in a <see cref="Window"/>. Above the lockout's five, so a real account locks first.</summary>
    public const int TriesPerAccount = 10;

    /// <summary>Wrong tries from one address in a <see cref="Window"/>, whatever the account.</summary>
    public const int TriesPerAddress = 60;

    /// <summary>How long tries are counted together, from an address's first.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    /// <summary>
    /// The most addresses counted at once. Past it a new address is not counted: somebody who holds this many has as many tries as
    /// they like already, and refusing everybody else's would lock the agency out. The account lockout stands either way.
    /// </summary>
    public const int MostAddresses = 100_000;

    private readonly Lock _gate = new();
    private readonly Dictionary<(SignInTryKind Kind, string Address), AddressWindow> _windows = [];
    private readonly List<SignInRefusals> _over = [];
    private DateTime _lastSweepUtc;
    private bool _full;

    /// <summary>
    /// Counts a try before anything it holds is checked. Refused (<see cref="SignInTry.IsRefused"/>), the caller answers 429 and checks
    /// nothing; otherwise it checks, and calls <see cref="SignInTry.GiveBack"/> when the password or code was right.
    /// </summary>
    /// <param name="account">The name typed, or the account's own where it is known; null when there is none.</param>
    public SignInTry Begin(HttpContext http, SignInTryKind kind, string? account)
    {
        var address = InterfaceRefusedCalls.AddressOf(http.Connection.RemoteIpAddress);
        var name = Digest(account);
        SignInTry attempt;
        bool first, nowFull;
        lock (_gate)
        {
            var now = time.GetUtcNow().UtcDateTime;
            nowFull = false;
            if (!_windows.TryGetValue((kind, address), out var window) || window.IsOver(now))
            {
                if (window is not null)
                    Close((kind, address), window);
                if (_windows.Count >= MostAddresses && now - _lastSweepUtc >= TimeSpan.FromSeconds(1))
                    Sweep(now);
                if (_windows.Count >= MostAddresses)
                {
                    (nowFull, _full) = (!_full, true);
                    window = null;
                }
                else
                {
                    _full = false;
                    _windows[(kind, address)] = window = new AddressWindow(now);
                }
            }

            (attempt, first) = window is null
                ? (SignInTry.Uncounted, false)
                : window.Begin(this, now, name, ApiSource(http));
        }

        if (nowFull)
            logger.LogWarning("Sign-in tries come from more than {Addresses} addresses within a minute: those from others are not counted.", MostAddresses);
        if (first)
            logger.LogWarning(
                "Tries to {Kind} from {Address} are refused for {Seconds} seconds: too many wrong passwords or codes from there within a minute.{Proxy}",
                kind == SignInTryKind.SignIn ? "sign in" : "unlock or confirm a password", address, Seconds(attempt.RetryAfter),
                // The middleware that reads the address from the header leaves X-Original-For, and any earlier entries where they were.
                http.Request.Headers.ContainsKey("X-Forwarded-For") && !http.Request.Headers.ContainsKey("X-Original-For")
                    ? " The request came through a proxy whose X-Forwarded-For this server did not read, so everybody behind that proxy may be counted as this one address."
                    : "");
        return attempt;
    }

    /// <summary>Whole seconds of a wait, rounded up, at least one.</summary>
    public static int Seconds(TimeSpan wait) => Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds));

    /// <summary>
    /// Takes the refusals of the minutes that are over (of every minute when <paramref name="all"/>, as the host stops), once each,
    /// and forgets those minutes.
    /// </summary>
    internal IReadOnlyList<SignInRefusals> TakeRefusals(bool all)
    {
        lock (_gate)
        {
            Sweep(all ? DateTime.MaxValue : time.GetUtcNow().UtcDateTime);
            var taken = _over.ToList();
            _over.Clear();
            return taken;
        }
    }

    private void Sweep(DateTime now)
    {
        _lastSweepUtc = now == DateTime.MaxValue ? _lastSweepUtc : now;
        foreach (var (key, window) in _windows.Where(w => w.Value.IsOver(now)).ToList())
            Close(key, window);
    }

    private void Close((SignInTryKind Kind, string Address) key, AddressWindow window)
    {
        _windows.Remove(key);
        if (window.Refused > 0)
            _over.Add(new SignInRefusals(key.Kind, key.Address, window.Source!, window.FirstRefusedUtc, window.Refused));
    }

    private static string ApiSource(HttpContext http) =>
        http.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) ? AuditSources.Api : AuditSources.Web;

    /// <summary>
    /// The account as it is held: a digest of the name in the form Identity looks it up by (<c>UpperInvariantLookupNormalizer</c>), so two
    /// spellings that find one account are one count. Of a fixed size whatever was typed, and nothing typed stays in memory.
    /// </summary>
    private static string? Digest(string? account) =>
        string.IsNullOrWhiteSpace(account)
            ? null
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account.Trim().Normalize().ToUpperInvariant())));

    /// <summary>One address's minute, under the gate.</summary>
    internal sealed class AddressWindow(DateTime fromUtc)
    {
        private readonly Dictionary<string, int> _accounts = [];
        private int _tries;

        public int Refused { get; private set; }
        public DateTime FirstRefusedUtc { get; private set; }

        /// <summary>Where the first refused try came in: the pages or the API.</summary>
        public string? Source { get; private set; }

        public bool IsOver(DateTime now) => now >= fromUtc + Window || now < fromUtc;

        public (SignInTry Attempt, bool FirstRefusal) Begin(SignInThrottle throttle, DateTime now, string? account, string source)
        {
            var ofAccount = account is null ? 0 : _accounts.GetValueOrDefault(account);
            if (_tries >= TriesPerAddress || ofAccount >= TriesPerAccount)
            {
                if (Refused++ == 0)
                    (FirstRefusedUtc, Source) = (now, source);
                return (SignInTry.Refused(fromUtc + Window - now), Refused == 1);
            }

            _tries++;
            if (account is not null)
                _accounts[account] = ofAccount + 1;
            return (SignInTry.Counted(throttle, this, account), false);
        }

        public void GiveBack(string? account)
        {
            _tries--;
            if (account is null)
                return;
            if (_accounts[account] == 1)
                _accounts.Remove(account);
            else
                _accounts[account]--;
        }
    }

    internal void GiveBack(AddressWindow window, string? account)
    {
        lock (_gate)
            window.GiveBack(account);
    }
}

/// <summary>One try at signing in or re-authenticating, as <see cref="SignInThrottle.Begin"/> answered it.</summary>
public sealed class SignInTry
{
    private readonly SignInThrottle? _throttle;
    private readonly SignInThrottle.AddressWindow? _window;
    private readonly string? _account;
    private int _givenBack;

    private SignInTry(SignInThrottle? throttle, SignInThrottle.AddressWindow? window, string? account, TimeSpan retryAfter, bool isRefused) =>
        (_throttle, _window, _account, RetryAfter, IsRefused) = (throttle, window, account, retryAfter, isRefused);

    /// <summary>Too many wrong tries came before it: nothing may be checked.</summary>
    public bool IsRefused { get; }

    /// <summary>For a refused try, how long until its address may try again.</summary>
    public TimeSpan RetryAfter { get; }

    /// <summary>Says the password or code was right, so the try does not count. Once: a second call changes nothing.</summary>
    public void GiveBack()
    {
        if (_window is not null && Interlocked.Exchange(ref _givenBack, 1) == 0)
            _throttle!.GiveBack(_window, _account);
    }

    internal static readonly SignInTry Uncounted = new(null, null, null, TimeSpan.Zero, false);
    internal static SignInTry Refused(TimeSpan retryAfter) => new(null, null, null, retryAfter, true);
    internal static SignInTry Counted(SignInThrottle throttle, SignInThrottle.AddressWindow window, string? account) =>
        new(throttle, window, account, TimeSpan.Zero, false);
}

/// <summary>The tries refused from one address in one minute, for the audit trail's one row about them.</summary>
/// <param name="Address">The address the tries were counted under: an IPv6 one's /64 network.</param>
/// <param name="Source">Where the first of them came in (<see cref="AuditSources"/>).</param>
internal sealed record SignInRefusals(SignInTryKind Kind, string Address, string Source, DateTime FirstUtc, int Count);
