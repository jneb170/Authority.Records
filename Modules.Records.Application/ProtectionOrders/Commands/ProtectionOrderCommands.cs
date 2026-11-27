using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.ProtectionOrders.Commands;

/// <summary>
/// Enters a protection order (roadmap 1.18): its facts, parties, conditions and places, without the confidential
/// details, which a holder of <see cref="Permissions.ProtectionOrderConfidential"/> adds with
/// <see cref="UpdateProtectionOrderConfidentialDetailsCommand"/> (D11). Returns the advisories of the type's state rule.
/// </summary>
/// <remarks>The details can name people and an address, so the audit trail records only that they were provided.</remarks>
[RequiresPermission(Permissions.ProtectionOrderWrite)]
[Audited(AuditKind.Change)]
public sealed record CreateProtectionOrderCommand(
    [property: AuditRedact(AuditMask.Omit)] ProtectionOrderDetails Details,
    ProtectionOrderExpiry Expiry) : IRequest<CreateProtectionOrderResult>, IRateLimitedCommand
{
    public override string ToString() => $"{nameof(CreateProtectionOrderCommand)} {{ Type = {Details?.TypeId}, Expiry = {Expiry?.Kind} }}";
}

public sealed record CreateProtectionOrderResult(Guid Id, long RecordNumber, IReadOnlyList<ProtectionOrderAdvisoryDto> Advisories);

/// <summary>
/// Corrects an order's facts, parties, conditions and places (kinds and distances), under the lock. Keeps the expiry,
/// which only an expiry-change entry moves (D6), and every confidential detail of a party or place that remains (D11).
/// </summary>
[RequiresPermission(Permissions.ProtectionOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record UpdateProtectionOrderCommand(
    Guid ProtectionOrderId,
    [property: AuditRedact(AuditMask.Omit)] ProtectionOrderDetails Details,
    // The order's version the screen read when its edit began (#278); a save over a newer one is refused. Null: not checked.
    Guid? ExpectedVersion = null) : IRequest<IReadOnlyList<ProtectionOrderAdvisoryDto>>
{
    public override string ToString() => $"{nameof(UpdateProtectionOrderCommand)} {{ ProtectionOrderId = {ProtectionOrderId} }}";
}

/// <summary>
/// Writes the protected people's contact details and the places' descriptions (D11), under the lock. Needs
/// <see cref="Permissions.ProtectionOrderWrite"/> as well, checked in the handler. Nothing of what it carries reaches
/// the audit trail, an event or a log line.
/// </summary>
[RequiresPermission(Permissions.ProtectionOrderConfidential)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record UpdateProtectionOrderConfidentialDetailsCommand(
    Guid ProtectionOrderId,
    [property: AuditRedact(AuditMask.Omit)] IReadOnlyList<ProtectedContactInput> Contacts,
    [property: AuditRedact(AuditMask.Omit)] IReadOnlyList<ProtectedPlaceDescriptionInput> Places) : IRequest
{
    public override string ToString() => $"{nameof(UpdateProtectionOrderConfidentialDetailsCommand)} {{ ProtectionOrderId = {ProtectionOrderId} }}";
}

/// <summary>Deletes an order entered in error, with a reason. It leaves every list and name record.</summary>
[RequiresPermission(Permissions.ProtectionOrderDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record SoftDeleteProtectionOrderCommand(Guid ProtectionOrderId, string Reason) : IRequest
{
    public override string ToString() => $"{nameof(SoftDeleteProtectionOrderCommand)} {{ ProtectionOrderId = {ProtectionOrderId} }}";
}

[RequiresPermission(Permissions.ProtectionOrderDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record RestoreProtectionOrderCommand(Guid ProtectionOrderId) : IRequest;

/// <summary>Acquires the edit lock on an order. Needs <c>write</c> or <c>serve</c>, checked in the handler (D22).</summary>
[RequiresPermission(Permissions.ProtectionOrderRead)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record AcquireProtectionOrderLockCommand(Guid ProtectionOrderId) : IRequest;

/// <summary>Renews the edit lock the user holds.</summary>
[RequiresPermission(Permissions.ProtectionOrderRead)]
[Audited(AuditKind.Reference)]
public sealed record RenewProtectionOrderLockCommand(Guid ProtectionOrderId) : IRequest;

/// <summary>Releases the edit lock the user holds.</summary>
[RequiresPermission(Permissions.ProtectionOrderRead)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record ReleaseProtectionOrderLockCommand(Guid ProtectionOrderId) : IRequest;

/// <summary>
/// Takes over the live lock another user holds, with a reason (issue #127). Who may take over is the agency's
/// <c>LockTakeoverRoles</c> setting, which the handler enforces. <paramref name="ExpectedHolderUserId"/>: the holder the
/// caller was shown, if any (1.25 PR 7); a takeover is refused as a conflict when someone else holds the lock by now.
/// </summary>
[RequiresPermission(Permissions.ProtectionOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record TakeOverProtectionOrderLockCommand(Guid ProtectionOrderId, string Reason, Guid? ExpectedHolderUserId = null) : IRequest;
