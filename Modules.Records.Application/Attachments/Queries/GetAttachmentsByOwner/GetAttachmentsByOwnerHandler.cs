using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Attachments.Queries.GetAttachmentsByOwner;

public sealed class GetAttachmentsByOwnerHandler(IApplicationDbContext db, ICurrentUserContext currentUser, IUserLookupService users)
    : IRequestHandler<GetAttachmentsByOwnerQuery, AttachmentListDto>
{
    public async Task<AttachmentListDto> Handle(GetAttachmentsByOwnerQuery request, CancellationToken cancellationToken)
    {
        // An owner type no attachment can have is a record no one can see (AgencyRecordAccess answers false), so "not found".
        await AgencyRecordAccess.EnsureCanAccessOwnerAsync(db, request.OwnerType, request.OwnerId, cancellationToken);

        var attachments = await AttachmentReads.Visible(db, request.IncludeRemoved).AsNoTracking()
            .Where(a => a.OwnerType == request.OwnerType && a.OwnerId == request.OwnerId)
            .OrderBy(a => a.Sequence)
            .ToListAsync(cancellationToken);
        // Decided for an empty list too: the upload dialog warns before a first file that it would be withheld (A1). A file that
        // may name a protected victim on a report is listed as withheld, never left out: the list says it is there (D12 a).
        // A protected victim's name's files are left out instead (D12 b): a withheld row there would mark the person.
        var withholding = await AttachmentWithholding.ForOwnersAsync(db, currentUser, [(request.OwnerType, request.OwnerId)], cancellationToken);
        return new AttachmentListDto(
            await AttachmentReads.ToDtosAsync(
                db, currentUser, attachments.Where(a => !withholding.LeavesOut(a)).ToList(), withholding, users, cancellationToken),
            withholding.WithholdsNewFile(request.OwnerType, request.OwnerId));
    }
}
