using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// Whether the agency has a custodian of records, and what waits for one (roadmap 1.20; 3.3 D8, D18, amendments B1 and B2). The search never proposes a
/// sealed record to anybody else (D25), so whoever confirms that nothing is missing from an order has to be somebody it hides nothing from: a custodian,
/// in an agency that has one or holds a sealed record. An agency with neither has nothing to hide, and anybody with the permission confirms.
/// </summary>
/// <param name="Custodians">How many active accounts hold the role (<see cref="IRecordsCustodians"/>).</param>
/// <param name="HoldsSealedRecord">Whether the agency holds a record a court sealed: one answer for everybody, asked without a reader.</param>
internal sealed record CourtOrderCustody(int Custodians, bool HoldsSealedRecord)
{
    /// <summary>The refusal of a step that takes a custodian, where the agency has none (D18): the same words for every such step.</summary>
    public const string NobodyMessage =
        "This agency has no custodian of records, and only a custodian can do this. An administrator gives somebody the Custodian of records role on the "
        + "Users page first.";

    private const string NotACustodianMessage = "In this agency a custodian of records confirms this.";

    /// <summary>What the Roles and the Users page say while the agency holds a sealed record and nobody holds the role (B2 c).</summary>
    private const string NobodyNotice =
        "This agency holds records a court sealed, and nobody in it holds the Custodian of records role. Until somebody does, nobody can open those records or "
        + "lift a seal, and in the court order register no list of records can be confirmed, and no order closed because no records were found or the person "
        + "cannot be identified.";

    private const string GiveTheRole = " Give the role to somebody on Users.";

    /// <summary>What the Roles page says while one person holds the role and the rule of two people stands (B1).</summary>
    private const string OnlyOneNotice =
        "One person holds this role. In the court order register, whoever prepares a list of records or proposes a close cannot confirm it, and a custodian of "
        + "records has to, so an order this person prepared waits. Give the role to a second person on Users. Or have somebody who may change settings and confirm "
        + "court orders let the same person confirm it on Settings, under \"Who may confirm a court order's scope\".";

    public bool HasCustodian => Custodians > 0;

    /// <summary>What an administrator is told on the Users page; null when nothing stops.</summary>
    public string? UsersNotice => !HasCustodian && HoldsSealedRecord ? NobodyNotice : null;

    /// <summary>What an administrator is told on the role itself; null when nothing stops.</summary>
    public string? RoleNotice(bool requiresAnotherUser) =>
        UsersNotice is { } nobody ? nobody + GiveTheRole
        : Custodians == 1 && requiresAnotherUser ? OnlyOneNotice
        : null;

    /// <summary>Whether a scope, and a close that rests on the search, is a custodian's to confirm.</summary>
    public bool IsConfirmedByCustodian => HasCustodian || HoldsSealedRecord;

    /// <summary>
    /// The same of <paramref name="order"/>: the scope of one to destroy that keeps a record closed is a custodian's to confirm whatever the agency holds (B3).
    /// Said only while there is a scope to confirm: once the order is carried out, which of its records it kept closed is a custodian's alone to know.
    /// </summary>
    public bool IsConfirmedByCustodianOf(CourtOrder order) =>
        IsConfirmedByCustodian || (order.Status is CourtOrders.Received or CourtOrders.Scoped && order.HasClosedRetainedLine);

    public static async Task<CourtOrderCustody> ReadAsync(
        IApplicationDbContext db, IRecordsCustodians custodians, ITenantProvider tenant, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var sealedFlag = (int)RecordRestrictions.Sealed;
        return new CourtOrderCustody(
            await custodians.CountAsync(tenant.GetJurisdictionId(), agencyId, cancellationToken),
            await db.RestrictedRecords.AsNoTracking().AnyAsync(r => r.AgencyId == agencyId && (r.Restrictions & sealedFlag) != 0, cancellationToken));
    }

    /// <summary>
    /// Whether <paramref name="access"/>'s user may confirm what takes a custodian. Asked of the permission, which that role alone can hold and which
    /// decides what their search leaves out.
    /// </summary>
    public bool MayConfirm(RecordAccess access) => !IsConfirmedByCustodian || !access.SealedRecordsHidden;

    /// <summary>
    /// Refuses a confirmation that takes a custodian to whoever is not one. It is asked before what is on the order is looked at, and tells nothing of it.
    /// </summary>
    public void RequireMayConfirm(RecordAccess access)
    {
        if (MayConfirm(access))
            return;
        throw HasCustodian
            ? new DomainException(CourtOrders.CustodianCode, NotACustodianMessage)
            : new DomainException(CourtOrders.NoCustodianCode, NobodyMessage);
    }

    /// <summary>
    /// Refuses what a custodian of records alone does under an order that seals, whatever the agency holds: carrying it out, and deciding what the names on
    /// its records keep (D18, B7). Asked before what is on the order is looked at.
    /// </summary>
    /// <param name="keepsClosed">
    /// The order is one to destroy that lets the agency keep a record closed (D16): it seals that record, so its scope is a custodian's to confirm and the
    /// whole order a custodian's to carry out (B3, B15 j). The refusal says so, which every reader of the register may know of such an order.
    /// </param>
    public void RequireCustodian(RecordAccess access, bool keepsClosed = false)
    {
        if (!access.SealedRecordsHidden)
            return;
        throw HasCustodian
            ? new DomainException(CourtOrders.CustodianCode, keepsClosed
                ? "A custodian of records does this for an order that keeps a record closed."
                : "A custodian of records does this for an order that seals.")
            : new DomainException(CourtOrders.NoCustodianCode, NobodyMessage);
    }

    /// <summary>Whether carrying <paramref name="order"/> out seals a record: an order that seals, or one to destroy with a record retained and closed.</summary>
    public static bool SealsARecord(CourtOrder order) => order.Effect == CourtOrders.Seal || order.HasClosedRetainedLine;

    /// <summary>
    /// Whether <paramref name="order"/> cannot go on until the agency has a custodian of records, from the day it was received: its scope, or its close,
    /// cannot be confirmed (B2), or it seals, or keeps a record closed (B3), which cannot be carried out (D18). A petition that no order followed yet waits
    /// for nobody.
    /// </summary>
    public bool IsWaitedForBy(CourtOrder order) =>
        !HasCustodian
        && (order.Status is CourtOrders.Received or CourtOrders.Scoped ? HoldsSealedRecord || SealsARecord(order)
            : order.Status == CourtOrders.Confirmed && SealsARecord(order));
}
