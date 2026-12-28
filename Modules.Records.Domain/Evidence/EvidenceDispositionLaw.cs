using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Domain.Evidence;

/// <summary>
/// What a state's law asks of a disposition beside its floors (roadmap 1.11, D18), each rule with the law it is from. Declared by
/// <see cref="StateProfile.EvidenceDispositionLaw"/>; none for a state whose law is not on file. The numbers are the law's: no setting
/// changes them, and the agency's own retention rules stand beside them.
/// </summary>
public sealed record EvidenceDispositionLaw
{
    /// <summary>Contraband goes only as a court orders.</summary>
    public required string ContrabandAuthority { get; init; }

    /// <summary>Controlled substances go only as a court orders.</summary>
    public required string DrugAuthority { get; init; }

    /// <summary>A weapon seized in connection with an offense goes only as a magistrate or court orders, and only a licensed dealer buys it.</summary>
    public required string OffenseWeaponAuthority { get; init; }

    /// <summary>A firearm seized in an emergency detention is returned, or sold by a licensed dealer once nobody asked for it in time.</summary>
    public required string DetentionFirearmAuthority { get; init; }

    /// <summary>The firearm goes back on a written request.</summary>
    public required string DetentionFirearmReturnAuthority { get; init; }

    /// <summary>Stolen property goes back as a court orders where its ownership is contested, or where it came from a pawnshop.</summary>
    public required string StolenPropertyAuthority { get; init; }

    /// <summary>The first day it may be sold, counted in days from the written notice of how it is returned.</summary>
    public required int DetentionFirearmSaleDays { get; init; }

    public required EvidenceUnclaimedPropertyLaw Unclaimed { get; init; }

    public required EvidenceBiologicalLaw Biological { get; init; }

    /// <summary>
    /// Texas. Read on the official text on 2026-12-06 and checked again on 2026-12-22 against published copies and the 2025 session's bills
    /// (the law table in <c>Documents/specs/1.11-evidence-custody.md</c> has each source).
    /// </summary>
    public static EvidenceDispositionLaw Texas { get; } = new()
    {
        ContrabandAuthority = "Code of Criminal Procedure art. 18.18",
        DrugAuthority = "Health and Safety Code sec. 481.159",
        OffenseWeaponAuthority = "Code of Criminal Procedure art. 18.19",
        DetentionFirearmAuthority = "Code of Criminal Procedure art. 18.191(h)",
        DetentionFirearmReturnAuthority = "Code of Criminal Procedure art. 18.191",
        StolenPropertyAuthority = "Code of Criminal Procedure art. 47.01",
        DetentionFirearmSaleDays = 121,
        Unclaimed = new EvidenceUnclaimedPropertyLaw(
            "Code of Criminal Procedure art. 18.17", DaysUnclaimed: 31, DaysToClaim: 90, DaysToClaimAfterRelease: 31, SaleNoticeDays: 14, NoticeValue: 500m,
            // HB 1261 (89th Leg.): for property seized on or after this day.
            WebsiteNoticeSince: new DateOnly(2025, 9, 1)),
        Biological = new EvidenceBiologicalLaw(
            "Code of Criminal Procedure art. 38.43", YearsUnsolved: 40, DaysToObject: 91,
            "Code of Criminal Procedure art. 38.50", SpecimenYearsUncharged: 2),
    };
}

/// <summary>The law on property nobody claims, once it is no evidence of a pending case (in Texas, Code of Criminal Procedure art. 18.17).</summary>
/// <param name="DaysUnclaimed">The first day it goes anywhere, counted from the one it was taken in: Texas has it unclaimed for 30 whole days before.</param>
/// <param name="DaysToClaim">The first day after the owner's notice that the property may go.</param>
/// <param name="DaysToClaimAfterRelease">The same after a notice given on the owner's release.</param>
/// <param name="SaleNoticeDays">How long before a sale its notice is published.</param>
/// <param name="NoticeValue">From this value in dollars a sale needs its notice, and an unknown owner a published one.</param>
/// <param name="WebsiteNoticeSince">
/// Property seized since this day may have its notices on the agency's websites, and its owner claims it before the last day rather than on it.
/// Asked of the day it was taken in, the only one an item records.
/// </param>
public sealed record EvidenceUnclaimedPropertyLaw(
    string Authority, int DaysUnclaimed, int DaysToClaim, int DaysToClaimAfterRelease, int SaleNoticeDays, decimal NoticeValue, DateOnly WebsiteNoticeSince);

/// <summary>The law on biological evidence, and on the blood and urine of intoxication cases, which has its own (in Texas, arts. 38.43 and 38.50).</summary>
/// <param name="YearsUnsolved">How long it is kept where nobody was caught, from the day it was taken in, beside the limitation period.</param>
/// <param name="DaysToObject">The first day it may go, counted from the later of the defendant's and the attorney's notices.</param>
/// <param name="SpecimenYearsUncharged">How long a specimen is kept with no charge, beside the limitation period.</param>
public sealed record EvidenceBiologicalLaw(string Authority, int YearsUnsolved, int DaysToObject, string SpecimenAuthority, int SpecimenYearsUncharged);

/// <summary>A state's law as it binds an agency: its own state's is cited to it, and that of a state it left lately is not (D18, D27).</summary>
public sealed record EvidenceAppliedLaw(EvidenceDispositionLaw Law, bool IsCited);

/// <summary>
/// What a state's law says of one item's going in one way (roadmap 1.11, D18), beside what <see cref="EvidenceDispositionRules.Check"/> finds
/// in any state. Pure: every date is one the request records or the item's own.
/// </summary>
/// <remarks>
/// <para>
/// A day the law counts from a notice does not refuse the request or its approval, which take time of their own: it is the first day the item
/// may go (<see cref="EvidenceDispositionVerdict.NotBefore"/>), asked of the day it goes. How long evidence is kept does refuse them, as the
/// floors do.
/// </para>
/// <para>
/// A return to the owner (<see cref="Return"/>) has rules of its own: whose the item is, not how long it was kept, and no notice to an owner.
/// </para>
/// </remarks>
internal sealed class EvidenceLawCheck
{
    private readonly EvidenceAppliedLaw _applied;
    private readonly EvidenceDispositionKind _kind;
    private readonly EvidenceDispositionTerms _terms;
    private readonly EvidenceStateTerms _given;
    private readonly EvidenceDispositionFacts _item;
    private readonly List<EvidenceDispositionProblem> _problems = [];
    private readonly HashSet<EvidenceAttestation> _attestations = [];

    private EvidenceLawCheck(EvidenceAppliedLaw applied, EvidenceDispositionKind kind, EvidenceDispositionTerms terms, EvidenceDispositionFacts item)
        => (_applied, _kind, _terms, _given, _item) = (applied, kind, terms, terms.State ?? new EvidenceStateTerms(), item);

    public IReadOnlyList<EvidenceDispositionProblem> Problems => _problems;
    public DateOnly? NotBefore { get; private set; }
    public string? ProsecutorAttests { get; private set; }
    public IReadOnlySet<EvidenceAttestation> Attestations => _attestations;

    private EvidenceDispositionLaw Law => _applied.Law;

    /// <param name="byOrder">The request rests on an order of the register that covers the item.</param>
    /// <param name="orderDirects">That order says itself to destroy it, which nothing here then stops.</param>
    public static EvidenceLawCheck Run(EvidenceAppliedLaw applied, EvidenceDispositionKind kind, EvidenceDispositionTerms terms,
        EvidenceDispositionFacts item, bool byOrder, bool orderDirects)
    {
        var check = new EvidenceLawCheck(applied, kind, terms, item);
        // Kept, missing, or gone to a court or a laboratory, where the law has evidence go: nothing here is asked.
        var asks = kind is EvidenceDispositionKind.Destroy or EvidenceDispositionKind.Sale or EvidenceDispositionKind.DeliverForDisposition
                or EvidenceDispositionKind.ConvertToAgencyUse
            || (kind == EvidenceDispositionKind.TransferPermanently && !EvidenceParties.IsCourtOrLaboratory(terms.PartyCode));
        if (asks)
            // An order of the register may be about the records alone, an expunction's say: it counts once the request says that it directs this.
            check.Judge(orderDirects, Ordered());
        else if (kind == EvidenceDispositionKind.ReturnToOwner)
            check.Return(orderDirects, Ordered());
        return check;

        bool Ordered() => terms.NamesAnOrder || (byOrder && terms.OrderDirectsDisposition);
    }

    /// <param name="ordered">A court ordered it: by the register's order, or one the request names.</param>
    private void Judge(bool orderDirects, bool ordered)
    {
        // An order the request only names does not lift what the law has evidence kept for: that is the register's, as for a floor.
        if (_item.RetentionClass is EvidenceRetentionClasses.Biological or EvidenceRetentionClasses.SexualAssaultKit && !orderDirects)
            KeptEvidence();

        switch (_item.RetentionClass)
        {
            case EvidenceRetentionClasses.Contraband:
                RequireOrder(ordered, "Contraband goes", Law.ContrabandAuthority);
                return;
            case EvidenceRetentionClasses.Drugs:
                RequireOrder(ordered, "Drugs go", Law.DrugAuthority);
                return;
            case EvidenceRetentionClasses.Firearm or EvidenceRetentionClasses.Weapon when _item.SeizureBasis is null && !orderDirects:
                RefuseUnrecorded("Why the weapon was seized");
                return;
            case EvidenceRetentionClasses.Firearm or EvidenceRetentionClasses.Weapon when _item.SeizureBasis == EvidenceSeizureBasis.WeaponOffense:
                RequireOrder(ordered, "A weapon seized with an offense goes", Law.OffenseWeaponAuthority);
                if (_kind == EvidenceDispositionKind.Sale)
                    _attestations.Add(EvidenceAttestation.SoldToLicensedDealer);
                return;
            // That law is about firearms: another weapon taken then is property like any other.
            case EvidenceRetentionClasses.Firearm when _item.SeizureBasis == EvidenceSeizureBasis.EmergencyDetention:
                DetentionFirearm(orderDirects, ordered);
                return;
        }
        // An order says itself what becomes of the property. A notice the request records all the same is kept to.
        if (!ordered || _given.OwnerNotice is not null)
            UnclaimedProperty(ordered);
    }

    /// <summary>
    /// A return to the owner. It is not a destruction, so neither the years nor the grounds of <see cref="KeptEvidence"/> free anything here:
    /// what the law has kept goes back only where an order of the register says so itself (the owner, 22 December 2026).
    /// </summary>
    private void Return(bool orderDirects, bool ordered)
    {
        // Contraband is refused in every state. Drugs go back on the prosecutor's document, which says that the person may lawfully possess them,
        // not whose they are: stolen medication is stolen property below.
        if (_item.RetentionClass == EvidenceRetentionClasses.Contraband)
            return;
        if (_item.RetentionClass is EvidenceRetentionClasses.Biological or EvidenceRetentionClasses.SexualAssaultKit)
        {
            if (!orderDirects)
                Refuse("Biological evidence goes back to its owner only where an order in the court order register directs its return.");
            return;
        }

        var stolen = _item.RecordedStolen || _item.IsFromPawnshop == true;
        if (_item.RetentionClass is EvidenceRetentionClasses.Firearm or EvidenceRetentionClasses.Weapon && !ordered)
        {
            if (_item.SeizureBasis is null)
                RefuseUnrecorded("Why the weapon was seized");
            // That article leaves a weapon alleged to be stolen to the law on stolen property, below.
            else if (_item.SeizureBasis == EvidenceSeizureBasis.WeaponOffense && !stolen)
                RequireOrder(ordered, "A weapon seized with an offense goes back", Law.OffenseWeaponAuthority);
            else if (_item.SeizureBasis == EvidenceSeizureBasis.EmergencyDetention && _item.RetentionClass == EvidenceRetentionClasses.Firearm
                     && _given.ReturnRequestedOn is null)
                Refuse("A firearm taken in an emergency detention goes back on a written request: give the day of it", Law.DetentionFirearmReturnAuthority);
        }

        if (ordered)
            return;
        if (stolen)
        {
            if (_item.IsFromPawnshop is null)
                RefuseUnrecorded("Whether the stolen item came from a pawnshop");
            else if (_item.IsFromPawnshop.Value)
                RequireOrder(ordered, "A stolen item that came from a pawnshop goes back", Law.StolenPropertyAuthority);
            else if (_given.OwnershipContested is null)
                Refuse("Say whether anyone contests who owns the stolen item", Law.StolenPropertyAuthority);
            else if (_given.OwnershipContested.Value)
                RequireOrder(ordered, "A stolen item whose ownership is contested goes back", Law.StolenPropertyAuthority);
        }
        else if (_given.OwnershipContested == true)
        {
            // No article of its own: whose it is, is not the agency's to decide.
            Refuse("Property whose ownership is contested goes back only on a court's order: name the court and the order's number.");
        }
    }

    private void DetentionFirearm(bool orderDirects, bool ordered)
    {
        switch (_kind)
        {
            case EvidenceDispositionKind.Destroy or EvidenceDispositionKind.ConvertToAgencyUse:
                if (!orderDirects)
                    Refuse("A firearm taken in an emergency detention is not destroyed or kept by the agency: it is returned, or sold by a licensed dealer", Law.DetentionFirearmAuthority);
                return;
            case EvidenceDispositionKind.Sale:
                _attestations.UnionWith([EvidenceAttestation.SoldByLicensedDealer, EvidenceAttestation.NotClaimed]);
                if (_given.ReturnNoticeOn is not { } notice)
                    Refuse("Give the day of the agency's written notice of how the firearm is returned", Law.DetentionFirearmAuthority);
                else if (IsSinceIntake(notice))
                    Wait(notice.AddDays(Law.DetentionFirearmSaleDays));
                return;
            default:
                RequireOrder(ordered, "A firearm taken in an emergency detention goes to someone else", Law.DetentionFirearmAuthority);
                return;
        }
    }

    private void UnclaimedProperty(bool ordered)
    {
        var law = Law.Unclaimed;
        // Found, kept safe for someone, or a weapon seized for no offense. What its owner gave up to be destroyed is not unclaimed.
        var heldForItsOwner = _item.CustodyReason is EvidenceCustodyReason.FoundProperty or EvidenceCustodyReason.Safekeeping
            || (_item.SeizureBasis is not null && _item.CustodyReason != EvidenceCustodyReason.ForDestruction);
        switch (_kind)
        {
            // Another agency or the prosecutor takes it for a case of theirs. Anyone else would have someone's property with no notice to them.
            case EvidenceDispositionKind.TransferPermanently:
                if (!EvidenceParties.IsPublicOffice(_terms.PartyCode))
                    Refuse("Property goes to someone who is no court, laboratory, prosecutor or agency only as unclaimed: ask for a delivery for disposition, or a sale", law.Authority);
                return;
            // That officer gives the owner their notice, but for one given at a release, whose days run here. Nobody else would.
            case EvidenceDispositionKind.DeliverForDisposition:
                if (!ordered && _terms.PartyCode != EvidenceParties.DispositionOfficer)
                    Refuse("Unclaimed property is delivered to the city's or county's disposition officer, who tells its owner", law.Authority);
                if (_given.OwnerNotice is not null)
                    OwnerNotice();
                break;
            // Destroying what was evidence rests on its sign-offs; selling or keeping it takes someone's property for the agency.
            case EvidenceDispositionKind.Destroy when !heldForItsOwner && _given.OwnerNotice is null:
                return;
            default:
                OwnerNotice();
                break;
        }
        Wait(_item.TakenInOn.AddDays(law.DaysUnclaimed));
        if (_kind == EvidenceDispositionKind.Sale)
            Sale();
    }

    private void OwnerNotice()
    {
        var law = Law.Unclaimed;
        switch (_given.OwnerNotice)
        {
            case null:
                Refuse("Property nobody claimed goes only after a notice to its owner: say how and when it was given", law.Authority);
                return;
            case EvidenceOwnerNotice.OwnerUnknownLowValue:
                if (_given.FairMarketValue is not { } value || value >= law.NoticeValue)
                    Refuse($"Property worth ${law.NoticeValue:0} or more needs a published notice, though its owner is unknown", law.Authority);
                return;
            case EvidenceOwnerNotice.AtRelease when _item.RetentionClass == EvidenceRetentionClasses.Currency:
                Refuse("A notice given at a release does not count for money", law.Authority);
                return;
            case EvidenceOwnerNotice.AtRelease when _item.CustodyReason == EvidenceCustodyReason.FoundProperty:
                Refuse("A notice given at a release is for what was taken from its owner at their arrest, not for found property", law.Authority);
                return;
            case EvidenceOwnerNotice.AgencyWebsites when _item.TakenInOn < law.WebsiteNoticeSince:
                Refuse("Property taken in before the law allowed a notice on the agency's websites has it mailed or published", law.Authority);
                return;
        }
        if (_given.OwnerNoticeOn is not { } told)
            return;
        _attestations.Add(EvidenceAttestation.NotClaimed);
        // A person can be released before the property room has the item, but a letter or a notice is about property the agency holds.
        if (_given.OwnerNotice == EvidenceOwnerNotice.AtRelease)
            Wait(told.AddDays(law.DaysToClaimAfterRelease));
        else if (IsSinceIntake(told))
            // For older property the owner may still claim it on the last day.
            Wait(told.AddDays(law.DaysToClaim + (_item.TakenInOn < law.WebsiteNoticeSince ? 1 : 0)));
    }

    private void Sale()
    {
        var law = Law.Unclaimed;
        if (_given.FairMarketValue is not { } value)
        {
            Refuse("Say what the property is worth", law.Authority);
            return;
        }
        // Whoever was told at their release is told of no sale.
        if (value < law.NoticeValue || _given.OwnerNotice == EvidenceOwnerNotice.AtRelease)
            return;
        if (_given.SaleNoticeOn is not { } published)
            Refuse($"A notice of the sale of property worth ${law.NoticeValue:0} or more is published {law.SaleNoticeDays} days before it: give the day", law.Authority);
        else if (IsSinceIntake(published))
            Wait(published.AddDays(law.SaleNoticeDays));
    }

    /// <summary>Biological evidence, which the law has kept until one of its grounds is met; the prosecutor's document says that it is.</summary>
    private void KeptEvidence()
    {
        var law = Law.Biological;
        var kit = _item.RetentionClass == EvidenceRetentionClasses.SexualAssaultKit;
        if (_given.Ground is not { } ground)
        {
            Refuse("Say on which ground of the law this evidence may go", kit ? law.Authority : $"{law.Authority}; for the blood or urine of an intoxication case, {law.SpecimenAuthority}");
            return;
        }
        var ofSpecimen = ground is EvidenceReleaseGround.SpecimenNoCharge or EvidenceReleaseGround.SpecimenSentenceServed or EvidenceReleaseGround.SpecimenAcquitted;
        var authority = ofSpecimen ? law.SpecimenAuthority : law.Authority;
        // A kit is kept for its years and the limitation period, whatever became of the case.
        if (kit && ground != EvidenceReleaseGround.LimitationExpired)
        {
            Refuse("A sexual assault kit goes only once the limitation period for the offense has run: choose that ground", law.Authority);
            return;
        }

        // Whoever was convicted is told first. Where nobody was, there is nobody to tell, and the document says so.
        var told = _given.DefendantNoticeProvedOn is not null;
        const string limitation = "the limitation period for the offense has run";
        const string specimen = "the item is the blood or urine of an intoxication case";
        // What ends the time it is kept is a release on parole or mandatory supervision too, not only a sentence served to its end.
        const string served = "everyone convicted, supervised or committed for the offense has died, completed it, or been released on parole, mandatory supervision or juvenile probation";
        ProsecutorAttests = ground switch
        {
            EvidenceReleaseGround.LimitationExpired when kit => told ? limitation : $"nobody was convicted of the offense, and {limitation}",
            EvidenceReleaseGround.LimitationExpired => told ? $"someone was never caught for the offense, and {limitation}"
                : $"someone was never caught for the offense, nobody was convicted of it, and {limitation}",
            EvidenceReleaseGround.SentenceServed => $"{served}, and nobody is still sought for it",
            EvidenceReleaseGround.SpecimenNoCharge => $"{specimen}, no charge was filed or it was dismissed without prejudice, and {limitation}",
            EvidenceReleaseGround.SpecimenSentenceServed => $"{specimen}, the sentence or supervision is over, and the office approves its destruction",
            // Blood of an intoxication case that is no felony is kept too, by the other article.
            EvidenceReleaseGround.NotKept => "the law does not have the item kept: it is no blood or urine of an intoxication case, and either it is evidence of no felony "
                + "or the case ended in an acquittal or a dismissal and nobody is still sought for the offense",
            _ => $"{specimen}, the case ended in an acquittal or a dismissal with prejudice, and the office approves its destruction",
        } + Cited(authority);

        var years = ground switch
        {
            EvidenceReleaseGround.LimitationExpired => law.YearsUnsolved,
            EvidenceReleaseGround.SpecimenNoCharge => law.SpecimenYearsUncharged,
            _ => 0,
        };
        // Whole years, as a floor counts them.
        if (years > 0 && _item.TakenInOn.AddYears(years).AddDays(1) > _item.Today)
            _problems.Add(new EvidenceDispositionProblem(EvidenceDispositionCodes.NotEligible,
                $"On that ground the law has the evidence kept for {years} years{Cited(authority)}."));

        if (!told)
            return;
        _attestations.Add(EvidenceAttestation.NoObjectionReceived);
        if (_given is { DefendantNoticeProvedOn: { } proved, AttorneyNoticeMailedOn: { } mailed, CourtNoticeMailedOn: { } sent }
                && IsSinceIntake(new[] { proved, mailed, sent }.Min()))
            Wait((proved > mailed ? proved : mailed).AddDays(law.DaysToObject));
    }

    private void RequireOrder(bool ordered, string what, string authority)
    {
        if (!ordered)
            Refuse($"{what} only on a court's order: name the court and the order's number", authority);
    }

    /// <summary>An agency that left the state can no longer record it, and its law ends soon.</summary>
    private void RefuseUnrecorded(string what) => Refuse(_applied.IsCited
        ? $"{what} is not recorded, and the law depends on it. Reclassify the item first, to record it."
        : $"{what} is not recorded, and the law of the state the agency left depends on it. That law applies for 30 days after the change.");

    private bool IsSinceIntake(DateOnly notice)
    {
        if (notice >= _item.TakenInOn)
            return true;
        Refuse("The notice is dated before the item was taken in. Check the day.");
        return false;
    }

    private void Wait(DateOnly until) => NotBefore = NotBefore > until ? NotBefore : until;

    private void Refuse(string message) => _problems.Add(new EvidenceDispositionProblem(EvidenceDispositionCodes.State, message));

    private void Refuse(string message, string authority) => Refuse($"{message}{Cited(authority)}.");

    private string Cited(string authority) => _applied.IsCited ? $" ({authority})" : string.Empty;
}
