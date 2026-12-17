using MediatR;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Attachments.Queries.GetAttachmentContent;

public sealed class GetAttachmentContentHandler(
    IApplicationDbContext db,
    ICurrentUserContext currentUser,
    IRecordFileStore store,
    AttachmentIntegrityAlarm alarm,
    ILogger<GetAttachmentContentHandler> logger) : IRequestHandler<GetAttachmentContentQuery, AttachmentContent>
{
    public async Task<AttachmentContent> Handle(GetAttachmentContentQuery request, CancellationToken cancellationToken)
    {
        var (attachment, withholding) = await AttachmentReads.LoadAsync(db, currentUser, request.AttachmentId, tracked: false, cancellationToken);
        AttachmentServing.EnsureServable(attachment, inline: true, logger);
        var content = await AttachmentServing.OpenVerifiedAsync(store, alarm, attachment, nameof(GetAttachmentContentQuery), cancellationToken);
        withholding.RecordShown(attachment);
        return new AttachmentContent(attachment.Id, attachment.OwnerType, attachment.OwnerId, attachment.Reference, content,
            AttachmentServing.ContentTypeFor(attachment, download: false), attachment.SizeBytes, attachment.Sha256,
            FileName: null, OutputNumber: null);
    }
}
