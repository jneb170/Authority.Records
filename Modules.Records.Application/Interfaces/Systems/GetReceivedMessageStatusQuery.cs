using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Systems;

/// <summary>
/// What became of a message, for the system that sent it: a contract of its own, so what the engine tells the agency can
/// change without changing what outside systems read.
/// </summary>
public enum InterfaceReceivedMessageStatus
{
    /// <summary>Received and stored; not read yet.</summary>
    Waiting = 0,

    /// <summary>Read, and taken in: a call is added or updated. For a custody status it says that the message was good, not that the agency holds the arrest.</summary>
    Stored,

    /// <summary>The same as a message already used: not used again.</summary>
    Duplicate,

    /// <summary>Older than what the agency already holds for that call: not used.</summary>
    Superseded,

    /// <summary>The agency chose not to take messages like this one, such as test calls.</summary>
    Skipped,

    /// <summary>Received in test, read and found good. It added nothing.</summary>
    Tested,

    /// <summary>
    /// It was not used: <see cref="InterfaceReceivedMessageDto.Problem"/> says why. It waits for a person, unless
    /// <see cref="InterfaceReceivedMessageDto.SendAgain"/> says that the sender mends it.
    /// </summary>
    Held,

    /// <summary>
    /// A failure on our side. The agency sees it and can process the message again, unless <see cref="InterfaceReceivedMessageDto.SendAgain"/> says that
    /// it is not kept and must be sent again.
    /// </summary>
    Failed,
}

/// <summary>Why a message is <see cref="InterfaceReceivedMessageStatus.Held"/>, as far as the system that sent it can use it.</summary>
public enum InterfaceReceivedMessageProblem
{
    /// <summary>It could not be read: not one message in the format the connection takes.</summary>
    Unreadable = 0,

    /// <summary>A field the message type needs was missing or empty.</summary>
    RequiredFieldMissing,

    /// <summary>A value could not be read, such as a time in another form.</summary>
    ValueNotRead,

    /// <summary>It holds a code the agency has not matched to its own yet.</summary>
    UnmatchedCode,

    /// <summary>The agency has to finish something on its side first.</summary>
    AgencySetup,
}

/// <summary>
/// What a system learns of its own message (roadmap 1G.0 PR 11): its state and, where it waits for a person, why, in fixed
/// words. No value from it, no field name of the agency's mapping, and nothing about the call, a report or anybody's answer.
/// </summary>
/// <param name="ProcessedUtc">When it reached the state it has; null while it waits.</param>
/// <param name="SendAgain">Whether sending it again, corrected and with a new identifier, is what helps.</param>
public sealed record InterfaceReceivedMessageDto(
    Guid Id, string MessageType, int MessageTypeVersion, InterfaceKeyMode Mode, DateTime ReceivedUtc,
    InterfaceReceivedMessageStatus Status, DateTime? ProcessedUtc, InterfaceReceivedMessageProblem? Problem, string? Detail, bool SendAgain);

/// <summary>
/// "What became of my message?" (D25): of the caller's own connection, handed in with a key, in the key's mode. Any other is
/// not found, an uploaded file's messages included.
/// </summary>
[InterfaceCallerRequest("A system asks what became of a message it handed in. It reads a state, never content.")]
[Audited(AuditKind.Reference, Subject = AuditSubjects.InterfaceMessage, SubjectKey = nameof(MessageId))]
public sealed record GetReceivedMessageStatusQuery(Guid MessageId) : IRequest<InterfaceReceivedMessageDto?>;

public sealed class GetReceivedMessageStatusHandler(IApplicationDbContext db, IInterfaceCaller caller)
    : IRequestHandler<GetReceivedMessageStatusQuery, InterfaceReceivedMessageDto?>
{
    public async Task<InterfaceReceivedMessageDto?> Handle(GetReceivedMessageStatusQuery request, CancellationToken cancellationToken)
    {
        var call = caller.Call ?? throw new UnauthorizedAccessException("Only a system calling with its key may ask this.");
        var testMode = call.Mode == InterfaceKeyMode.Test;
        var message = await db.InterfaceMessages.AsNoTracking()
            .Where(m => m.Id == request.MessageId && m.ConnectionId == call.ConnectionId && m.AgencyId == call.AgencyId
                        && m.ReceivedByKeyId != null && m.TestMode == testMode)
            .Select(m => new { m.Id, m.MessageTypeKey, m.MessageTypeVersion, m.ReceivedUtc, m.Outcome, m.HeldCause, m.ProcessedUtc })
            .FirstOrDefaultAsync(cancellationToken);
        if (message is null)
            return null;

        InterfaceReceivedMessageProblem? problem = message.Outcome == InterfaceMessageOutcome.Held ? ProblemOf(message.HeldCause) : null;
        // Nobody can process again what is not kept: the sender sends it again.
        var gone = message.Outcome is InterfaceMessageOutcome.Held or InterfaceMessageOutcome.Failed
                   && InterfaceMessageTypes.Find(message.MessageTypeKey, message.MessageTypeVersion) is { ContentGoesWithOutcome: true };
        return new InterfaceReceivedMessageDto(
            message.Id, message.MessageTypeKey, message.MessageTypeVersion, call.Mode, message.ReceivedUtc, StatusOf(message.Outcome),
            message.ProcessedUtc, problem,
            gone && !(problem is { } theirs && IsTheSendersToMend(theirs)) ? NotKept : problem is { } why ? DetailOf(why) : null,
            SendAgain: gone || problem is { } sent && IsTheSendersToMend(sent));
    }

    private const string NotKept =
        "The agency could not use it, and does not keep what a message of this type carried. Send it again later, with a new identifier.";

    /// <summary>Every outcome, so a new one fails its test here until it is given words for the other side.</summary>
    internal static InterfaceReceivedMessageStatus StatusOf(InterfaceMessageOutcome outcome) => outcome switch
    {
        InterfaceMessageOutcome.Waiting => InterfaceReceivedMessageStatus.Waiting,
        // That a call made a suggestion for a report is the agency's business, not dispatch's.
        InterfaceMessageOutcome.Stored or InterfaceMessageOutcome.Suggested => InterfaceReceivedMessageStatus.Stored,
        InterfaceMessageOutcome.Duplicate => InterfaceReceivedMessageStatus.Duplicate,
        InterfaceMessageOutcome.Superseded => InterfaceReceivedMessageStatus.Superseded,
        InterfaceMessageOutcome.Skipped => InterfaceReceivedMessageStatus.Skipped,
        InterfaceMessageOutcome.Tested => InterfaceReceivedMessageStatus.Tested,
        InterfaceMessageOutcome.Held => InterfaceReceivedMessageStatus.Held,
        InterfaceMessageOutcome.Failed => InterfaceReceivedMessageStatus.Failed,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Not a message's outcome."),
    };

    internal static InterfaceReceivedMessageProblem ProblemOf(InterfaceHeldCause cause) => cause switch
    {
        InterfaceHeldCause.Unreadable => InterfaceReceivedMessageProblem.Unreadable,
        InterfaceHeldCause.RequiredFieldMissing => InterfaceReceivedMessageProblem.RequiredFieldMissing,
        InterfaceHeldCause.ValueNotRead => InterfaceReceivedMessageProblem.ValueNotRead,
        InterfaceHeldCause.UnmatchedCode => InterfaceReceivedMessageProblem.UnmatchedCode,
        _ => InterfaceReceivedMessageProblem.AgencySetup,
    };

    private static bool IsTheSendersToMend(InterfaceReceivedMessageProblem problem) =>
        problem is InterfaceReceivedMessageProblem.Unreadable or InterfaceReceivedMessageProblem.RequiredFieldMissing
            or InterfaceReceivedMessageProblem.ValueNotRead;

    private static string DetailOf(InterfaceReceivedMessageProblem problem) => problem switch
    {
        InterfaceReceivedMessageProblem.Unreadable =>
            "The message could not be read. Send one message at a time, in the form the API document shows.",
        InterfaceReceivedMessageProblem.RequiredFieldMissing =>
            "A field this message type needs was missing or empty.",
        InterfaceReceivedMessageProblem.ValueNotRead =>
            "A value could not be read, such as a time in another form than the agency expects.",
        InterfaceReceivedMessageProblem.UnmatchedCode =>
            "It holds a code the agency has not matched to its own yet. The agency matches it and processes the message again: do not send it again.",
        _ => "The agency has something to finish on its side, then processes the message again: do not send it again.",
    };
}
