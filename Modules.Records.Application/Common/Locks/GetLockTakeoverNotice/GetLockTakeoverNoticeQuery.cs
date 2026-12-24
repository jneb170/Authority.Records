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
/// <param name="Reason">
/// The reason they gave. On an incident, an arrest, a field contact, or a narrative of an incident or arrest, the details of a victim who has a
/// pseudonym there are replaced for a user who may not see the name (roadmap 1.27), and on a location the name of a protected person whose place
/// it is (1.12); on any other record it is as typed.
/// </param>
public sealed record LockTakeoverNoticeDto(Guid TakenByUserId, string? TakenByName, DateTime TakenAtUtc, string Reason)
{
    /// <summary>
    /// Whether the lock is still the one taken over (1.25 PR 7): nothing has happened to it since (no release, acquire,
    /// takeover or expiry in the record's trail; a renewal records nothing). A screen tells the user who took their
    /// lock while that is so; once the lock has moved on, an old takeover explains nothing.
    /// </summary>
    public bool LockUnchangedSince { get; init; }
}

public sealed class GetLockTakeoverNoticeQueryValidator : AbstractValidator<GetLockTakeoverNoticeQuery>
{
    public GetLockTakeoverNoticeQueryValidator()
    {
        RuleFor(x => x.RecordId).NotEmpty();
    }
}
