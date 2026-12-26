using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// How a stored file is served (roadmap 1.8, "Reads", D16 to D18 with A7), shared by the content view and the download: only a
/// file whose scan has not said otherwise, only a kind the route serves, and only once the whole stored file has hashed to the
/// SHA-256 recorded when it was stored. The stream handed on checks the hash again as it is read (<see cref="Sha256Stream"/>).
/// </summary>
internal static class AttachmentServing
{
    /// <summary>The content types a browser may show inline (D17); every other kind is only downloaded.</summary>
    private static readonly IReadOnlySet<string> InlineContentTypes =
        new HashSet<string>(StringComparer.Ordinal) { "image/jpeg", "image/png", "image/webp", "image/gif" };

    /// <summary>The type a download is sent with for any other kind: nothing for a browser to interpret.</summary>
    private const string OpaqueContentType = "application/octet-stream";

    /// <summary>Whether the content view may show the file inline: JPEG, PNG, WebP or GIF, by its sniffed type.</summary>
    public static bool IsInline(Attachment attachment) => InlineContentTypes.Contains(attachment.ContentType);

    /// <summary>Whether a file may be served at all (D18): only one not scanned, where the host has no scanner, or scanned clean.</summary>
    public static bool IsServable(Attachment attachment) =>
        attachment.ScanStatus is AttachmentScanStatuses.NotScanned or AttachmentScanStatuses.Clean;

    /// <summary>
    /// Refuses a file not to be served, as "not found": one whose scan has not said it is safe (D18: <c>Pending</c> is served
    /// to nobody; only <c>NotScanned</c> and <c>Clean</c> are served), or, for the content view, a kind that is only downloaded.
    /// </summary>
    public static void EnsureServable(Attachment attachment, bool inline, ILogger logger)
    {
        if (!IsServable(attachment))
        {
            logger.LogWarning("Attachment {AttachmentId} was not served: its scan status is {ScanStatus} ({Code}).",
                attachment.Id, attachment.ScanStatus, AttachmentUnavailableException.Code);
            throw new AttachmentUnavailableException(AttachmentUnavailableException.NotScannedClean);
        }
        if (inline && !IsInline(attachment))
            throw new AttachmentUnavailableException(AttachmentUnavailableException.NotInline);
    }

    /// <summary>
    /// Opens the stored file and hashes the whole of it before anything is served (A7). A file that is missing, cannot be read
    /// or does not match its recorded SHA-256 raises the alarm (<see cref="AttachmentIntegrityAlarm"/>) and is refused with
    /// <see cref="AttachmentIntegrityException"/>; otherwise the same stream is handed back from its start, wrapped in the
    /// streaming check, for the caller to dispose. The stream must seek: the bytes served are the bytes hashed, never a second
    /// open of the file that nothing checked before it is sent (a store whose streams cannot seek, 1.6I's object store, compares
    /// its own stored checksum instead, as A7 allows, and is refused here until then).
    /// </summary>
    public static Task<Sha256Stream> OpenVerifiedAsync(
        IRecordFileStore store, AttachmentIntegrityAlarm alarm, Attachment attachment, string requestName, CancellationToken cancellationToken) =>
        OpenVerifiedAsync(ct => store.OpenReadAsync(attachment.StorageKey, ct), alarm, FaultOf(attachment, requestName), cancellationToken);

    /// <param name="fault">What the alarm says of the file if it fails; its problem is filled in here.</param>
    private static async Task<Sha256Stream> OpenVerifiedAsync(
        Func<CancellationToken, Task<Stream?>> open, AttachmentIntegrityAlarm alarm, AttachmentIntegrityFault fault, CancellationToken cancellationToken)
    {
        Stream? content = null;
        try
        {
            content = await open(cancellationToken);
            if (content is null)
                await RefuseAsync(alarm, fault with { Problem = AttachmentFileProblem.Missing }, error: null);
            if (!content!.CanSeek)
                throw new NotSupportedException(
                    "The record file store returned a stream that cannot seek, so the file served could not be the file checked (roadmap 1.8, A7).");

            var actual = await RecordFileHashes.ComputeAsync(content, cancellationToken);
            if (!RecordFileHashes.AreEqual(actual, fault.ExpectedSha256))
                await RefuseAsync(alarm, fault with { Problem = AttachmentFileProblem.Mismatch, ActualSha256 = actual }, error: null);

            content.Position = 0;
            return new Sha256Stream(content, fault.ExpectedSha256);
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or AttachmentIntegrityException or NotSupportedException))
        {
            // There but unreadable (its permissions taken away, a read error): the store's fault, not the caller's, and as
            // much an integrity failure as a missing file.
            if (content is not null)
                await content.DisposeAsync();
            await RefuseAsync(alarm, fault with { Problem = AttachmentFileProblem.Unreadable }, exception);
            throw;
        }
        catch
        {
            if (content is not null)
                await content.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Copies the stored file into an output being put together (the filing packet's ZIP, D26), checked as one that is served is
    /// (<see cref="OpenVerifiedAsync"/>) and again as it is written: a file that fails raises the alarm and refuses the whole output,
    /// of which nothing has been sent.
    /// </summary>
    /// <param name="recordedSha256">The SHA-256 the output says the file has: one that is not the file's own is as much a failure.</param>
    public static async Task CopyIntoAsync(
        Stream output, IRecordFileStore store, AttachmentIntegrityAlarm alarm, Attachment attachment, string? recordedSha256, string requestName,
        CancellationToken cancellationToken)
    {
        if (!RecordFileHashes.AreEqual(attachment.Sha256, recordedSha256))
            await RefuseAsync(
                alarm, FaultOf(attachment, requestName) with { Problem = AttachmentFileProblem.Mismatch, ActualSha256 = recordedSha256 }, error: null);
        await CopyIntoAsync(
            output, ct => store.OpenReadAsync(attachment.StorageKey, ct), alarm, FaultOf(attachment, requestName), attachment.SizeBytes, cancellationToken);
    }

    /// <summary>
    /// Copies a booking photo into the filing packet's ZIP the same way. A photo's hash is recorded nowhere but in the packet, taken of its image when the packet was made.
    /// </summary>
    /// <param name="arrestId">The arrest whose photo the packet sent.</param>
    /// <param name="reference">What the packet calls it, without the arrest's number, which would stay in the log when a court order takes the arrest.</param>
    /// <param name="recordedSha256">The SHA-256 the packet says it has.</param>
    /// <param name="sizeBytes">The size the packet says it has.</param>
    public static Task CopyPhotoIntoAsync(
        Stream output, IMugshotStorageService images, AttachmentIntegrityAlarm alarm, Mugshot photo, Guid arrestId, string reference, string recordedSha256,
        long sizeBytes, string requestName, CancellationToken cancellationToken) =>
        CopyIntoAsync(
            output, ct => images.OpenReadAsync(photo.StoragePath, ct), alarm,
            new AttachmentIntegrityFault(
                photo.Id, AttachmentOwnerTypes.Arrest, arrestId, reference, recordedSha256, AttachmentFileProblem.Missing, ActualSha256: null, requestName, IsPhoto: true),
            sizeBytes, cancellationToken);

    private static async Task CopyIntoAsync(
        Stream output, Func<CancellationToken, Task<Stream?>> open, AttachmentIntegrityAlarm alarm, AttachmentIntegrityFault fault, long sizeBytes,
        CancellationToken cancellationToken)
    {
        await using var content = await OpenVerifiedAsync(open, alarm, fault, cancellationToken);
        try
        {
            await content.CopyVerifiedAsync(output, sizeBytes, cancellationToken);
        }
        catch (RecordFileIntegrityException mismatch)
        {
            await RefuseAsync(alarm, fault with { Problem = AttachmentFileProblem.Mismatch, ActualSha256 = mismatch.ActualSha256 }, mismatch);
        }
    }

    /// <summary>
    /// The type the file is sent with: its sniffed type for the content view and for a download of an image a browser may
    /// show; <c>application/octet-stream</c> for a download of anything else (D17).
    /// </summary>
    public static string ContentTypeFor(Attachment attachment, bool download) =>
        !download || IsInline(attachment) ? attachment.ContentType : OpaqueContentType;

    /// <summary>
    /// The name a download is saved under (D17, A10): its reference and its record's number, with the extension of its sniffed
    /// kind, "INC-A3-123.pdf", never the original file name (typed on the uploader's device, where a protected name is most
    /// likely written, and a header-injection risk). The record number is the system's, digits only; a case has its
    /// incident's. Without one (a case whose row is not readable), the reference alone.
    /// </summary>
    public static string DownloadFileName(Attachment attachment, long? recordNumber)
    {
        var extension = RecordFileKinds.DownloadExtension(attachment.ContentType) ?? "bin";
        return recordNumber is { } number ? $"{attachment.Reference}-{number}.{extension}" : $"{attachment.Reference}.{extension}";
    }

    /// <summary>
    /// The record number of the record the file is on, as the caller sees it (the owner check passed): an incident's, arrest's
    /// or citation's own, deleted ones included for a caller who may see them; a case's incident's, from the case row the case
    /// page shows; a name's, location's, property item's or vehicle's own (PR 4c). Null when it cannot be read.
    /// </summary>
    public static Task<long?> OwnerRecordNumberAsync(IApplicationDbContext db, Attachment attachment, CancellationToken cancellationToken)
    {
        var id = attachment.OwnerId;
        return attachment.OwnerType switch
        {
            AttachmentOwnerTypes.Incident => db.Incidents.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(i => i.Id == id).Select(i => (long?)i.RecordNumber).FirstOrDefaultAsync(cancellationToken),
            AttachmentOwnerTypes.Arrest => db.Arrests.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(a => a.Id == id).Select(a => (long?)a.RecordNumber).FirstOrDefaultAsync(cancellationToken),
            AttachmentOwnerTypes.Citation => db.Citations.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(c => c.Id == id).Select(c => (long?)c.RecordNumber).FirstOrDefaultAsync(cancellationToken),
            AttachmentOwnerTypes.Case => db.CaseReadModels.AsNoTracking().WhereVisibleTo(db.Access)
                .Where(c => c.Id == id).Select(c => (long?)c.IncidentRecordNumber).FirstOrDefaultAsync(cancellationToken),
            // An index record by its own number, never by a person's name (D17).
            AttachmentOwnerTypes.Name => db.Names.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(n => n.Id == id).Select(n => (long?)n.RecordNumber).FirstOrDefaultAsync(cancellationToken),
            AttachmentOwnerTypes.Location => db.Locations.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(l => l.Id == id).Select(l => (long?)l.RecordNumber).FirstOrDefaultAsync(cancellationToken),
            AttachmentOwnerTypes.Property => db.PropertyItems.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(p => p.Id == id).Select(p => (long?)p.RecordNumber).FirstOrDefaultAsync(cancellationToken),
            AttachmentOwnerTypes.Vehicle => db.Vehicles.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(v => v.Id == id).Select(v => (long?)v.RecordNumber).FirstOrDefaultAsync(cancellationToken),
            _ => Task.FromResult<long?>(null),
        };
    }

    private static AttachmentIntegrityFault FaultOf(Attachment attachment, string requestName) => new(
        attachment.Id, attachment.OwnerType, attachment.OwnerId, attachment.Reference, attachment.Sha256, AttachmentFileProblem.Missing, ActualSha256: null, requestName);

    private static async Task RefuseAsync(AttachmentIntegrityAlarm alarm, AttachmentIntegrityFault fault, Exception? error)
    {
        await alarm.RaiseAsync(fault, error);
        throw new AttachmentIntegrityException();
    }
}

/// <summary>
/// A stored file being served (roadmap 1.8): its bytes, checked against <see cref="Sha256"/> as they are read, and what the
/// response says of it (D17). The caller owns <see cref="Content"/> and must dispose it; disposing this disposes it, which is
/// how a read refused after the file was opened (its audit row could not be written, roadmap 1.4) releases it. Its audit row
/// names the file and the record it is on, so "who downloaded a file of this record" can be answered (D21, D23).
/// </summary>
/// <param name="Reference">The file's reference ("INC-A3"), for the alarm the endpoint raises when the streaming check fails.</param>
/// <param name="Content">The stored file from its start, checked again against <paramref name="Sha256"/> as it is read; send it with
/// <see cref="Sha256Stream.CopyVerifiedAsync"/>, which checks the bytes before the last of them leave.</param>
/// <param name="ContentType">The type to send: the sniffed one, or <c>application/octet-stream</c> for a download of a kind a browser does not show.</param>
/// <param name="Length">The file's size in bytes, as recorded with its hash.</param>
/// <param name="FileName">For a download, the name it is saved under ("INC-A3-123.pdf"); null for the content view, which is shown inline.</param>
/// <param name="OutputNumber">For a download, its number on the output log ("P-2026-000047"); null for the content view.</param>
public sealed record AttachmentContent(
    Guid AttachmentId, string OwnerType, Guid OwnerId, string Reference,
    Sha256Stream Content, string ContentType, long Length, string Sha256, string? FileName, string? OutputNumber)
    : IAuditSubjects, IDisposable, IAsyncDisposable
{
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        [AuditSubject.ById(AuditSubjects.Attachment, AttachmentId), AuditSubject.ById(AuditSubjects.FromOwnerType(OwnerType), OwnerId)];

    public void Dispose() => Content.Dispose();

    public ValueTask DisposeAsync() => Content.DisposeAsync();
}
