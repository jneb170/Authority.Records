using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Attachments.Commands.UpdateAttachmentDetails;

/// <summary>
/// The attachment through the owner check first (D10: one the user may not see is "not found") and the pseudonym rule (D12: one
/// withheld from the user is refused), then the owner's rules as for an upload (D7), then the version; a removed attachment is
/// refused by the aggregate.
/// </summary>
public sealed class UpdateAttachmentDetailsHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IModificationContext modificationContext,
    IUserLookupService users) : IRequestHandler<UpdateAttachmentDetailsCommand, AttachmentDto>
{
    public async Task<AttachmentDto> Handle(UpdateAttachmentDetailsCommand request, CancellationToken cancellationToken)
    {
        var (attachment, withholding) = await AttachmentReads.LoadAsync(db, currentUser, request.AttachmentId, tracked: true, cancellationToken);
        AttachmentOwnerRules.EnsureMayWrite(currentUser, attachment.OwnerType);
        await AttachmentOwnerRules.EnsureMayChangeAsync(
            db, currentUser, modificationContext, attachment.OwnerType, attachment.OwnerId, cancellationToken);
        if (attachment.Version != request.ExpectedVersion)
            throw new RecordVersionConflictException("attachment");

        attachment.UpdateDetails(
            new AttachmentDetails(request.TypeCode, request.Title, request.Description, AttachmentDetailRules.AsUtc(request.TakenAtUtc)),
            tenant.GetUserId());
        await db.SaveChangesAsync(cancellationToken);

        return (await AttachmentReads.ToDtosAsync(db, currentUser, [attachment], withholding, users, cancellationToken))[0];
    }
}
