using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Domain.Evidence;

/// <summary>
/// The custody events that carry out a disposition request (roadmap 1.11, D16), one for each <see cref="EvidenceDispositionKind"/>: eight
/// end the item's custody, and <see cref="EvidenceCustodyKind.Retained"/> keeps it until a later day.
/// </summary>
public static class EvidenceDisposals
{
    private static readonly IReadOnlyDictionary<EvidenceDispositionKind, EvidenceCustodyKind> Kinds =
        new Dictionary<EvidenceDispositionKind, EvidenceCustodyKind>
        {
            [EvidenceDispositionKind.ReturnToOwner] = EvidenceCustodyKind.ReleasedToOwner,
            [EvidenceDispositionKind.Destroy] = EvidenceCustodyKind.Destroyed,
            [EvidenceDispositionKind.Sale] = EvidenceCustodyKind.Sold,
            [EvidenceDispositionKind.DeliverForDisposition] = EvidenceCustodyKind.Delivered,
            [EvidenceDispositionKind.ConvertToAgencyUse] = EvidenceCustodyKind.Converted,
            [EvidenceDispositionKind.TransferPermanently] = EvidenceCustodyKind.TransferredPermanently,
            [EvidenceDispositionKind.KeptByParty] = EvidenceCustodyKind.KeptByParty,
            [EvidenceDispositionKind.WriteOff] = EvidenceCustodyKind.WrittenOff,
            [EvidenceDispositionKind.Retain] = EvidenceCustodyKind.Retained,
        };

    private static readonly IReadOnlySet<EvidenceCustodyKind> All = Kinds.Values.ToHashSet();

    /// <summary>The event that carries out a disposition of this kind.</summary>
    public static EvidenceCustodyKind KindOf(EvidenceDispositionKind kind) => Kinds[kind];

    /// <summary>The act carries out a disposition: it names its request, and is never set aside once it has taken effect.</summary>
    public static bool CarriesOut(EvidenceCustodyKind kind) => All.Contains(kind);

    /// <summary>The act ends the item's custody.</summary>
    public static bool EndsCustody(EvidenceCustodyKind kind) => kind != EvidenceCustodyKind.Retained && CarriesOut(kind);

    /// <summary>The act leaves the item with the outside party its request names.</summary>
    public static bool GoesToAParty(EvidenceCustodyKind kind) => kind is EvidenceCustodyKind.Delivered
        or EvidenceCustodyKind.TransferredPermanently or EvidenceCustodyKind.KeptByParty;
}

/// <summary>
/// Who took an item for the outside party it is left with (roadmap 1.11, D7): the person and their staff or badge number as typed, never a
/// government identity document's, and the party's own reference.
/// </summary>
public sealed record EvidencePartyReceipt(string? PersonName, string? PersonNumber = null, string? Reference = null);

/// <summary>
/// The kind of photo identification whoever takes a returned item shows (roadmap 1.11, D7 and D17): the kind alone, as the number is a
/// person's to keep. Stored by name.
/// </summary>
public enum EvidenceIdentification
{
    DriverLicense = 0,
    StateIdentificationCard = 1,
    Passport = 2,
    MilitaryIdentification = 3,
    TribalIdentification = 4,

    /// <summary>A consular card, or another document of a foreign government but a passport.</summary>
    ForeignIdentification = 5,

    /// <summary>Another with a photo, such as an employer's for whoever collects for an organization.</summary>
    OtherPhotoIdentification = 6,
}

/// <summary>An item given back (roadmap 1.11, D17), as its event keeps it.</summary>
/// <param name="RecipientName">Whom it goes back to, by the name approved.</param>
/// <param name="Identification">What whoever took it showed.</param>
/// <param name="ReceivedByName">Who took it, where that is not the recipient.</param>
public sealed record EvidenceRelease(string RecipientName, EvidenceIdentification Identification, string? ReceivedByName = null)
{
    public static EvidenceRelease Checked(EvidenceRelease? release)
    {
        if (release is null || string.IsNullOrWhiteSpace(release.RecipientName))
            throw new DomainException("evidence.disposition.recipient", "Say who the item goes back to.");
        if (!Enum.IsDefined(release.Identification))
            throw new DomainException("evidence.disposition.identification", "Say what identification they showed.");
        return release with
        {
            RecipientName = release.RecipientName.Trim(),
            ReceivedByName = EvidenceHoldText.Line(release.ReceivedByName, EvidenceCustodyEvent.NameMaxLength, "evidence.party-person", "name of who took it"),
        };
    }
}
