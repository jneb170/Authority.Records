using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Attachments.Commands.RestoreAttachment;

/// <summary>
/// The attachment through the owner check first (D10; a removed one is seen only by a holder of <c>records.delete</c>) and the
/// pseudonym rule (D12: one withheld from the user is refused), then
/// the owner's rules (D8), then the agency's count: a restore that would put the record over <c>AttachmentMaxPerRecord</c> is
/// refused as an upload would be. The aggregate refuses one that is not removed.
/// </summary>
public sealed class RestoreAttachmentHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IModificationContext modificationContext) : IRequestHandler<RestoreAttachmentCommand>
{
    public async Task Handle(RestoreAttachmentCommand request, CancellationToken cancellationToken)
    {
        var (attachment, _) = await AttachmentReads.LoadAsync(db, currentUser, request.AttachmentId, tracked: true, cancellationToken);
        AttachmentOwnerRules.EnsureMayWrite(currentUser, attachment.OwnerType);
        await AttachmentOwnerRules.EnsureMayChangeAsync(
            db, currentUser, modificationContext, attachment.OwnerType, attachment.OwnerId, cancellationToken);

        if (attachment.IsRemoved)
        {
            var settings = await AttachmentSettings.ReadAsync(db, tenant.GetAgencyId(), cancellationToken);
            var onRecord = await db.Attachments.CountAsync(
                a => a.OwnerType == attachment.OwnerType && a.OwnerId == attachment.OwnerId, cancellationToken);
            if (onRecord >= settings.MaxPerRecord)
                throw new DomainException(AttachmentRefusalCodes.LimitReached,
                    $"This record holds {settings.MaxPerRecord} attachments, the most this agency allows. Remove one before restoring another.");
        }

        attachment.Restore(tenant.GetUserId());
        await db.SaveChangesAsync(cancellationToken);
    }
}
