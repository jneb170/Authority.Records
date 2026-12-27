namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Which accounts cannot sign in now, read from the accounts store, for a Super user's unlock of an administrator nobody else can
/// unlock (roadmap 1.5; <c>LockedOutAdministratorRule</c>). It reads only: the unlock itself is
/// <see cref="IUserAccountAdministration.UnlockAsync"/>, as an agency administrator's is.
/// </summary>
public interface IAccountLockouts
{
    /// <summary>
    /// The active accounts of <paramref name="jurisdictionId"/> that wrong passwords or codes have locked (CJIS AC-7), by name. An
    /// account that was deactivated is not one: unlocking it lets nobody in.
    /// </summary>
    Task<IReadOnlyList<LockedOutAccount>> GetLockedOutAsync(Guid jurisdictionId, CancellationToken cancellationToken = default);

    /// <summary>Whether the account is one of those <see cref="GetLockedOutAsync"/> lists, in whatever jurisdiction it is.</summary>
    Task<bool> IsLockedOutAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Those of <paramref name="userIds"/> who can sign in now if they know their password: the account is there, active and not
    /// locked, and its password is not a temporary one whose days have passed.
    /// </summary>
    Task<IReadOnlySet<Guid>> GetAbleToSignInAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default);
}

/// <summary>A locked account, as a Super user is shown it: who it is, and nothing of what it holds.</summary>
/// <param name="TemporaryPasswordExpired">Its password is a temporary one whose days have passed: once unlocked it still cannot sign in.</param>
public sealed record LockedOutAccount(Guid UserId, string Name, string Email, bool TemporaryPasswordExpired);
