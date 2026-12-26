namespace Shared.Infrastructure.Identity;

/// <summary>
/// One check of a password or a code at a time for one account (roadmap 1.5 PR 7a; CJIS AC-7). Identity adds a failed try to the count it
/// read before the check, and saves it only if the account has not changed since: of wrong tries checked at the same moment most were
/// not counted, so any number of them sent at once met an account that never locked. In turn, the sixth finds it locked.
/// In memory, for the one process that serves sign-in, as <see cref="SignInThrottle"/> is.
/// </summary>
public sealed class AccountCheckGate
{
    private readonly Dictionary<string, Turns> _accounts = [];

    /// <summary>Waits until nobody else's check of <paramref name="accountId"/> is under way. Disposing the answer lets the next one in.</summary>
    public async Task<IDisposable> EnterAsync(string accountId, CancellationToken cancellationToken)
    {
        Turns turns;
        lock (_accounts)
        {
            if (!_accounts.TryGetValue(accountId, out turns!))
                _accounts[accountId] = turns = new Turns();
            turns.Held++;
        }

        try
        {
            await turns.Gate.WaitAsync(cancellationToken);
        }
        catch
        {
            Leave(accountId, turns);
            throw;
        }
        return new Turn(this, accountId, turns);
    }

    /// <summary>The accounts being checked or waited for now.</summary>
    internal int Count
    {
        get
        {
            lock (_accounts)
                return _accounts.Count;
        }
    }

    private void Leave(string accountId, Turns turns)
    {
        lock (_accounts)
        {
            if (--turns.Held == 0)
                _accounts.Remove(accountId);
        }
    }

    /// <summary>An account's gate, and how many hold it or wait for it: nobody, and it is forgotten.</summary>
    private sealed class Turns
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public int Held;
    }

    private sealed class Turn(AccountCheckGate gate, string accountId, Turns turns) : IDisposable
    {
        private int _left;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _left, 1) != 0)
                return;
            turns.Gate.Release();
            gate.Leave(accountId, turns);
        }
    }
}
