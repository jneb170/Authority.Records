using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Attachments.Queries.GetAttachmentsByOwner;

public sealed class GetAttachmentsByOwnerHandler(IApplicationDbContext db, IUserLookupService users)
    : IRequestHandler<GetAttachmentsByOwnerQuery, IReadOnlyList<AttachmentDto>>
{
    public async Task<IReadOnlyList<AttachmentDto>> Handle(GetAttachmentsByOwnerQuery request, CancellationToken cancellationToken)
    {
        // An owner type no attachment can have is a record no one can see (AgencyRecordAccess answers false), so "not found".
        await AgencyRecordAccess.EnsureCanAccessOwnerAsync(db, request.OwnerType, request.OwnerId, cancellationToken);

        var attachments = await AttachmentReads.Visible(db, request.IncludeRemoved).AsNoTracking()
            .Where(a => a.OwnerType == request.OwnerType && a.OwnerId == request.OwnerId)
            .OrderBy(a => a.Sequence)
            .ToListAsync(cancellationToken);
        return await AttachmentReads.ToDtosAsync(attachments, users, cancellationToken);
    }
}
