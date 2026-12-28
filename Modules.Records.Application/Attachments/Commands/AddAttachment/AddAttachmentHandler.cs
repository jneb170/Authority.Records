using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Application.Attachments.Commands.AddAttachment;

/// <summary>
/// Roadmap 1.8, "Upload" step 2: the owner check first (D10), so a record the user may not see is "not found" before anything
/// about it is told; then the record's rules (D6, A9), the agency's count (<c>AttachmentMaxPerRecord</c>), the demo's file space
/// (A4) and the scanner (D18); then the file is stored under its key and the row saved with the next sequence of the agency's
/// attachments on the record, in one save. A save that fails deletes the stored file (D15); two uploads to one record that take
/// the same sequence at once are told apart by the unique index, and the second is tried once more, then refused (409).
/// </summary>
public sealed class AddAttachmentHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IModificationContext modificationContext,
    IRecordFileStore store,
    IAttachmentScanner scanner,
    IUserLookupService users,
    IOptions<DemoRateLimitOptions> demo) : IRequestHandler<AddAttachmentCommand, AttachmentDto>
{
    public async Task<AttachmentDto> Handle(AddAttachmentCommand request, CancellationToken cancellationToken)
    {
        AttachmentOwnerRules.EnsureMayWrite(currentUser, request.OwnerType);
        await AgencyRecordAccess.EnsureCanAccessOwnerAsync(db, request.OwnerType, request.OwnerId, cancellationToken);
        await AttachmentOwnerRules.EnsureMayChangeAsync(db, currentUser, modificationContext, request.OwnerType, request.OwnerId, cancellationToken);

        var settings = await AttachmentSettings.ReadAsync(db, tenant.GetAgencyId(), cancellationToken);
        await EnsureRoomOnRecordAsync(request, settings, cancellationToken);

        var upload = request.Upload;
        await AttachmentDemoSpace.EnsureRoomAsync(db, currentUser, tenant, demo.Value, upload.Length, cancellationToken);

        // The validator refused anything else; asked again from the same answer, so nothing unchecked is ever stored.
        var check = await upload.CheckAsync(settings.FileKinds, cancellationToken);
        if (!check.IsAccepted || !settings.Allows(check.Kind))
            throw new DomainException("attachment.kind", check.IsAccepted
                ? "This agency does not take this kind of file as an attachment."
                : RecordFileTypes.RefusalMessage(check.Refusal, settings.FileKinds));

        var scanStatus = await scanner.ScanAsync(upload.OpenContent(), cancellationToken) switch
        {
            AttachmentScanVerdict.Clean => AttachmentScanStatuses.Clean,
            AttachmentScanVerdict.Failed => AttachmentScanStatuses.Pending,
            AttachmentScanVerdict.Infected => throw new DomainException("attachment.infected",
                "The malware scanner found something in this file, so it was refused. Tell your system administrator."),
            _ => AttachmentScanStatuses.NotScanned,
        };

        var details = new AttachmentDetails(request.TypeCode, request.Title, request.Description, AttachmentDetailRules.AsUtc(request.TakenAtUtc));
        var file = new AttachmentFile(Attachment.CleanFileName(upload.DeclaredFileName), check.ContentType!, upload.Length, upload.Sha256);
        var attachment = await StoreAndSaveAsync(request, settings, details, file, scanStatus, upload, cancellationToken);

        // A user without records.pseudonym may add a file to a report with a pseudonym in force, but it is withheld from them
        // at once (A1): the answer shows it as the list will.
        var withholding = await AttachmentWithholding.ForOwnersAsync(db, currentUser, [(attachment.OwnerType, attachment.OwnerId)], cancellationToken);
        return (await AttachmentReads.ToDtosAsync(db, currentUser, [attachment], withholding, users, cancellationToken))[0];
    }

    /// <summary>The agency's own files on the record (D11), removed ones left out, under <c>AttachmentMaxPerRecord</c>.</summary>
    private async Task EnsureRoomOnRecordAsync(AddAttachmentCommand request, AttachmentSettings settings, CancellationToken cancellationToken)
    {
        var onRecord = await db.Attachments.CountAsync(a => a.OwnerType == request.OwnerType && a.OwnerId == request.OwnerId, cancellationToken);
        if (onRecord >= settings.MaxPerRecord)
            throw new DomainException(AttachmentRefusalCodes.LimitReached,
                $"This record holds {settings.MaxPerRecord} attachments, the most this agency allows. Remove one before adding another.");
    }

    private async Task<Attachment> StoreAndSaveAsync(
        AddAttachmentCommand request, AttachmentSettings settings, AttachmentDetails details, AttachmentFile file, string scanStatus,
        AttachmentUpload upload, CancellationToken cancellationToken)
    {
        string? storedKey = null;
        for (var attempt = 1; ; attempt++)
        {
            Attachment? attachment = null;
            // One try for the whole attempt: on the second, the first's file is already stored, so anything that fails, the
            // sequence's read included, must delete it.
            try
            {
                var sequence = await NextSequenceAsync(request.OwnerType, request.OwnerId, cancellationToken);
                // A merge that retired the name while the file was checked and scanned has moved its files away: a file saved
                // here now would take a number the unmerge needs back (D4, D35). Asked after the number, so the window left is
                // that of one save.
                if (request.OwnerType == AttachmentOwnerTypes.Name && await db.Names.AsNoTracking()
                        .AnyAsync(n => n.Id == request.OwnerId && n.MergedIntoNameId != null, cancellationToken))
                    throw new DomainException("name.merged",
                        "This name was merged into another record while the file was being added. Add it to the surviving record.");
                attachment = new AttachmentFactory().Create(
                    tenant.GetJurisdictionId(), tenant.GetAgencyId(), request.OwnerType, request.OwnerId, sequence,
                    details, file, scanStatus, tenant.GetUserId());
                db.Attachments.Add(attachment);

                // The file before the row (D15): a row never names a file that is not there. The buffered upload is renamed
                // into place (A6); on a second try the stored file moves to the new attachment's key.
                if (storedKey is null)
                    await store.PutAsync(attachment.StorageKey, upload.OpenContent(), cancellationToken);
                else if (!await store.MoveAsync(storedKey, attachment.StorageKey, cancellationToken))
                    throw new InvalidOperationException("The uploaded file was lost before it could be saved. Upload it again.");
                storedKey = attachment.StorageKey;

                await db.SaveChangesAsync(cancellationToken);
                return attachment;
            }
            catch (Exception ex)
            {
                // A unique-key failure on the sequence is another upload to the record that took the same number first.
                var race = false;
                if (attachment is not null && ex is DbUpdateException and not DbUpdateConcurrencyException)
                {
                    try
                    {
                        race = await SequenceTakenByAnotherAsync(attachment, cancellationToken);
                    }
                    catch (Exception)
                    {
                        // The check failed too: the save stays failed, and its file goes with it.
                    }
                }
                if (race && attempt == 1)
                {
                    // Nothing of the failed save stands: start the next with a clean context. The upload that won may have
                    // filled the record, so the count is asked again before the second try.
                    db.DetachAllTracked();
                    try
                    {
                        await EnsureRoomOnRecordAsync(request, settings, cancellationToken);
                    }
                    catch (Exception)
                    {
                        await DeleteStoredAsync(storedKey);
                        throw;
                    }
                    continue;
                }
                await DeleteStoredAsync(storedKey);
                if (race)
                    throw new DbUpdateConcurrencyException(
                        "Someone else added a file to this record at the same moment. Try the upload again.", ex);
                throw;
            }
        }
    }

    /// <summary>
    /// The next number of the agency's attachments on the record, removed ones counted, so a reference ("INC-A3") is never
    /// reused (D4). Another agency's files on the record are not seen (the agency filter) and do not count (D11). On a name,
    /// the numbers a merge gave files that an unmerge took back away count too (D35).
    /// </summary>
    private async Task<int> NextSequenceAsync(string ownerType, Guid ownerId, CancellationToken cancellationToken)
    {
        var highest = await db.Attachments.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(a => a.OwnerType == ownerType && a.OwnerId == ownerId)
            .MaxAsync(a => (int?)a.Sequence, cancellationToken) ?? 0;
        if (ownerType == AttachmentOwnerTypes.Name)
            highest = Math.Max(highest, (await NameAttachmentSequences.SpentOnSurvivorAsync(db, ownerId, everyAgency: false, cancellationToken))
                .Values.DefaultIfEmpty(0).Max());
        return highest + 1;
    }

    private Task<bool> SequenceTakenByAnotherAsync(Attachment attachment, CancellationToken cancellationToken) =>
        db.Attachments.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking()
            .AnyAsync(a => a.OwnerType == attachment.OwnerType && a.OwnerId == attachment.OwnerId
                           && a.Sequence == attachment.Sequence && a.Id != attachment.Id, cancellationToken);

    /// <summary>A file stored for a row that was never saved is deleted (D15): it is CJI no one could reach.</summary>
    private async Task DeleteStoredAsync(string? key)
    {
        if (key is null)
            return;
        try
        {
            await store.DeleteAsync(key, CancellationToken.None);
        }
        catch (Exception)
        {
            // The save's own failure is what the caller must see. A file left behind is found by the stray-file sweep (3b).
        }
    }
}
