using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Scopes;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Attachments.Commands.UnclearAttachmentOfProtectedNames;

/// <summary>
/// The attachment through the owner check (D10) and the pseudonym rule (D12), then: an owner whose files are cleared, and the
/// caller's <c>records.pseudonym</c> covering the file's incident (the incident itself, or the case's), since a clearance that
/// stands shows the file to everyone and the pseudonym rule alone would not ask it. The aggregate refuses a file not cleared.
/// </summary>
public sealed class UnclearAttachmentOfProtectedNamesHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser) : IRequestHandler<UnclearAttachmentOfProtectedNamesCommand>
{
    public async Task Handle(UnclearAttachmentOfProtectedNamesCommand request, CancellationToken cancellationToken)
    {
        var (attachment, _) = await AttachmentReads.LoadAsync(db, currentUser, request.AttachmentId, tracked: true, cancellationToken);
        if (!AttachmentOwnerTypes.Clearable.Contains(attachment.OwnerType))
            throw new DomainException(Attachment.ClearOwnerCode, Attachment.ClearOwnerMessage(attachment.OwnerType));

        var incidentId = attachment.OwnerType == AttachmentOwnerTypes.Case
            ? await db.Cases.AsNoTracking().ReadToDecide(db.Access).Where(c => c.Id == attachment.OwnerId)
                .Select(c => (Guid?)c.IncidentId).FirstOrDefaultAsync(cancellationToken)
            : attachment.OwnerId;
        if (incidentId is not { } incident
            || !await RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.RecordsPseudonym, RecordTarget.Incident(incident), cancellationToken))
            throw new UnauthorizedAccessException(
                "Withdrawing a file's clearance needs permission to see protected victims' names on its report.");

        attachment.WithdrawClearance(request.Reason, tenant.GetUserId());
        db.ExemptNextSaveFromReviewFreeze(ReviewFreezeExemptions.AttachmentClearing);
        await db.SaveChangesAsync(cancellationToken);
    }
}
