using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Attachments.Queries.GetAttachment;

public sealed class GetAttachmentHandler(IApplicationDbContext db, IUserLookupService users)
    : IRequestHandler<GetAttachmentQuery, AttachmentDto>
{
    public async Task<AttachmentDto> Handle(GetAttachmentQuery request, CancellationToken cancellationToken)
    {
        var attachment = await AttachmentReads.LoadAsync(db, request.AttachmentId, tracked: false, cancellationToken);
        return (await AttachmentReads.ToDtosAsync([attachment], users, cancellationToken))[0];
    }
}
