using System.Text.Json.Serialization;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Domain.Evidence;

/// <summary>
/// The ground of the state's law on which evidence it has kept may go (roadmap 1.11, D18; <see cref="EvidenceDispositionLaw"/>): in Texas the
/// conditions of Code of Criminal Procedure arts. 38.43 and 38.50. Whoever asks names it, and the prosecutor's document says that it is met.
/// Stored by name.
/// </summary>
public enum EvidenceReleaseGround
{
    /// <summary>
    /// The years the law names have passed and the limitation period has run: for an offense someone was never caught for (art. 38.43(c)(1)), and
    /// for a sexual assault kit whether or not anyone was (art. 38.43(c-1)). Where somebody was convicted, with the notices of art. 38.43(d).
    /// </summary>
    LimitationExpired = 0,

    /// <summary>
    /// Every sentence, supervision or commitment is over and nobody is still sought, and the defendant, their last attorney and the court had
    /// notice (art. 38.43(c)(2), (d)).
    /// </summary>
    SentenceServed = 1,

    /// <summary>Blood or urine of an intoxication case with no charge, or one dismissed without prejudice (art. 38.50(c)(1)).</summary>
    SpecimenNoCharge = 2,

    /// <summary>Blood or urine of an intoxication case whose sentence or supervision is over (art. 38.50(c)(2)).</summary>
    SpecimenSentenceServed = 3,

    /// <summary>Blood or urine of an intoxication case that ended in an acquittal or a dismissal with prejudice (art. 38.50(c)(3)).</summary>
    SpecimenAcquitted = 4,

    /// <summary>
    /// The law does not have it kept: it is evidence of no felony, or of a case that ended in an acquittal or a dismissal with nobody still
    /// sought (the owner, 22 December 2026). No years and no notices go with it, and it is never a sexual assault kit's.
    /// </summary>
    NotKept = 5,
}

/// <summary>
/// How the owner of unclaimed property was told of it (roadmap 1.11, D18), where the state's law asks for it: in Texas, Code of Criminal
/// Procedure art. 18.17(b) to (d-2). Stored by name.
/// </summary>
public enum EvidenceOwnerNotice
{
    /// <summary>By certified mail to the owner's last known address.</summary>
    CertifiedMail = 0,

    /// <summary>Published once in a newspaper, for an owner or an address nobody knows.</summary>
    Newspaper = 1,

    /// <summary>Posted once on the agency's website and its social media.</summary>
    AgencyWebsites = 2,

    /// <summary>
    /// Given to a person arrested for a fine-only offense, about what was seized from them then. Its day is that of their release, from which the
    /// law counts.
    /// </summary>
    AtRelease = 3,

    /// <summary>None: the owner or their address is unknown, and the property is worth less than the law asks a notice for.</summary>
    OwnerUnknownLowValue = 4,
}

/// <summary>
/// What the custodian says is so when they carry a disposition out: where the state's law depends on it (roadmap 1.11, D18), and of a return in
/// every state (D17). Kept by name in the event.
/// </summary>
public enum EvidenceAttestation
{
    /// <summary>No written objection to the destruction came within the time the law gives for one.</summary>
    NoObjectionReceived = 0,

    /// <summary>The weapon was seized with an offense, and a federally licensed firearms dealer bought it: nobody else may.</summary>
    SoldToLicensedDealer = 1,

    /// <summary>The firearm was taken in an emergency detention, and a federally licensed firearms dealer sold it, to whoever bought it.</summary>
    SoldByLicensedDealer = 2,

    /// <summary>Nobody claimed the property in the time the notice to its owner gave.</summary>
    NotClaimed = 3,

    /// <summary>
    /// A check found no agency looking for the item as stolen, or whoever it goes back to is the owner it was stolen from. Asked of a return in
    /// every state.
    /// </summary>
    StolenCheckMade = 4,

    /// <summary>Whoever a firearm or weapon goes back to may lawfully possess it, as a check showed. Asked in every state.</summary>
    RecipientMayPossessWeapon = 5,
}

/// <summary>How the custodian is asked for an attestation, and how an event keeps those given.</summary>
public static class EvidenceAttestations
{
    /// <summary>The width of the event's column: every one of them, and room for more.</summary>
    public const int MaxLength = 200;

    /// <summary>What to confirm, as a refusal and the screen say it.</summary>
    public static string Asks(EvidenceAttestation attestation) => attestation switch
    {
        EvidenceAttestation.NoObjectionReceived => "Confirm that no written objection to the destruction came in the time the law gives for one.",
        EvidenceAttestation.SoldToLicensedDealer => "Confirm that a federally licensed firearms dealer bought the weapon: the law lets nobody else buy it.",
        EvidenceAttestation.SoldByLicensedDealer => "Confirm that a federally licensed firearms dealer sold the firearm, as the law asks.",
        EvidenceAttestation.NotClaimed => "Confirm that nobody claimed the property in the time the notice to its owner gave.",
        EvidenceAttestation.StolenCheckMade => "Confirm that a stolen check was made, and that nothing in it stops the return.",
        EvidenceAttestation.RecipientMayPossessWeapon => "Confirm that a check shows that whoever it goes back to may lawfully possess the weapon.",
        _ => throw new ArgumentOutOfRangeException(nameof(attestation), attestation, null),
    };

    /// <summary>Their names in one order, separated by commas; null for none.</summary>
    public static string? Write(IReadOnlyCollection<EvidenceAttestation> attested) =>
        attested.Count == 0 ? null : string.Join(",", attested.Distinct().Order());

    /// <summary>What <see cref="Write"/> wrote, but for a name a later version of this application wrote.</summary>
    public static IReadOnlyList<EvidenceAttestation> Read(string? stored) =>
        Enum.GetValues<EvidenceAttestation>().Where(a => stored?.Split(',').Contains(a.ToString()) == true).ToList();
}

/// <summary>
/// What a request records because the law of the agency's state asks for it (roadmap 1.11, D18). Which item needs which of them is
/// <see cref="EvidenceDispositionLaw"/>'s, at every step; here only that they go together and with the kind. Taken only from an agency whose
/// state has such rules.
/// </summary>
/// <param name="Ground">The ground on which kept evidence may go.</param>
/// <param name="DefendantNoticeProvedOn">When proof came that the defendant had the notice of the destruction; of several defendants, the last.</param>
/// <param name="AttorneyNoticeMailedOn">When the notice was mailed to their last attorney of record.</param>
/// <param name="CourtNoticeMailedOn">When it was mailed to the convicting court.</param>
/// <param name="RetentionNoticeOn">When the person a specimen was taken from had notice of how long it is kept.</param>
/// <param name="OwnerNotice">How the owner of unclaimed property was told.</param>
/// <param name="OwnerNoticeOn">When, but for <see cref="EvidenceOwnerNotice.OwnerUnknownLowValue"/>.</param>
/// <param name="FairMarketValue">What the item is worth, in dollars; of several, the one worth the most.</param>
/// <param name="SaleNoticeOn">When the notice of the sale was published.</param>
/// <param name="ReturnNoticeOn">When the agency gave written notice of how a firearm taken in an emergency detention is returned.</param>
/// <param name="ReturnRequestedOn">When the owner of such a firearm asked for it back in writing.</param>
/// <param name="OwnershipContested">Whether anyone disputes whose the items are: said of every item of a return, stolen or not.</param>
public sealed record EvidenceStateTerms(
    EvidenceReleaseGround? Ground = null,
    DateOnly? DefendantNoticeProvedOn = null,
    DateOnly? AttorneyNoticeMailedOn = null,
    DateOnly? CourtNoticeMailedOn = null,
    DateOnly? RetentionNoticeOn = null,
    EvidenceOwnerNotice? OwnerNotice = null,
    DateOnly? OwnerNoticeOn = null,
    decimal? FairMarketValue = null,
    DateOnly? SaleNoticeOn = null,
    DateOnly? ReturnNoticeOn = null,
    DateOnly? ReturnRequestedOn = null,
    bool? OwnershipContested = null)
{
    public const decimal MaxFairMarketValue = 99_999_999.99m;

    /// <summary>The scale of the value's column.</summary>
    public const int FairMarketValueScale = 2;

    private static readonly EvidenceStateTerms Nothing = new();

    /// <summary>Nothing is recorded.</summary>
    [JsonIgnore]
    public bool IsEmpty => this == Nothing;

    /// <summary>The first thing wrong with these for a disposition of this kind, with the term it is about, or null.</summary>
    public (string Term, string Message)? ProblemFor(EvidenceDispositionKind kind, DateOnly today)
    {
        foreach (var (term, day) in new[]
                 {
                     (nameof(DefendantNoticeProvedOn), DefendantNoticeProvedOn), (nameof(AttorneyNoticeMailedOn), AttorneyNoticeMailedOn),
                     (nameof(CourtNoticeMailedOn), CourtNoticeMailedOn), (nameof(RetentionNoticeOn), RetentionNoticeOn), (nameof(OwnerNoticeOn), OwnerNoticeOn),
                     (nameof(SaleNoticeOn), SaleNoticeOn), (nameof(ReturnNoticeOn), ReturnNoticeOn),
                 })
        {
            if (day > today)
                return (term, "A notice is recorded once it was given, not before.");
            if (day < EvidenceHoldRelease.EarliestConclusion)
                return (term, "Check the year of the notice.");
        }
        return GroundProblem(kind) ?? OwnerProblem(kind) ?? SaleProblem(kind) ?? ReturnProblem(kind, today);
    }

    private (string Term, string Message)? GroundProblem(EvidenceDispositionKind kind)
    {
        if (Ground is { } ground && !Enum.IsDefined(ground))
            return (nameof(Ground), "Choose the ground on which the evidence may go.");
        if (Ground is not null && !EvidenceDispositionRules.TakesAnOrder(kind))
            return (nameof(Ground), "A ground goes with evidence that is let go.");
        // The grounds are the law's for a destruction. What it has kept goes back to nobody on them (the owner, 22 December 2026).
        if (Ground is not null && kind == EvidenceDispositionKind.ReturnToOwner)
            return (nameof(Ground), "These grounds are not for a return: evidence the law has kept goes back only as a court's order directs.");

        var notices = new[]
        {
            (Term: nameof(DefendantNoticeProvedOn), Day: DefendantNoticeProvedOn, What: "proof came that the defendant had the notice"),
            (Term: nameof(AttorneyNoticeMailedOn), Day: AttorneyNoticeMailedOn, What: "the notice was mailed to the defendant's last attorney"),
            (Term: nameof(CourtNoticeMailedOn), Day: CourtNoticeMailedOn, What: "the notice was mailed to the convicting court"),
        };
        // The three go together. The limitation period can run with nobody convicted, and then there are none.
        var served = Ground == EvidenceReleaseGround.SentenceServed;
        var takesThem = served || Ground == EvidenceReleaseGround.LimitationExpired;
        var needsThem = served || (takesThem && notices.Any(n => n.Day is not null));
        foreach (var (term, day, what) in notices)
        {
            if (needsThem && day is null)
                return (term, $"Give the day {what}. {(served ? "Where there was no defendant to notify, this is not the ground." : "Where nobody was convicted, give none of the three.")}");
            if (!takesThem && day is not null)
                return (term, "This notice goes with evidence kept until a sentence was served or the limitation period ran.");
        }
        var specimenOfACharge = Ground is EvidenceReleaseGround.SpecimenSentenceServed or EvidenceReleaseGround.SpecimenAcquitted;
        if (specimenOfACharge != (RetentionNoticeOn is not null))
            return (nameof(RetentionNoticeOn), specimenOfACharge
                ? "Give the day the person had notice of how long the specimen is kept."
                : "This notice goes with a blood or urine specimen of a case that was charged.");
        return null;
    }

    private (string Term, string Message)? OwnerProblem(EvidenceDispositionKind kind)
    {
        if (OwnerNotice is null)
            return OwnerNoticeOn is null ? null : (nameof(OwnerNotice), "Say how the owner was told.");
        if (!Enum.IsDefined(OwnerNotice.Value))
            return (nameof(OwnerNotice), "Say how the owner was told.");
        // The city's or county's officer tells the owner of what is delivered to them, but for the notice given at a release. After that one, and
        // where nobody knows the owner of little, the law has the property sold, given away or kept: it says nothing of destroying it.
        var goes = kind switch
        {
            EvidenceDispositionKind.Sale or EvidenceDispositionKind.ConvertToAgencyUse => true,
            EvidenceDispositionKind.DeliverForDisposition => OwnerNotice == EvidenceOwnerNotice.AtRelease,
            EvidenceDispositionKind.Destroy => OwnerNotice is not (EvidenceOwnerNotice.AtRelease or EvidenceOwnerNotice.OwnerUnknownLowValue),
            _ => false,
        };
        if (!goes)
            return (nameof(OwnerNotice), OwnerNotice switch
            {
                EvidenceOwnerNotice.AtRelease => "A notice given at a release goes with property the agency delivers for disposition, sells or keeps.",
                EvidenceOwnerNotice.OwnerUnknownLowValue => "Property of an unknown owner goes with no notice only when the agency sells or keeps it. To destroy it, publish one first.",
                _ => "A notice to the owner goes with property the agency sells, destroys or keeps.",
            });
        var dated = OwnerNotice != EvidenceOwnerNotice.OwnerUnknownLowValue;
        if (dated != (OwnerNoticeOn is not null))
            return (nameof(OwnerNoticeOn), dated ? "Give the day the owner was told." : "No notice was given, so it has no day.");
        if (!dated && FairMarketValue is null)
            return (nameof(FairMarketValue), "Say what the property is worth.");
        return null;
    }

    private (string Term, string Message)? SaleProblem(EvidenceDispositionKind kind)
    {
        if (FairMarketValue is { } value)
        {
            if (kind is not (EvidenceDispositionKind.Sale or EvidenceDispositionKind.ConvertToAgencyUse))
                return (nameof(FairMarketValue), "A value goes with property the agency sells or keeps.");
            if (value is < 0 or > MaxFairMarketValue || decimal.Round(value, FairMarketValueScale) != value)
                return (nameof(FairMarketValue), "Give the value in dollars and cents.");
        }
        if (SaleNoticeOn is not null && kind != EvidenceDispositionKind.Sale)
            return (nameof(SaleNoticeOn), "A notice of the sale goes with a sale.");
        if (ReturnNoticeOn is not null && kind != EvidenceDispositionKind.Sale)
            return (nameof(ReturnNoticeOn), "The notice of how the firearm is returned goes with its sale.");
        return null;
    }

    private (string Term, string Message)? ReturnProblem(EvidenceDispositionKind kind, DateOnly today)
    {
        if (OwnershipContested is not null && kind != EvidenceDispositionKind.ReturnToOwner)
            return (nameof(OwnershipContested), "Whether the ownership is contested is said of a return.");
        if (ReturnRequestedOn is not { } asked)
            return null;
        return kind != EvidenceDispositionKind.ReturnToOwner ? (nameof(ReturnRequestedOn), "A written request for a firearm goes with its return.")
            : asked > today ? (nameof(ReturnRequestedOn), "The owner cannot have asked in the future.")
            : asked < EvidenceHoldRelease.EarliestConclusion ? (nameof(ReturnRequestedOn), "Check the year of the request.")
            : null;
    }
}
