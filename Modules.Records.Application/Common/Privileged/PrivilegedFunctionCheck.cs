using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common.Privileged;

/// <summary>
/// Whether the signed-in person gave their password recently enough for a privileged function (roadmap 1.5 PR 7b, D19; CJIS
/// IA-11, AC-6(1)). The one rule both doors follow: <c>ReauthenticationBehavior</c> for a MediatR request, and the proxies of the
/// user, agency and jurisdiction services for a call that changes something.
/// </summary>
/// <remarks>
/// <para>
/// Recent means the session's sign-in or latest password check (<see cref="SessionGateResult.LastAuthenticatedUtc"/>) is less than
/// the session's window old (<see cref="SessionGateResult.PrivilegedWindow"/>: the strictest among the person's agencies, D8). A
/// session that does not say when, or how long, is asked: the check fails closed.
/// </para>
/// <para>
/// A window of 0 asks every time: a sign-in does not count, and each password check covers one change, made within
/// <see cref="ConfigurationKeys.MaxPrivilegedReauthenticationMinutes"/> minutes of it. A change that is refused leaves the check
/// unspent, so correcting a field does not cost another password. One that was cut off or failed unexpectedly spends it: part of it
/// may have been saved.
/// </para>
/// <para>
/// Work with no browser session behind it (<see cref="SessionGateStatus.NoSession"/>: background work, the demo seeder) has nobody
/// to ask and passes, as it passes the session gate. What a privileged function calls on its way is part of it and is not asked again.
/// </para>
/// </remarks>
public sealed class PrivilegedFunctionCheck(ISessionGate gate, ReauthenticationUses uses, TimeProvider? time = null)
{
    private static readonly TimeSpan OldestCheck = TimeSpan.FromMinutes(ConfigurationKeys.MaxPrivilegedReauthenticationMinutes);

    private static readonly AsyncLocal<bool> Inside = new();

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>
    /// Runs <paramref name="function"/>, or throws <see cref="ReauthenticationRequiredException"/> before it starts when the password
    /// is needed again. A session that is locked or has ended is refused as the session gate refuses it.
    /// </summary>
    /// <param name="saysNo">Whether what the function returned is a refusal, for one that says no without an exception.</param>
    public async Task<T> RunAsync<T>(Func<Task<T>> function, CancellationToken cancellationToken = default, Func<T, bool>? saysNo = null)
    {
        if (Inside.Value)
            return await function();

        var session = await gate.EnsureOpenAsync(cancellationToken);
        if (session.Status == SessionGateStatus.NoSession)
            return await function();

        var spent = Spend(session);
        // Set here, so it reaches what the function calls and nothing beside or after it.
        Inside.Value = true;
        try
        {
            var result = await function();
            if (spent is { } unused && saysNo?.Invoke(result) == true)
                uses.GiveBack(unused.SessionId, unused.AuthenticatedUtc);
            return result;
        }
        catch (Exception exception) when (spent is { } check && WasRefused(exception))
        {
            uses.GiveBack(check.SessionId, check.AuthenticatedUtc);
            throw;
        }
    }

    /// <summary>Whether the application said no, rather than stopped partway.</summary>
    private static bool WasRefused(Exception exception) =>
        RequestExceptionClassifier.Classify(exception) is not (AuditOutcomes.Cancelled or AuditOutcomes.Failed);

    /// <summary>The check that a window of 0 spends on this change, or null when the window has room for more than one.</summary>
    private (string SessionId, DateTime AuthenticatedUtc)? Spend(SessionGateResult session)
    {
        if (session is not { LastAuthenticatedUtc: { } authenticated, PrivilegedWindow: { } window })
            throw new ReauthenticationRequiredException();

        var now = _time.GetUtcNow().UtcDateTime;
        if (window > TimeSpan.Zero)
            return now < authenticated + window ? null : throw new ReauthenticationRequiredException();

        if (session is not { SessionId: { } id, SignedInUtc: { } signedIn } || authenticated <= signedIn || now >= authenticated + OldestCheck
            || !uses.TrySpend(id, authenticated, now))
            throw new ReauthenticationRequiredException();
        return (id, authenticated);
    }
}
