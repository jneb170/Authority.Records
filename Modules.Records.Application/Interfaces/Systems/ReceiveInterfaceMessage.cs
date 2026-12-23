using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Systems;

/// <summary>
/// What a system learns of a message it handed in (roadmap 1G.0 PR 11, D8 step 2): that it is stored, and the id to ask about
/// it with. Nothing has been read yet, so nothing is said about what it holds.
/// </summary>
/// <param name="Id">Ours: <c>GET /api/v1/systems/messages/{id}</c> says what became of it.</param>
/// <param name="Mode">Whether it was received as a test message, which adds nothing to the agency's calls.</param>
/// <param name="AlreadyReceived">True when the same message was received before: the id is the first one's.</param>
public sealed record InterfaceMessageReceiptDto(
    Guid Id, string MessageType, int MessageTypeVersion, InterfaceKeyMode Mode, DateTime ReceivedUtc, bool AlreadyReceived) : IAuditSubjects
{
    /// <summary>The access row names the message (D33), a repeat's too.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.InterfaceMessage, Id)];
}

/// <summary>
/// An outside system hands one message in with its key ("Inbound, step by step", D25): stored as it came, encrypted, and
/// answered. The connection, the agency and the mode are the key's. Its audit row has the source Interface, no user, the key's
/// identifier and the message (D33); its content is never in it.
/// </summary>
/// <param name="SourceMessageId">
/// The source's own identifier of the message, for a repeat of it to be told (D8); null when it gives none. Not kept on the
/// audit row: it can be a call's number, or whatever else the other system put there.
/// </param>
[InterfaceCallerRequest("A system hands in one message of its connection. Nothing is read or changed until the inbound worker takes it.")]
[Audited(AuditKind.Change)]
public sealed record ReceiveInterfaceMessageCommand(
    string MessageType,
    [property: AuditRedact(AuditMask.Omit)] string? SourceMessageId,
    [property: AuditRedact(AuditMask.Omit)] byte[] Content) : IRequest<InterfaceMessageReceiptDto>
{
    /// <summary>The largest message a system may hand in: one call with the longest remarks kept is a tenth of it.</summary>
    public const int MaxContentBytes = 1024 * 1024;

    /// <summary>For a log line: the size, never the content.</summary>
    public override string ToString() => $"{nameof(ReceiveInterfaceMessageCommand)} {{ MessageType = {MessageType}, {Content.Length} bytes }}";
}

/// <summary>
/// The shape alone. A type the connection does not take, a source's identifier that is no identifier and an empty message are
/// refused by the handler and the store, with their own codes.
/// </summary>
public sealed class ReceiveInterfaceMessageValidator : AbstractValidator<ReceiveInterfaceMessageCommand>
{
    public ReceiveInterfaceMessageValidator()
    {
        RuleFor(x => x.MessageType).NotEmpty();
        // The route has refused a larger one already, with 413.
        RuleFor(x => x.Content).NotNull().Must(content => content is null || content.Length <= ReceiveInterfaceMessageCommand.MaxContentBytes)
            .WithMessage("A message is at most 1 MB.");
    }
}

public sealed class ReceiveInterfaceMessageHandler(
    IApplicationDbContext db, IInterfaceCaller caller, IInterfaceConnectorRegistry registry, IFieldProtector protector,
    IAgencyModules modules, IAgencyDirectory agencies, TimeProvider clock)
    : IRequestHandler<ReceiveInterfaceMessageCommand, InterfaceMessageReceiptDto>
{
    public async Task<InterfaceMessageReceiptDto> Handle(ReceiveInterfaceMessageCommand request, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var own = await InterfaceCallerConnection.FindAsync(caller, db, registry, now, cancellationToken);
        if (!own.KeyStillWorks || !modules.IsEnabled(own.Call.AgencyId, ModuleCatalog.Interfaces)
            || await agencies.FindAsync(own.Call.AgencyId, cancellationToken) is not { IsActive: true })
            throw InterfaceCallRefusedException.KeyInvalid();
        // The address names no version: it means the lowest the connection takes, so that a later one is asked for by name and
        // never changes what a system already sends.
        var type = own.Takes.Where(t => t.Key == request.MessageType).MinBy(t => t.Version)
                   ?? throw InterfaceCallRefusedException.MessageTypeNotAllowed();
        if (own.Connection.Status == InterfaceConnectionStatus.Paused)
            throw InterfaceCallRefusedException.Paused();

        var receipt = await InterfaceMessageStore.ReceiveAsync(
            db, protector, registry, own.Connection, type, request.Content, request.SourceMessageId,
            InterfaceHandedInBy.Key(own.Call.KeyId), now, cancellationToken);
        return new InterfaceMessageReceiptDto(
            receipt.MessageId, type.Key, type.Version, own.Call.Mode, receipt.ReceivedUtc, receipt.AlreadyHad);
    }
}
