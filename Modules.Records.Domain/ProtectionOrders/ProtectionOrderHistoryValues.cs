namespace Modules.Records.Domain.ProtectionOrders;

// The fixed lists of an order's history (roadmap 1.18, PR 3; Documents/specs/1.18-protection-orders.md, D6, D16 to D20).
// They are facts the court, the jail or the serving officer report, not agency policy, so they are not picklists.

/// <summary>What one service entry records (D16): the order was handed over, or an attempt failed.</summary>
public enum ProtectionOrderServiceOutcome
{
    Served,
    NotServed,
}

/// <summary>
/// Whether the order as it now stands has been served, by this agency's records (D16). The latest version is the last
/// recorded modification, or else the original order.
/// </summary>
public enum ProtectionOrderServiceState
{
    /// <summary>Nothing about service is recorded.</summary>
    NoServiceRecorded,

    /// <summary>Only failed attempts are recorded.</summary>
    NotServed,

    /// <summary>An earlier version was served, the latest modification was not.</summary>
    ModificationNotServed,

    /// <summary>The latest version has a served entry.</summary>
    Served,
}

/// <summary>Why the stated expiry changed (D6).</summary>
public enum ProtectionOrderExpiryChangeReason
{
    CourtExtended,
    ReleasedFromConfinement,
    CourtSetDate,
    Correction,
    Other,
}

/// <summary>What a custody notice says about the restrained person (D20).</summary>
public enum ProtectionOrderCustodyKind
{
    Confined,
    Released,
}

/// <summary>How the court ended the order (D17). <see cref="Superseded"/> only when the new order replaces the whole order.</summary>
public enum ProtectionOrderTerminationKind
{
    Vacated,
    Dismissed,
    Rescinded,
    Superseded,
    Other,
}

/// <summary>How another order bears on this one (D18). A link never changes either order's status.</summary>
public enum ProtectionOrderRelationKind
{
    PartlySupersededBy,
    Supersedes,
    OtherSideOf,
    Related,
}

/// <summary>Which part of an order's history an event is about.</summary>
public enum ProtectionOrderHistoryKind
{
    Service,
    Modification,
    ExpiryChange,
    CustodyNotice,
    Termination,
    RelatedOrder,
    RecordLinks,
}

/// <summary>What happened to a history entry.</summary>
public enum ProtectionOrderHistoryAction
{
    Recorded,
    Withdrawn,
    Removed,
}
