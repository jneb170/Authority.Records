namespace Shared.Infrastructure.Identity;

/// <summary>
/// The maintenance notice for every agency of the installation (roadmap 1.6, D32): one row at most, with the accounts because no
/// agency owns it, and stored rather than host configuration because it changes without a restart.
/// </summary>
public sealed class InstallationNotice
{
    /// <summary>The one row's key: a second notice cannot be stored beside the first.</summary>
    public const int OnlyId = 1;

    public int Id { get; private set; } = OnlyId;
    public string Message { get; private set; } = string.Empty;

    /// <summary>When the maintenance begins; the notice shows until then.</summary>
    public DateTime AtUtc { get; private set; }

    /// <summary>When this message and time were set. Any change sets it again: users are told from then on.</summary>
    public DateTime SetAtUtc { get; private set; }

    /// <summary>The Super user who set it. No foreign key: the notice outlives the account.</summary>
    public Guid SetByUserId { get; private set; }

    /// <summary>Changes with every change, so a second one that began from the same notice is refused.</summary>
    public Guid ConcurrencyStamp { get; private set; }

    private InstallationNotice() { }

    public static InstallationNotice Create(string message, DateTime atUtc, Guid setByUserId, DateTime nowUtc)
    {
        var notice = new InstallationNotice();
        notice.Set(message, atUtc, setByUserId, nowUtc);
        return notice;
    }

    /// <summary>Whether anything changed: the same message and time again keep when, and by whom, they were first set.</summary>
    public bool Set(string message, DateTime atUtc, Guid setByUserId, DateTime nowUtc)
    {
        if (ConcurrencyStamp != Guid.Empty && Message == message && AtUtc == atUtc)
            return false;
        Message = message;
        AtUtc = atUtc;
        SetAtUtc = nowUtc;
        SetByUserId = setByUserId;
        ConcurrencyStamp = Guid.NewGuid();
        return true;
    }
}
