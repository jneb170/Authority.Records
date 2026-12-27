using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.OwnToDos;

// The to-do list on the home page, roadmap 4.4: a user's own reminders, typed by them and read by nobody else. No request takes a user
// or an agency, and there is none for a supervisor or an administrator. The audit log says that a line was added or ticked off, never
// what it said.

/// <summary>The signed-in user's open to-dos in the active agency, the latest first.</summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.Reference)]
public sealed record GetMyToDosQuery : IRequest<MyToDosDto>;

public sealed record ToDoDto(Guid Id, string Text, DateTime CreatedAtUtc);

/// <param name="Offered">Whether the user has a list here at all: not where the agency keeps none, or on a demo account several visitors share.</param>
/// <param name="KeptDays">After how many days an open one is deleted.</param>
public sealed record MyToDosDto(IReadOnlyList<ToDoDto> Items, bool Offered, int KeptDays);

/// <summary>Adds a line to the user's own list.</summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.Change)]
public sealed record AddToDoCommand([property: AuditRedact(AuditMask.Omit)] string Text) : IRequest<ToDoDto>;

/// <summary>Ticks a line off, or takes the tick back. One that stays ticked is deleted at the next daily pass.</summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.Change)]
public sealed record TickToDoCommand(Guid ToDoId, bool Done) : IRequest;

public sealed class AddToDoValidator : AbstractValidator<AddToDoCommand>
{
    public AddToDoValidator() =>
        RuleFor(c => c.Text)
            .Must(t => !string.IsNullOrWhiteSpace(t)).WithMessage("Type what to do.")
            .Must(t => t is null || t.Trim().Length <= OwnToDo.TextMaxLength).WithMessage($"Use {OwnToDo.TextMaxLength} characters or fewer.");
}

public sealed class TickToDoValidator : AbstractValidator<TickToDoCommand>
{
    public TickToDoValidator() => RuleFor(c => c.ToDoId).NotEmpty();
}

/// <summary>The rows of one user in one agency: every request starts here.</summary>
internal static class MyToDos
{
    public const string NotOfferedCode = "to-do.not-offered";
    public const string FullCode = "to-do.full";

    public static IQueryable<OwnToDo> Of(IApplicationDbContext db, Guid userId, Guid agencyId) =>
        db.OwnToDos.Where(t => t.UserId == userId && t.AgencyId == agencyId);

    /// <summary>The agency's days, and whether this user has a list: several people behind one account would read each other's.</summary>
    public static async Task<(bool Offered, int KeptDays)> OfferedAsync(
        IApplicationDbContext db, Guid userId, Guid agencyId, ICurrentUserContext user, CancellationToken cancellationToken)
    {
        var days = (await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).EffectiveInt(ConfigurationKeys.OwnToDoDays);
        return (days > 0 && userId != Guid.Empty && !user.IsSharedDemoAccount, days);
    }

    /// <summary>
    /// The open ones the list shows. The age is asked here too, not left to the daily cleanup: a setting made shorter holds at once.
    /// </summary>
    public static IQueryable<OwnToDo> Open(IApplicationDbContext db, Guid userId, Guid agencyId, int keptDays, DateTime nowUtc)
    {
        var since = nowUtc.AddDays(-keptDays);
        return Of(db, userId, agencyId).Where(t => t.DoneAtUtc == null && t.CreatedAtUtc >= since);
    }

    /// <summary>
    /// Refuses one more open line where there is no list, or a full one: a new line, or <paramref name="takenBack"/>, whose tick the
    /// user takes back.
    /// </summary>
    public static async Task EnsureRoomAsync(
        IApplicationDbContext db, Guid userId, Guid agencyId, ICurrentUserContext user, DateTime nowUtc, Guid? takenBack, CancellationToken cancellationToken)
    {
        var (offered, days) = await OfferedAsync(db, userId, agencyId, user, cancellationToken);
        if (!offered)
            throw new DomainException(NotOfferedCode, "There is no to-do list here.");
        if (await Open(db, userId, agencyId, days, nowUtc).CountAsync(t => t.Id != takenBack, cancellationToken) >= OwnToDo.MaxOpen)
            throw new DomainException(FullCode, $"Your list has {OwnToDo.MaxOpen} to-dos. Tick one off first.");
    }
}

public sealed class GetMyToDosHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, TimeProvider? clock = null)
    : IRequestHandler<GetMyToDosQuery, MyToDosDto>
{
    public async Task<MyToDosDto> Handle(GetMyToDosQuery request, CancellationToken cancellationToken)
    {
        var (offered, days) = await MyToDos.OfferedAsync(db, tenant.GetUserId(), tenant.GetAgencyId(), user, cancellationToken);
        if (!offered)
            return new MyToDosDto([], false, days);

        return new MyToDosDto(
            await MyToDos.Open(db, tenant.GetUserId(), tenant.GetAgencyId(), days, (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime)
                .AsNoTracking()
                .OrderByDescending(t => t.CreatedAtUtc).ThenBy(t => t.Id)
                .Select(t => new ToDoDto(t.Id, t.Text, t.CreatedAtUtc))
                .ToListAsync(cancellationToken),
            true, days);
    }
}

public sealed class AddToDoHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, TimeProvider? clock = null)
    : IRequestHandler<AddToDoCommand, ToDoDto>
{
    public async Task<ToDoDto> Handle(AddToDoCommand request, CancellationToken cancellationToken)
    {
        var me = tenant.GetUserId();
        var agencyId = tenant.GetAgencyId();
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        await MyToDos.EnsureRoomAsync(db, me, agencyId, user, now, takenBack: null, cancellationToken);

        var toDo = new OwnToDo(tenant.GetJurisdictionId(), agencyId, me, request.Text, now);
        db.OwnToDos.Add(toDo);
        await db.SaveChangesAsync(cancellationToken);
        // The ticked ones wait for the daily pass. Only the latest do, so the rows have an end however many are typed and ticked in a day.
        await MyToDos.Of(db, me, agencyId).Where(t => t.DoneAtUtc != null)
            .OrderByDescending(t => t.DoneAtUtc).ThenBy(t => t.Id)
            .Skip(OwnToDo.MaxTicked)
            .ExecuteDeleteAsync(cancellationToken);
        return new ToDoDto(toDo.Id, toDo.Text, toDo.CreatedAtUtc);
    }
}

public sealed class TickToDoHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, TimeProvider? clock = null)
    : IRequestHandler<TickToDoCommand>
{
    public async Task Handle(TickToDoCommand request, CancellationToken cancellationToken)
    {
        var me = tenant.GetUserId();
        var agencyId = tenant.GetAgencyId();
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        if (!request.Done)
            await MyToDos.EnsureRoomAsync(db, me, agencyId, user, now, request.ToDoId, cancellationToken);

        DateTime? doneAt = request.Done ? now : null;
        var changed = await MyToDos.Of(db, me, agencyId).Where(t => t.Id == request.ToDoId)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.DoneAtUtc, doneAt), cancellationToken);
        // Ticking off one that is gone is done already; one that is gone cannot come back.
        if (changed == 0 && !request.Done)
            throw new InvalidOperationException("To-do not found.");
    }
}
