using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>
/// What a connection that calls the other system needs of its own (roadmap 1G.0 PR 13, D30): the secret its messages are signed with.
/// Storing one changes the connection's version, writes its audit row and adds a row to its history, as making a key does (CJIS AC-2(4)). As with a
/// key, it is no edit of what the connection is, so the second-person rule (D35) does not count it.
/// </summary>
public sealed partial class InterfaceConnection
{
    /// <summary>
    /// Stores the secret, encrypted by the caller, in <paramref name="held"/> (the connection's row, null where it has none) and answers the row. The
    /// earlier one signs nothing from then on.
    /// </summary>
    public InterfaceSigningSecret StoreSigningSecret(InterfaceSigningSecret? held, byte[] protectedSecret, int lifetimeDays, Guid byUserId, DateTime atUtc)
    {
        EnsureNotRetired();
        if (held is not null && held.ConnectionId != Id)
            throw new ArgumentException("The secret is another connection's.", nameof(held));
        var replaces = held is not null;
        var secret = held ?? InterfaceSigningSecret.For(this);
        secret.Store(protectedSecret, lifetimeDays, byUserId, atUtc);
        AddDomainEvent(new InterfaceSigningSecretStoredDomainEvent(Id, AgencyId, Name, replaces, secret.EndsUtc));
        var days = (int)Math.Round((secret.EndsUtc - secret.StoredUtc).TotalDays);
        Record(InterfaceConnectionChangeKinds.SecretStored,
            $"Signing secret {(replaces ? "replaced" : "stored")}, for at most {days} days.", byUserId, atUtc);
        return secret;
    }

    /// <summary>
    /// Says that a person had the other system asked whether it answers, and what came of it: one audit row. As <see cref="MessagesSentBack"/>, it changes
    /// nothing of the connection, and the caller marks its row changed so that the event is saved.
    /// </summary>
    /// <param name="cause">What was wrong; <see cref="InterfaceFailureCause.None"/> when it answered, and null when the check ended before that was known.</param>
    public void Checked(InterfaceFailureCause? cause) =>
        AddEventWithoutChange(new InterfaceConnectionCheckedDomainEvent(Id, AgencyId, Name, cause == InterfaceFailureCause.None, cause ?? InterfaceFailureCause.None));
}
