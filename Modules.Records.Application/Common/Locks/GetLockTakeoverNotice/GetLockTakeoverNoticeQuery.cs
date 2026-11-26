using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Common.Locks.GetLockTakeoverNotice;

/// <summary>
/// Tells the current user that their lock on a record was taken over, by whom, when and why
/// (issue #127). A page asks after its save, renew or release is refused by a lock check, so the
/// former holder learns what happened instead of losing their work silently. Null when the
/// current user's lock on the record was not taken over (or they have taken it back since).
/// </summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.Reference)]
public sealed record GetLockTakeoverNoticeQuery(Guid RecordId) : IRequest<LockTakeoverNoticeDto?>;

/// <param name="TakenByUserId">The user who took the lock over.</param>
/// <param name="TakenByName">Their display name, when known.</param>
/// <param name="TakenAtUtc">When the lock was taken over.</param>
/// <param name="Reason">The reason they gave.</param>
public sealed record LockTakeoverNoticeDto(Guid TakenByUserId, string? TakenByName, DateTime TakenAtUtc, string Reason);

public sealed class GetLockTakeoverNoticeQueryValidator : AbstractValidator<GetLockTakeoverNoticeQuery>
{
    public GetLockTakeoverNoticeQueryValidator()
    {
        RuleFor(x => x.RecordId).NotEmpty();
    }
}
