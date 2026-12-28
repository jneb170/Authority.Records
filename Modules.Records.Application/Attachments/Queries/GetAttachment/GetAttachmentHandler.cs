using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Attachments.Queries.GetAttachment;

public sealed class GetAttachmentHandler(IApplicationDbContext db, ICurrentUserContext currentUser, IUserLookupService users)
    : IRequestHandler<GetAttachmentQuery, AttachmentDto>
{
    public async Task<AttachmentDto> Handle(GetAttachmentQuery request, CancellationToken cancellationToken)
    {
        var (attachment, withholding) = await AttachmentReads.LoadAsync(db, currentUser, request.AttachmentId, tracked: false, cancellationToken);
        return (await AttachmentReads.ToDtosAsync(db, currentUser, [attachment], withholding, users, cancellationToken))[0];
    }
}
