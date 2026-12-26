using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common.Privileged;

/// <summary>
/// Which sessions have spent their latest password check on a privileged function (roadmap 1.5 PR 7b, D19), for agencies whose
/// <c>PrivilegedReauthenticationMinutes</c> is 0: each check is good for one change there. Nothing is kept for any other agency.
/// </summary>
/// <remarks>
/// Kept in this process, which is the only one that serves the application. After a restart a check up to
/// <see cref="ConfigurationKeys.MaxPrivilegedReauthenticationMinutes"/> minutes old can be spent once more.
/// </remarks>
public sealed class ReauthenticationUses
{
    private readonly Lock _gate = new();

    // By session: the latest password check that is spent. Every earlier one is spent too.
    private readonly Dictionary<string, DateTime> _spent = new(StringComparer.Ordinal);

    /// <summary>
    /// Spends the check a session made at <paramref name="authenticatedUtc"/>. False when it is spent already, so of two changes
    /// sent at once on one check only one goes ahead.
    /// </summary>
    public bool TrySpend(string sessionId, DateTime authenticatedUtc, DateTime nowUtc)
    {
        lock (_gate)
        {
            Forget(nowUtc);
            if (_spent.TryGetValue(sessionId, out var spent) && spent >= authenticatedUtc)
                return false;
            _spent[sessionId] = authenticatedUtc;
            return true;
        }
    }

    /// <summary>Whether the check a session made at <paramref name="authenticatedUtc"/> is spent. Spends nothing.</summary>
    public bool IsSpent(string sessionId, DateTime authenticatedUtc)
    {
        lock (_gate)
            return _spent.TryGetValue(sessionId, out var spent) && spent >= authenticatedUtc;
    }

    /// <summary>Gives back a check whose change was refused, unless a later one has been spent since.</summary>
    public void GiveBack(string sessionId, DateTime authenticatedUtc)
    {
        lock (_gate)
        {
            if (_spent.TryGetValue(sessionId, out var spent) && spent == authenticatedUtc)
                _spent[sessionId] = authenticatedUtc.AddTicks(-1);
        }
    }

    // A check this old is refused for its age, so whether it was spent no longer matters. A minute over, so that one read as young
    // enough a moment ago is not forgotten here first.
    private void Forget(DateTime nowUtc)
    {
        var before = nowUtc.AddMinutes(-ConfigurationKeys.MaxPrivilegedReauthenticationMinutes - 1);
        foreach (var (session, _) in _spent.Where(s => s.Value < before).ToList())
            _spent.Remove(session);
    }
}
