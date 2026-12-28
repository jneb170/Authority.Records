using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Attachments.Commands.ClearAttachmentOfProtectedNames;

/// <summary>
/// The attachment through the owner check (D10) and the pseudonym rule (D12: a file withheld from the caller, whose grant does
/// not cover its report, is refused as every request about it is), then: an owner whose files are cleared, a pseudonym in force
/// to clear it of, no clearance standing already, and the file still as the holder saw it (its version, and the pseudonyms
/// weighed). Each pseudonym in force there is named on the request's audit row, since
/// the holder clearing the file has looked at it with the victim's name known (1.27).
/// </summary>
public sealed class ClearAttachmentOfProtectedNamesHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser) : IRequestHandler<ClearAttachmentOfProtectedNamesCommand>
{
    public async Task Handle(ClearAttachmentOfProtectedNamesCommand request, CancellationToken cancellationToken)
    {
        var (attachment, withholding) = await AttachmentReads.LoadAsync(db, currentUser, request.AttachmentId, tracked: true, cancellationToken);
        if (!AttachmentOwnerTypes.Clearable.Contains(attachment.OwnerType))
            throw new DomainException(Attachment.ClearOwnerCode, Attachment.ClearOwnerMessage(attachment.OwnerType));
        if (attachment.IsRemoved)
            throw new DomainException("attachment.removed", "This attachment has been removed. Restore it before clearing it.");
        if (!withholding.IsUnderPseudonym(attachment))
            throw new DomainException("attachment.clear.nothing",
                "No victim pseudonym withholds this file, so there is nothing to clear.");
        if (!withholding.MayNameProtectedVictim(attachment))
            throw new DomainException("attachment.clear.cleared", "This file has already been cleared since the last pseudonym was recorded.");

        // The holder confirms the file, its title and its description as they read them (D13).
        if (attachment.Version != request.ExpectedVersion)
            throw new RecordVersionConflictException("attachment");
        // The holder weighed the victims known when they looked; one recorded since is not covered (D13).
        var seenUpTo = request.PseudonymsRecordedUpToUtc.Kind == DateTimeKind.Local
            ? request.PseudonymsRecordedUpToUtc.ToUniversalTime()
            : DateTime.SpecifyKind(request.PseudonymsRecordedUpToUtc, DateTimeKind.Utc);
        if (withholding.PseudonymsRecordedUpToUtc(attachment) is not { } latest || latest > seenUpTo)
            throw new DomainException("attachment.clear.changed",
                "A victim pseudonym was recorded on this file's report after you looked at it. Look at the file again before clearing it.");

        withholding.RecordShown(attachment);
        attachment.ClearOfProtectedNames(tenant.GetUserId(), DateTime.UtcNow);
        db.ExemptNextSaveFromReviewFreeze(ReviewFreezeExemptions.AttachmentClearing);
        await db.SaveChangesAsync(cancellationToken);
    }
}
