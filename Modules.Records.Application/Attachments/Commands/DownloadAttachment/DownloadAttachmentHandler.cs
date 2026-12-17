using MediatR;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Printing;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Attachments.Commands.DownloadAttachment;

public sealed class DownloadAttachmentHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyTimeZoneProvider timeZones,
    IRecordFileStore store,
    AttachmentIntegrityAlarm alarm,
    ILogger<DownloadAttachmentHandler> logger) : IRequestHandler<DownloadAttachmentCommand, AttachmentContent>
{
    public async Task<AttachmentContent> Handle(DownloadAttachmentCommand request, CancellationToken cancellationToken)
    {
        var (attachment, withholding) = await AttachmentReads.LoadAsync(db, currentUser, request.AttachmentId, tracked: false, cancellationToken);
        AttachmentServing.EnsureServable(attachment, inline: false, logger);
        var recordNumber = await AttachmentServing.OwnerRecordNumberAsync(db, attachment, cancellationToken);
        // Checked whole before anything is logged (A7): a file that fails is refused with no output on the log.
        var content = await AttachmentServing.OpenVerifiedAsync(store, alarm, attachment, nameof(DownloadAttachmentCommand), cancellationToken);
        try
        {
            var log = new RecordOutputLog(db, tenant, timeZones);
            var reservation = await log.ReserveAsync(cancellationToken);
            // Named by its reference and kind, never its title or original name (typed text that may name a protected victim).
            log.AddDownload(reservation, AuditSubjects.FromOwnerType(attachment.OwnerType), attachment.OwnerId, recordNumber,
                $"{attachment.Reference}, {attachment.FileKind}");
            await db.SaveChangesAsync(cancellationToken);

            withholding.RecordShown(attachment);
            return new AttachmentContent(attachment.Id, attachment.OwnerType, attachment.OwnerId, attachment.Reference, content,
                AttachmentServing.ContentTypeFor(attachment, download: true), attachment.SizeBytes, attachment.Sha256,
                AttachmentServing.DownloadFileName(attachment, recordNumber), reservation.DisplayNumber);
        }
        catch
        {
            await content.DisposeAsync();
            throw;
        }
    }
}
