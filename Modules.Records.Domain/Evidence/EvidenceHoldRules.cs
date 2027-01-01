namespace Modules.Records.Domain.Evidence;

/// <summary>
/// Why evidence may not leave the agency yet (roadmap 1.11, D11). The first four are placed and lifted by a person, on an item or on
/// a report; the others are read from the records themselves and never stored. <see cref="CourtOrder"/> is both: a preservation order
/// someone recorded, or an order of the register (roadmap 3.3) that removes or obliterates a report the item is on.
/// </summary>
public enum EvidenceHoldReason
{
    /// <summary>A court ordered it kept (placed, with the court and the order's number), or an order in the register is not carried out yet.</summary>
    CourtOrder = 0,

    /// <summary>Litigation, a records request, an internal investigation.</summary>
    LegalHold = 1,

    /// <summary>The prosecutor asked for it to be kept.</summary>
    Prosecutor = 2,

    /// <summary>Another reason, said in words.</summary>
    Other = 3,

    /// <summary>An incident that lists the item, or that an arrest or citation listing it is linked to, is a draft or open.</summary>
    ReportOpen = 4,

    /// <summary>A report that lists the item was voided, and nobody has released its evidence.</summary>
    ReportVoided = 5,

    /// <summary>A case on such an incident is not closed.</summary>
    CaseOpen = 6,

    /// <summary>An arrest, a citation or a filing with the prosecutor leads to the item, and nobody has recorded that it concluded.</summary>
    ProsecutionPending = 7,
}

/// <summary>What the agency may do with an item that ends its custody, or keeps it (roadmap 1.11, D16).</summary>
public enum EvidenceDispositionKind
{
    ReturnToOwner = 0,
    Destroy = 1,

    /// <summary>A sale, auction or donation by the agency.</summary>
    Sale = 2,

    /// <summary>To the city's or county's designee, who disposes of it.</summary>
    DeliverForDisposition = 3,

    /// <summary>Forfeited or converted to the agency's use.</summary>
    ConvertToAgencyUse = 4,

    /// <summary>To another agency, a court or a laboratory that keeps it.</summary>
    TransferPermanently = 5,

    /// <summary>An item out to a laboratory or court that the one consumed or the other kept.</summary>
    KeptByParty = 6,

    /// <summary>A missing item, confirmed missing.</summary>
    WriteOff = 7,

    /// <summary>Kept, with a date to look at it again.</summary>
    Retain = 8,
}

/// <summary>What a hold does to a disposition (the table under "Holds and retention" of the specification).</summary>
public enum EvidenceHoldEffect
{
    Allowed = 0,
    Blocked = 1,

    /// <summary>
    /// Only a disposition whose basis is the very order that holds the item (D28), or another order that directs it, where the one that holds it was read and leaves it
    /// (<see cref="EvidenceHoldOnItem.LeftToOtherOrders"/>).
    /// </summary>
    OnThatOrderOnly = 2,

    /// <summary>Only with the prosecutor's sign-off (D17), and what the state asks beside it (D18).</summary>
    WithProsecutorSignOff = 3,

    /// <summary>To a court or crime laboratory; to anyone else only with the prosecutor's sign-off.</summary>
    ToCourtOrLaboratoryOrWithSignOff = 4,
}

/// <summary>
/// What each hold blocks (roadmap 1.11, D11 and its table), in every state and whatever the agency's settings: the disposition
/// workflow asks this at request, at approval and again when it is carried out (PR 5a).
/// </summary>
public static class EvidenceHoldRules
{
    /// <summary>The reasons a person can place a hold for; the others are derived.</summary>
    public static readonly IReadOnlyList<EvidenceHoldReason> Placeable =
        [EvidenceHoldReason.CourtOrder, EvidenceHoldReason.LegalHold, EvidenceHoldReason.Prosecutor, EvidenceHoldReason.Other];

    public static bool IsPlaceable(EvidenceHoldReason reason) => Placeable.Contains(reason);

    /// <param name="derived">False for a hold a person placed, true for one read from the records.</param>
    public static EvidenceHoldEffect Effect(EvidenceHoldReason reason, bool derived, EvidenceDispositionKind kind)
    {
        // Keeping an item is what a hold asks for.
        if (kind == EvidenceDispositionKind.Retain)
            return EvidenceHoldEffect.Allowed;
        if (!derived)
            return IsPlaceable(reason)
                ? EvidenceHoldEffect.Blocked
                : throw new ArgumentOutOfRangeException(nameof(reason), reason, "Nobody places a hold for this reason.");

        return reason switch
        {
            EvidenceHoldReason.CourtOrder => kind is EvidenceDispositionKind.KeptByParty or EvidenceDispositionKind.WriteOff
                ? EvidenceHoldEffect.Blocked
                : EvidenceHoldEffect.OnThatOrderOnly,
            EvidenceHoldReason.ReportOpen or EvidenceHoldReason.ReportVoided or EvidenceHoldReason.CaseOpen or EvidenceHoldReason.ProsecutionPending =>
                kind switch
                {
                    EvidenceDispositionKind.ReturnToOwner => EvidenceHoldEffect.WithProsecutorSignOff,
                    EvidenceDispositionKind.TransferPermanently => EvidenceHoldEffect.ToCourtOrLaboratoryOrWithSignOff,
                    EvidenceDispositionKind.KeptByParty or EvidenceDispositionKind.WriteOff => EvidenceHoldEffect.Allowed,
                    // A kind added later is blocked until this table says otherwise.
                    _ => EvidenceHoldEffect.Blocked,
                },
            _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "The records give no hold for this reason."),
        };
    }
}
