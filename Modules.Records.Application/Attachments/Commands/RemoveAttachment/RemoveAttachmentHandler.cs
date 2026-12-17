using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Attachments.Commands.RemoveAttachment;

/// <summary>
/// The attachment through the owner check first (D10), then the owner's rules (D8); the aggregate refuses one already removed.
/// </summary>
public sealed class RemoveAttachmentHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IModificationContext modificationContext) : IRequestHandler<RemoveAttachmentCommand>
{
    public async Task Handle(RemoveAttachmentCommand request, CancellationToken cancellationToken)
    {
        var attachment = await AttachmentReads.LoadAsync(db, request.AttachmentId, tracked: true, cancellationToken);
        AttachmentOwnerRules.EnsureMayWrite(currentUser, attachment.OwnerType);
        await AttachmentOwnerRules.EnsureMayChangeAsync(
            db, currentUser, modificationContext, attachment.OwnerType, attachment.OwnerId, cancellationToken);

        attachment.Remove(request.Reason, tenant.GetUserId());
        await db.SaveChangesAsync(cancellationToken);
    }
}
