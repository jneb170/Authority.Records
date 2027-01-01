using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Domain.Evidence;

/// <summary>Who signs an item off before anyone may approve its disposition (roadmap 1.11, D14 and D15). Stored by name.</summary>
public enum EvidenceSignOffKind
{
    /// <summary>The case's primary investigator, else the officer who answers for the report, in their own session.</summary>
    CaseOfficer = 0,

    /// <summary>The prosecutor, by the document they sent, recorded by someone who did not ask for the disposition.</summary>
    Prosecutor = 1,
}

/// <summary>Why a disposition of one item is refused: a rule's code and what it says, never a report, an order or a person.</summary>
public sealed record EvidenceDispositionProblem(string Code, string Message);

/// <summary>The codes the disposition workflow refuses with (roadmap 1.11, "Disposition").</summary>
public static class EvidenceDispositionCodes
{
    public const string OnHold = "evidence.on-hold";
    public const string NotEligible = "evidence.not-eligible";
    public const string SignOffRequired = "evidence.sign-off-required";
    public const string SeparationOfDuties = "evidence.separation-of-duties";
    public const string State = "evidence.state";
    public const string UnlawfulReturn = "evidence.unlawful-return";

    /// <summary>The law has the custodian say something when they carry it out, and they did not (<see cref="EvidenceAttestation"/>).</summary>
    public const string AttestationRequired = "evidence.disposition.attestation";

    /// <summary>The order named does not hold the item, is not in the register, or is one the caller may not read.</summary>
    public const string Order = "evidence.disposition.order";

    /// <summary>The day a kept item was to be looked at again came before the request was approved.</summary>
    public const string ReviewDay = "evidence.disposition.review-day";

    /// <summary>The prosecutor's document is older than what set the item's sign-offs aside.</summary>
    public const string OldDocument = "evidence.disposition.old-document";

    /// <summary>The terms changed since the caller read them: a 409, to read the request again.</summary>
    public const string TermsChanged = "evidence.disposition.terms-changed";
}

/// <summary>One hold over an item, as the disposition rules read it (<see cref="EvidenceHoldRules"/>).</summary>
/// <param name="CourtOrderId">The order of the register that gives it, for D28's exemption.</param>
/// <param name="LeftToOtherOrders">
/// Somebody has read that order and answered what it says of evidence, and it leaves this item to another one (<see cref="Entities.CourtOrder.LeavesEvidence(Guid)"/>). Without it two orders on one
/// report that each direct an item would wait for each other for good.
/// </param>
/// <param name="OrderDirectsNothing">
/// Somebody has read that order and answered that it says to do nothing with evidence (<see cref="Entities.CourtOrder.DirectsNoEvidence"/>). A request that names it as directing the item
/// says otherwise, so on its word the item is not taken from another order.
/// </param>
public sealed record EvidenceHoldOnItem(
    EvidenceHoldReason Reason, bool IsDerived, Guid? CourtOrderId, bool LeftToOtherOrders = false, bool OrderDirectsNothing = false);

/// <summary>
/// What a disposition is checked against for one item: its state, what holds it, how long it is kept and what the agency asks. Read
/// again at request, at approval and when it is carried out, so an approval never outlives a new hold (D14).
/// </summary>
/// <param name="HasPendingAct">An act on it waits for a second person: a missing report, a reclassification, a witness.</param>
/// <param name="EverHeldAsEvidence">Held as <see cref="EvidenceCustodyReason.Evidence"/> now or at any time (the owner, 9 December 2026).</param>
/// <param name="Floors">The law's floors that apply to the agency, of any class.</param>
/// <param name="AgencySignOffs">What the agency asks for every item that is or was evidence (<see cref="EvidenceDispositionSignOffs"/>).</param>
/// <param name="CustodyReason">What it is held for now.</param>
/// <param name="SeizureBasis">Why a firearm or weapon was seized, where the agency's state asks it.</param>
/// <param name="RecordedStolen">A report of the agency records the property as stolen, or as recovered.</param>
/// <param name="IsFromPawnshop">Whether it came from a pawnshop, where the agency's state asks it of a stolen item; null where nobody said.</param>
/// <param name="Laws">The laws on disposal that apply to the agency: none in a state whose law is not on file.</param>
public sealed record EvidenceDispositionFacts(
    EvidenceStatus Status,
    string? HolderPartyCode,
    bool HasPendingAct,
    string RetentionClass,
    bool EverHeldAsEvidence,
    IReadOnlyList<EvidenceHoldOnItem> Holds,
    EvidenceRetentionStanding Retention,
    DateOnly TakenInOn,
    IReadOnlyList<EvidenceRetentionFloor> Floors,
    IReadOnlyList<EvidenceSignOffKind> AgencySignOffs,
    DateOnly Today,
    EvidenceCustodyReason CustodyReason,
    EvidenceSeizureBasis? SeizureBasis,
    bool RecordedStolen,
    bool? IsFromPawnshop,
    IReadOnlyList<EvidenceAppliedLaw> Laws);

/// <summary>What stands in a disposition's way for one item, and the sign-offs it needs before it may be approved.</summary>
public sealed record EvidenceDispositionVerdict(
    IReadOnlyList<EvidenceDispositionProblem> Problems, IReadOnlySet<EvidenceSignOffKind> SignOffs)
{
    /// <summary>
    /// The first day the state's law lets the item go, or null where it counts none. Asked of the day it goes, not of the request or its approval.
    /// </summary>
    public DateOnly? NotBefore { get; init; }

    /// <summary>What the prosecutor's document must say, or null where their sign-off is enough.</summary>
    public string? ProsecutorAttests { get; init; }

    /// <summary>What the custodian says is so when they carry it out.</summary>
    public IReadOnlySet<EvidenceAttestation> Attestations { get; init; } = new HashSet<EvidenceAttestation>();
}

/// <summary>
/// Whether one item may be disposed of in one way (roadmap 1.11, D11, D12, D14, D16 to D18), but for who decides it, which is
/// <see cref="EvidenceSeparation"/>'s. Pure, so every rule is tested without a database; the handler reads the facts.
/// </summary>
public static class EvidenceDispositionRules
{
    /// <summary>
    /// The kinds the agency's retention rules gate: a return, a transfer, an item a party kept and a write-off are gated by holds,
    /// floors and sign-offs alone (the specification's "Holds and retention").
    /// </summary>
    public static bool WaitsForRetention(EvidenceDispositionKind kind) => kind is EvidenceDispositionKind.Destroy
        or EvidenceDispositionKind.Sale or EvidenceDispositionKind.DeliverForDisposition or EvidenceDispositionKind.ConvertToAgencyUse;

    /// <summary>A disposition an order of the register can be the basis of: it lets the item go, and the order decides how (D28).</summary>
    public static bool TakesAnOrder(EvidenceDispositionKind kind) => kind is not (EvidenceDispositionKind.Retain
        or EvidenceDispositionKind.KeptByParty or EvidenceDispositionKind.WriteOff);

    /// <summary>What the prosecutor's document must say of drugs that go back to someone, in every state (the specification's "Disposition").</summary>
    public const string MayPossessDrugs = "whoever the drugs go back to may lawfully possess them";

    public static EvidenceDispositionVerdict Check(EvidenceDispositionKind kind, EvidenceDispositionTerms terms, EvidenceDispositionFacts item)
    {
        var problems = new List<EvidenceDispositionProblem>();
        var signOffs = new HashSet<EvidenceSignOffKind>();
        void Refuse(string code, string message) => problems.Add(new EvidenceDispositionProblem(code, message));

        // Keeping an item lets nothing go, so nobody signs it off; the second person who approves it is asked as for any kind (owner, Q1).
        if (kind != EvidenceDispositionKind.Retain && item.EverHeldAsEvidence)
            signOffs.UnionWith(item.AgencySignOffs);

        if (StateProblem(kind, terms, item) is { } state)
            Refuse(EvidenceDispositionCodes.State, state);

        if (kind == EvidenceDispositionKind.Sale && item.RetentionClass is EvidenceRetentionClasses.Contraband or EvidenceRetentionClasses.Drugs)
            Refuse(EvidenceDispositionCodes.UnlawfulReturn, "Contraband and drugs are never sold.");
        if (kind == EvidenceDispositionKind.ReturnToOwner && item.RetentionClass == EvidenceRetentionClasses.Contraband)
            Refuse(EvidenceDispositionCodes.UnlawfulReturn, "Contraband is never returned.");

        // An order is a basis only for an item it holds: one about something else would lift this item's hold, or a legal floor.
        var byOrder = terms.CourtOrderId is { } orderId && item.Holds.Any(h => h.IsDerived && h.CourtOrderId == orderId);
        if (terms.CourtOrderId is not null && !byOrder)
            Refuse(EvidenceDispositionCodes.Order, "The court order named does not cover this item.");
        // It says itself to destroy or return the item: the law's floor does not make it wait (the owner, 6 December 2026), so the agency's own days
        // do not either.
        var orderDirects = byOrder && terms.OrderDirectsDisposition && kind is EvidenceDispositionKind.Destroy or EvidenceDispositionKind.ReturnToOwner;

        // Another order gives way to one that says what becomes of the item, which one that was answered as directing nothing does not.
        var directsBesideOthers = byOrder && terms.OrderDirectsDisposition
            && !item.Holds.Any(h => h.CourtOrderId == terms.CourtOrderId && h.OrderDirectsNothing);

        var toCourtOrLaboratory = kind == EvidenceDispositionKind.TransferPermanently && EvidenceParties.IsCourtOrLaboratory(terms.PartyCode);
        var held = false;
        foreach (var hold in item.Holds)
        {
            switch (EvidenceHoldRules.Effect(hold.Reason, hold.IsDerived, kind))
            {
                case EvidenceHoldEffect.Allowed:
                    break;
                // Its own hold, and that of another order that leaves the item, where the order that is the basis itself says what becomes of it.
                case EvidenceHoldEffect.OnThatOrderOnly:
                    held |= !(byOrder && (hold.CourtOrderId == terms.CourtOrderId || (directsBesideOthers && hold.LeftToOtherOrders)));
                    break;
                case EvidenceHoldEffect.WithProsecutorSignOff:
                    signOffs.Add(EvidenceSignOffKind.Prosecutor);
                    break;
                case EvidenceHoldEffect.ToCourtOrLaboratoryOrWithSignOff:
                    if (!toCourtOrLaboratory)
                        signOffs.Add(EvidenceSignOffKind.Prosecutor);
                    break;
                default:
                    held = true;
                    break;
            }
        }
        if (held)
            Refuse(EvidenceDispositionCodes.OnHold, "The item is on hold.");

        if (WaitsForRetention(kind))
        {
            if (!orderDirects && (item.Retention.StillCounting || item.Retention.FreeOn > item.Today))
                Refuse(EvidenceDispositionCodes.NotEligible, "The item has not been kept as long as the agency's rules ask.");
            // No day can free it, so the people who know the case do, whatever the agency asks otherwise (D12; rulings, 22 December 2026).
            if (item.Retention.OnSignOff)
                signOffs.Add(EvidenceSignOffKind.Prosecutor);
            if (item.Retention.CloseTimeUnknown)
                signOffs.UnionWith([EvidenceSignOffKind.CaseOfficer, EvidenceSignOffKind.Prosecutor]);
        }

        var floorAsks = WaitsForRetention(kind) || kind == EvidenceDispositionKind.ReturnToOwner
            || (kind == EvidenceDispositionKind.TransferPermanently && !toCourtOrLaboratory);
        // A floor no passing of time ends is answered by the law's own grounds, which the law's check asks for, as it does for the order without
        // which none of this goes back.
        var groundAnswers = item.Laws.Count > 0;
        if (floorAsks && !orderDirects && item.Floors.Any(f => f.RetentionClass == item.RetentionClass
                && !(f.YearsFromIntake is null && groundAnswers) && !(f.HasRunOn(item.TakenInOn) <= item.Today)))
            Refuse(EvidenceDispositionCodes.NotEligible, "The law has this kind of evidence kept longer.");

        // Asked for with a later day, and decided on or after it: the item would be due again the moment it is kept.
        if (kind == EvidenceDispositionKind.Retain && terms.ReviewOn <= item.Today)
            Refuse(EvidenceDispositionCodes.ReviewDay, "The day to look at the item again has come. Give a later one.");

        var laws = item.Laws.Select(law => EvidenceLawCheck.Run(law, kind, terms, item, byOrder, orderDirects)).ToList();
        // The law of the state it is in, and of one it left lately, may say the same in the same words.
        problems.AddRange(laws.SelectMany(l => l.Problems).Except(problems));
        var attests = laws.Select(l => l.ProsecutorAttests).FirstOrDefault(a => a is not null)
            ?? (kind == EvidenceDispositionKind.ReturnToOwner && item.RetentionClass == EvidenceRetentionClasses.Drugs ? MayPossessDrugs : null);
        if (attests is not null)
            signOffs.Add(EvidenceSignOffKind.Prosecutor);

        var attestations = laws.SelectMany(l => l.Attestations).ToHashSet();
        // What the custodian checks of a return in any state (D17).
        if (kind == EvidenceDispositionKind.ReturnToOwner)
        {
            attestations.Add(EvidenceAttestation.StolenCheckMade);
            if (item.RetentionClass is EvidenceRetentionClasses.Firearm or EvidenceRetentionClasses.Weapon)
                attestations.Add(EvidenceAttestation.RecipientMayPossessWeapon);
        }

        return new EvidenceDispositionVerdict(problems, signOffs)
        {
            NotBefore = laws.Max(l => l.NotBefore),
            ProsecutorAttests = attests,
            Attestations = attestations,
        };
    }

    /// <summary>What is wrong with where the item is, or null: a disposition ends the custody of an item the agency can account for.</summary>
    private static string? StateProblem(EvidenceDispositionKind kind, EvidenceDispositionTerms terms, EvidenceDispositionFacts item)
    {
        if (item.Status == EvidenceStatus.Disposed)
            return "The item's custody has already ended.";
        var withTheParty = item.Status == EvidenceStatus.CheckedOut && item.HolderPartyCode is { } party && party == terms.PartyCode;
        var problem = kind switch
        {
            EvidenceDispositionKind.WriteOff => item.Status == EvidenceStatus.Missing ? null
                : "Only an item confirmed missing is written off.",
            EvidenceDispositionKind.KeptByParty => withTheParty ? null
                : "The item is not out with the party named.",
            EvidenceDispositionKind.TransferPermanently => withTheParty || item.Status == EvidenceStatus.InStorage ? null
                : "The item must be in storage, or out with the party it goes to.",
            _ => item.Status == EvidenceStatus.InStorage ? null : "The item must be in storage.",
        };
        return problem ?? (item.HasPendingAct ? "An act on the item waits for a second person. Settle it first." : null);
    }
}

/// <summary>What the starter values of the agency's <c>EvidenceExternalParty</c> picklist mean to the rules.</summary>
public static class EvidenceParties
{
    public const string CrimeLaboratory = "CrimeLaboratory";
    public const string StateCrimeLaboratory = "StateCrimeLaboratory";
    public const string Court = "Court";
    public const string ProsecutorsOffice = "ProsecutorsOffice";
    public const string OtherAgency = "OtherAgency";

    /// <summary>Whom the city or the county has dispose of unclaimed property.</summary>
    public const string DispositionOfficer = "DispositionOfficer";

    /// <summary>
    /// A court or a crime laboratory, the state's included, which a held item may go to for good. A party the agency added itself is not
    /// one: nobody said what it is, so the transfer needs the prosecutor's sign-off.
    /// </summary>
    public static bool IsCourtOrLaboratory(string? partyCode) => partyCode is CrimeLaboratory or StateCrimeLaboratory or Court;

    /// <summary>One that takes an item for a case, not for itself: a court, a laboratory, the prosecutor or another agency.</summary>
    public static bool IsPublicOffice(string? partyCode) => IsCourtOrLaboratory(partyCode) || partyCode is ProsecutorsOffice or OtherAgency;
}

/// <summary>
/// Values for <see cref="ConfigurationKeys.EvidenceDispositionSignOffs"/> (roadmap 1.11, D14): who signs off every item that is or was
/// evidence. The rules ask for the prosecutor in some cases whatever this says (<see cref="EvidenceDispositionRules"/>).
/// </summary>
public static class EvidenceDispositionSignOffs
{
    public const string None = EvidenceRetentionClasses.None;

    /// <summary>Both (the owner, 6 December 2026).</summary>
    public static readonly IReadOnlyList<EvidenceSignOffKind> Default = [EvidenceSignOffKind.CaseOfficer, EvidenceSignOffKind.Prosecutor];

    public static string DefaultValue => Write(Default);

    public static string Write(IReadOnlyCollection<EvidenceSignOffKind> kinds) =>
        kinds.Count == 0 ? None : string.Join(",", Default.Where(kinds.Contains));

    /// <summary>Parses a comma-separated list, in any order and letter case, or <c>None</c> alone.</summary>
    public static bool TryParse(string? value, out IReadOnlyList<EvidenceSignOffKind> kinds, out string? error)
    {
        kinds = Default;
        error = null;
        var parts = (value ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts is [var only] && string.Equals(only, None, StringComparison.OrdinalIgnoreCase))
        {
            kinds = [];
            return true;
        }
        var named = parts.Select(p => Default.Where(k => string.Equals(k.ToString(), p, StringComparison.OrdinalIgnoreCase)).Cast<EvidenceSignOffKind?>().FirstOrDefault()).ToList();
        if (named.Count == 0 || named.Contains(null))
        {
            error = $"give {EvidenceSignOffKind.CaseOfficer}, {EvidenceSignOffKind.Prosecutor}, both separated by a comma, or {None}.";
            return false;
        }
        kinds = Default.Where(k => named.Contains(k)).ToList();
        return true;
    }

    /// <summary>The agency's sign-offs, or <see cref="Default"/> when the value is unset or cannot be read.</summary>
    public static IReadOnlyList<EvidenceSignOffKind> FromSetting(string? value) =>
        value is not null && TryParse(value, out var kinds, out _) ? kinds : Default;

    /// <summary>Those asked for while a change from one list to another waits (D27): one added at once, one dropped in 30 days.</summary>
    public static IReadOnlyList<EvidenceSignOffKind> WhileLooseningWaits(IReadOnlyList<EvidenceSignOffKind> from, IReadOnlyList<EvidenceSignOffKind> to) =>
        Default.Where(k => from.Contains(k) || to.Contains(k)).ToList();
}

/// <summary>Values for <see cref="ConfigurationKeys.EvidenceDestructionWitness"/> (roadmap 1.11, D15).</summary>
public static class EvidenceDestructionWitness
{
    /// <summary>A second person watches each destruction and confirms it in their own session. The default (the owner, 6 December 2026).</summary>
    public const string Required = "Required";

    public const string NotRequired = "NotRequired";

    public const string Default = Required;

    public static readonly IReadOnlyList<string> All = [Required, NotRequired];

    /// <summary>Unset or unknown is the default.</summary>
    public static bool IsRequired(string? value) => !string.Equals(value?.Trim(), NotRequired, StringComparison.Ordinal);
}
