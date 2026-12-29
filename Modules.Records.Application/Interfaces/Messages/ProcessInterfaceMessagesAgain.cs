using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Messages;

// "Process again" (roadmap 1G.0 PR 9, D9): a held or failed message goes back to waiting once its cause is mended, and the inbound
// worker takes it with the mapping and the crosswalk answers live then. Nothing is applied here, so a call still changes only by
// the worker's own rules: a message older than what a call holds ends as superseded.

/// <summary>How many messages went back to waiting, and how many of the group did not fit in this one and still need it.</summary>
/// <param name="AcceptanceBatchId">
/// The batch they are accepted with (PR 23, A28), whose count a person confirms when it is large; null where the engine considers nothing the connection brings.
/// </param>
public sealed record InterfaceProcessAgainDto(int Messages, int Left, Guid? AcceptanceBatchId = null);

/// <summary>Has one held or failed message processed again.</summary>
[RequiresPermission(Permissions.InterfaceReplay)]
[Audited(AuditKind.Change, Subject = AuditSubjects.InterfaceMessage, SubjectKey = nameof(MessageId))]
public sealed record ProcessInterfaceMessageAgainCommand(Guid MessageId) : IRequest;

/// <summary>
/// Has every message of one group of the monitor (<see cref="InterfaceMessageGroupDto"/>) processed again, those not sent back before
/// first, then the oldest, at most <see cref="InterfaceMessagesAgain.MostAtOnce"/>. Those whose content is no longer kept stay as they are.
/// </summary>
[RequiresPermission(Permissions.InterfaceReplay)]
[Audited(AuditKind.Admin)]
public sealed record ProcessInterfaceMessageGroupAgainCommand(
    Guid ConnectionId,
    InterfaceMessageOutcome Outcome,
    InterfaceHeldCause? HeldCause,
    [property: AuditKeep] string ReasonKey) : IRequest<InterfaceProcessAgainDto>;

public sealed class ProcessInterfaceMessageAgainValidator : AbstractValidator<ProcessInterfaceMessageAgainCommand>
{
    public ProcessInterfaceMessageAgainValidator() => RuleFor(x => x.MessageId).NotEmpty();
}

public sealed class ProcessInterfaceMessageGroupAgainValidator : AbstractValidator<ProcessInterfaceMessageGroupAgainCommand>
{
    public ProcessInterfaceMessageGroupAgainValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.Outcome).Must(o => o is InterfaceMessageOutcome.Held or InterfaceMessageOutcome.Failed)
            .WithMessage("Only messages that are held or failed can be processed again.");
        RuleFor(x => x.HeldCause).IsInEnum().When(x => x.HeldCause is not null);
        RuleFor(x => x.ReasonKey).NotEmpty().MaximumLength(InterfaceMessageReading.ReasonKeyLength);
    }
}

/// <summary>What the two commands share.</summary>
internal static class InterfaceMessagesAgain
{
    /// <summary>The most one request sends back: a busy day's calls. The answer says how many are left.</summary>
    public const int MostAtOnce = 5_000;

    /// <summary>Why <paramref name="message"/> cannot be processed again now, in plain words; null when it can.</summary>
    public static string? Refusal(InterfaceMessage message, InterfaceMessageReading.Connection connection) =>
        message.Outcome is not (InterfaceMessageOutcome.Held or InterfaceMessageOutcome.Failed) ? "Only a message that is held or failed can be processed again."
        : !message.CanProcessAgain ? "What it carried is no longer kept. Ask the other system to send it again."
        : connection.WhyNotAgain is { } why ? why
        : message.TestMode != connection.Testing ? "It was received while the connection was in test, and the connection is live now."
        : null;

    /// <summary>The connection, once it is known to receive.</summary>
    public static async Task<InterfaceMessageReading.Connection> ReceivingAsync(
        IApplicationDbContext db, Guid agencyId, Guid connectionId, CancellationToken cancellationToken)
    {
        var connection = (await InterfaceMessageReading.ConnectionsAsync(db, agencyId, cancellationToken)).GetValueOrDefault(connectionId)
                         ?? throw new InvalidOperationException(InterfaceConnectionRules.NotFound);
        return Receiving(connection);
    }

    public static InterfaceMessageReading.Connection Receiving(InterfaceMessageReading.Connection connection) =>
        connection.WhyNotAgain is { } why ? throw new DomainException("interface.message.connection", why) : connection;
}

public sealed class ProcessInterfaceMessageAgainHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider clock)
    : IRequestHandler<ProcessInterfaceMessageAgainCommand>
{
    public async Task Handle(ProcessInterfaceMessageAgainCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var message = await db.InterfaceMessages.ToldTo(db.Access).FirstOrDefaultAsync(m => m.Id == request.MessageId && m.AgencyId == agencyId, cancellationToken)
                      ?? throw new InvalidOperationException(InterfaceMessageReading.NotFound);
        var connection = await InterfaceMessagesAgain.ReceivingAsync(db, agencyId, message.ConnectionId, cancellationToken);
        if (message.TestMode != connection.Testing)
            throw new DomainException("interface.message.connection", InterfaceMessagesAgain.Refusal(message, connection)!);
        var (userId, now) = (tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        // One message is as small as a batch gets: a person looked at it, and it is accepted as live traffic is, apart from the limit on an hour (A28).
        var batch = connection.Testing
            ? null
            : await AcceptanceBatches.MakeAsync(
                db, await InterfaceConnectionRules.FindAsync(db, agencyId, message.ConnectionId, cancellationToken),
                InterfaceAcceptanceBatchOrigins.ProcessedAgain, 1, userId, now, cancellationToken);
        message.ProcessAgain(userId, now, batch);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class ProcessInterfaceMessageGroupAgainHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider clock)
    : IRequestHandler<ProcessInterfaceMessageGroupAgainCommand, InterfaceProcessAgainDto>
{
    public async Task<InterfaceProcessAgainDto> Handle(ProcessInterfaceMessageGroupAgainCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        // Read to be changed before anything else is, so whatever happens to it from here on (a pause) is a conflict.
        var row = await db.InterfaceConnections.FirstOrDefaultAsync(c => c.Id == request.ConnectionId && c.AgencyId == agencyId, cancellationToken)
                  ?? throw new InvalidOperationException(InterfaceConnectionRules.NotFound);
        var connection = InterfaceMessagesAgain.Receiving(new InterfaceMessageReading.Connection(row.Id, row.Name, row.Status, row.ConnectorKey));
        var testing = connection.Testing;
        var cause = request.HeldCause ?? InterfaceHeldCause.None;
        var group = db.InterfaceMessages.Where(m =>
            m.AgencyId == agencyId && m.ConnectionId == connection.Id && m.TestMode == testing && m.Outcome == request.Outcome && m.HeldCause == cause
            && m.ContentClearedUtc == null && m.ContentDigest != null);
        // Nothing left of the group: someone else had it processed again.
        if (await InterfaceMessageReading.ReasonOfKeyAsync(group.AsNoTracking(), request.ReasonKey, cancellationToken) is not { } reason)
            return new InterfaceProcessAgainDto(0, 0);

        group = group.Where(m => m.OutcomeReason == reason);
        var messages = await group
            // Those not yet sent back first: ones that came back with the same cause do not keep the rest of a large group waiting.
            .OrderBy(m => m.ProcessAgainUtc != null).ThenBy(m => m.ProcessAgainUtc)
            .ThenBy(m => m.ReceivedUtc).ThenBy(m => m.BatchPosition ?? 0).ThenBy(m => m.Id)
            .Take(InterfaceMessagesAgain.MostAtOnce).ToListAsync(cancellationToken);
        if (messages.Count == 0)
            return new InterfaceProcessAgainDto(0, 0); // Gone since the reason was read.
        var (userId, now) = (tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        var batch = testing
            ? null
            : await AcceptanceBatches.MakeAsync(db, row, InterfaceAcceptanceBatchOrigins.ProcessedAgain, messages.Count, userId, now, cancellationToken);
        foreach (var message in messages)
            message.ProcessAgain(userId, now, batch);
        // Its audit row: the connection, the cause and how many, which the request's own row cannot say. Each message keeps who and when.
        row.MessagesSentBack(testing, request.Outcome, cause, messages.Count);
        db.TouchConcurrencyToken(row);
        await db.SaveChangesAsync(cancellationToken);
        return new InterfaceProcessAgainDto(messages.Count, await group.CountAsync(cancellationToken), batch?.Id);
    }
}
