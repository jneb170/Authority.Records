using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>A file a packet lists, with the file itself where the agency still holds it.</summary>
/// <param name="Row">The row, as the reader may see it.</param>
/// <param name="File">The attachment, removed or not; null when it is no longer held at all.</param>
/// <param name="Withheld">The reader may not see the file: the row says so in place of what it was called.</param>
internal sealed record FilingPacketFile(FilingPacketAttachment Row, Attachment? File, bool Withheld);

/// <summary>
/// The files of a filing packet (roadmap 1.8, D26): the index a packet is built with, and what a reader is shown of it.
/// <para>
/// A stored packet is the record of what was disclosed, so it holds every file as it was called when it was sent, whoever sent
/// it. Each time it is handed out, a file that may name a protected victim (<see cref="AttachmentWithholding"/>, D12) is
/// replaced for a reader without <c>records.pseudonym</c> over the report by its reference, type and date, and the copy says
/// so on its cover; a holder shown one has each pseudonym in force named on the request's row.
/// </para>
/// </summary>
internal static class FilingPacketFiles
{
    /// <summary>What a row says of a file whose row and bytes are gone (a court order's, or a retention rule's).</summary>
    public const string NoLongerHeld = "No longer held";

    /// <summary>
    /// The index as a packet is built with it: every file on the case, its incident and the arrests the filing sends now, the report's first, each with
    /// whether this disclosure sends it (new, or changed since it was sent) or an earlier one did.
    /// </summary>
    /// <param name="disclosure">The disclosure being sent; null for a draft's preview, where nothing was sent before.</param>
    /// <param name="sending">The files this disclosure sends.</param>
    /// <param name="onCase">Every file on the case, its incident and the arrests the filing sends.</param>
    public static async Task<IReadOnlyList<FilingPacketAttachment>> IndexAsync(
        IApplicationDbContext db, Guid agencyId, CaseFiling filing, CaseFilingDisclosure? disclosure,
        IReadOnlyList<DisclosableAttachment> sending, IReadOnlyList<DisclosableAttachment> onCase,
        Func<Guid?, string> userName, Func<DateTime, string> local, CancellationToken cancellationToken)
    {
        var labels = await AttachmentIndex.TypeLabelsAsync(db, agencyId, onCase.Select(f => f.File.TypeCode), cancellationToken);
        var sent = sending.Select(f => f.File.Id).ToHashSet();
        var arrestNames = NamesInZip(onCase.Select(f => f.Arrest).OfType<DisclosableArrest>());
        return onCase.Select(f =>
        {
            var file = f.File;
            // Each arrest numbers its files from ARR-A1, and a packet can hold two arrests'.
            var (reference, name) = f.Arrest is { } arrest
                ? ($"{arrest.Number} {file.Reference}".Trim(), $"{arrestNames[arrest.Id]}-{file.Reference}")
                : (file.Reference, file.Reference);
            var earlier = filing.DisclosedItems
                .Where(i => i.ItemType == CaseFilings.AttachmentItem && i.ItemId == file.Id
                            && (disclosure is null || i.DisclosureNumber < disclosure.Number))
                .Max(i => (int?)i.DisclosureNumber);
            return new FilingPacketAttachment(
                file.Id,
                file.OwnerType,
                reference,
                file.TypeCode is { } code ? labels.GetValueOrDefault(code, code) : AttachmentIndex.NoType,
                file.Title,
                RecordFileKinds.Describe(file.ContentType, file.FileKind),
                AttachmentIndex.Size(file.SizeBytes),
                file.SizeBytes,
                file.Sha256,
                userName(file.CreatedBy),
                local(file.CreatedAt),
                (earlier, sent.Contains(file.Id)) switch
                {
                    (null, _) => "New",
                    ({ } n, true) => $"Changed since disclosure {n}",
                    ({ } n, false) => $"Sent with disclosure {n}",
                },
                sent.Contains(file.Id),
                $"{name}.{RecordFileKinds.DownloadExtension(file.ContentType) ?? "bin"}",
                Arrest: f.Arrest is { } on ? new FilingPacketArrestRef(on.Id, on.Number) : null);
        }).ToList();
    }

    /// <summary>
    /// What each arrest is called in the names of its files: its number, as far as a file name can hold it. An agency types the number, so two can be
    /// the same, or come to the same: then every one also has its record number.
    /// </summary>
    internal static IReadOnlyDictionary<Guid, string> NamesInZip(IEnumerable<DisclosableArrest> arrests)
    {
        var named = arrests.DistinctBy(a => a.Id).Select(a => (Arrest: a, Name: FilingPacket.InFileName(a.Number, "arrest"))).ToList();
        var isEnough = named.DistinctBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Count() == named.Count;
        return named.ToDictionary(a => a.Arrest.Id, a => isEnough ? a.Name : $"{a.Name}-{a.Arrest.RecordNumber}");
    }

    /// <summary>
    /// The packet as <paramref name="user"/> may be handed it, with the files it lists. Decided on the files and the arrests as they are now,
    /// whatever the packet says of them: a pseudonym recorded since the packet was sent withholds at once, and a file the agency no longer
    /// holds is not named. A clearance (D13) was given to the file as it is called now, so it shows a file under its present
    /// title only: what the packet called it before may name the victim.
    /// </summary>
    public static async Task<(FilingPacket Packet, IReadOnlyList<FilingPacketFile> Files)> ForReaderAsync(
        IApplicationDbContext db, ICurrentUserContext user, Case caseRecord, CaseFiling filing, FilingPacket packet, CancellationToken cancellationToken)
    {
        packet = await FilingPacketArrests.ForReaderAsync(db, user, caseRecord, filing, packet, cancellationToken);
        if (packet.Attachments is not { Count: > 0 } rows)
            return (packet, []);

        var ids = rows.Select(r => r.Id).ToList();
        // Removed ones too: the packet lists what was sent, and the pseudonym rule holds for a removed file as for any other.
        var held = await db.Attachments.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(a => ids.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, cancellationToken);
        var withholding = await AttachmentWithholding.ForOwnersAsync(
            db, user,
            [
                (AttachmentOwnerTypes.Incident, caseRecord.IncidentId), (AttachmentOwnerTypes.Case, caseRecord.Id),
                .. rows.Select(r => r.Arrest?.Id).OfType<Guid>().Distinct().Select(id => (AttachmentOwnerTypes.Arrest, id)),
            ], cancellationToken);

        var files = rows.Select(row =>
        {
            if (!held.TryGetValue(row.Id, out var file))
                return new FilingPacketFile(row.Without(NoLongerHeld), null, Withheld: true);
            var isAsCleared = string.Equals(row.Title, file.Title, StringComparison.Ordinal);
            if (withholding.Withholds(file, clearanceCounts: isAsCleared))
                return new FilingPacketFile(row.Without(AttachmentIndex.WithheldTitle), file, Withheld: true);
            withholding.RecordShown(file, clearanceCounts: isAsCleared);
            return new FilingPacketFile(row, file, Withheld: false);
        }).ToList();

        var protectedFiles = files.Count(f => f.Withheld && f.File is not null);
        return (packet with
        {
            Attachments = files.Select(f => f.Row).ToList(),
            Notices = protectedFiles == 0 ? packet.Notices : [.. packet.Notices, WithheldNotice(protectedFiles)],
        }, files);
    }

    /// <summary>On the cover of a copy with files withheld, so it is not taken for the copy the prosecutor gets.</summary>
    internal static string WithheldNotice(int count) =>
        (count == 1 ? "1 file is withheld from this copy because it" : $"{count} files are withheld from this copy because they")
        + " may name a protected victim. Somebody who may see protected victims' names must make the copy the prosecutor is given.";
}
