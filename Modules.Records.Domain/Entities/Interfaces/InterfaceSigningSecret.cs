using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>
/// The secret a connection signs what it sends with (roadmap 1G.0 PR 13, D30): the other system holds the same one, and knows by it that a
/// message is this agency's and arrived as it left. The other party gives it and a person stores it, encrypted under the field key and bound to
/// its connection; nothing answers it again, and it is in no log, event, history or export. One for each connection: a new one takes the place
/// of the old at once.
/// </summary>
/// <remarks>
/// It is an authenticator as a key is (CJIS IA-5 f), so it lasts the agency's days before a key must be replaced, 365 at most
/// (<see cref="InterfaceKey.MaxLifetimeDays"/>), and nothing is sent with it after that.
/// </remarks>
public sealed class InterfaceSigningSecret : IMultiTenant, IAgencyOwned
{
    /// <summary>Fewer characters than this could be guessed: 32 random hexadecimal ones hold 128 bits.</summary>
    public const int MinLength = 32;
    public const int MaxLength = 256;

    /// <summary>Fewer different characters than this is no random text.</summary>
    public const int MinDifferentCharacters = 8;

    public Guid ConnectionId { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The secret, as the field protector wrote it for <see cref="ProtectionContext"/>.</summary>
    public byte[] Protected { get; private set; } = [];

    public DateTime StoredUtc { get; private set; }
    public Guid StoredByUserId { get; private set; }

    /// <summary>From then on it signs nothing.</summary>
    public DateTime EndsUtc { get; private set; }

    /// <summary>Counts how often it was replaced: two people who store one at the same moment do not both think theirs is in use.</summary>
    public long Revision { get; private set; }

    private InterfaceSigningSecret() { } // EF Core materialization.

    internal static InterfaceSigningSecret For(InterfaceConnection connection) => new()
    {
        ConnectionId = connection.Id, JurisdictionId = connection.JurisdictionId, AgencyId = connection.AgencyId,
    };

    internal void Store(byte[] protectedSecret, int lifetimeDays, Guid byUserId, DateTime atUtc)
    {
        if (protectedSecret is not { Length: > 0 })
            throw new ArgumentException("A secret is stored encrypted.", nameof(protectedSecret));
        ArgumentOutOfRangeException.ThrowIfLessThan(lifetimeDays, 1);
        Protected = protectedSecret;
        StoredUtc = atUtc;
        StoredByUserId = byUserId;
        EndsUtc = atUtc.AddDays(Math.Min(lifetimeDays, InterfaceKey.MaxLifetimeDays));
        Revision++;
    }

    public bool WorksAt(DateTime nowUtc) => nowUtc < EndsUtc;

    /// <summary>What the stored secret is bound to: one copied to another connection's row does not open there.</summary>
    public static string ProtectionContext(Guid connectionId) => $"interface-signing-secret:{connectionId:N}";

    /// <summary>
    /// The secret as it is used: the text the other party gave, without the blanks a copy brings at its ends. Refuses one that could be guessed, and one with a
    /// blank or a character that is not plain ASCII inside, which two systems could turn into different bytes. The refusals quote nothing of it.
    /// </summary>
    public static string Checked(string? text)
    {
        var secret = text?.Trim() ?? string.Empty;
        if (secret.Length is < MinLength or > MaxLength)
            throw new DomainException("interface.secret.length", $"The secret must have {MinLength} to {MaxLength} characters.");
        if (secret.Any(c => c is <= ' ' or > '~'))
            throw new DomainException("interface.secret.characters",
                "The secret may hold letters, digits and signs of the English keyboard, with no space inside.");
        if (secret.Distinct().Count() < MinDifferentCharacters)
            throw new DomainException("interface.secret.weak", "The secret repeats a few characters. Ask the other party for a random one.");
        return secret;
    }
}
