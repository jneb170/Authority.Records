using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>A file a packet lists, with the file itself where the agency still holds it.</summary>
/// <param name="Row">The row, as the reader may see it.</param>
/// <param name="File">The attachment, removed or not; null when it is no longer held at all.</param>
/// <param name="Withheld">The reader may not see the file: the row says so in place of what it was called.</param>
/// <param name="Photo">The booking photo, where the row is one's and it is on its arrest still; null when it was taken off, which destroys its image.</param>
internal sealed record FilingPacketFile(FilingPacketAttachment Row, Attachment? File, bool Withheld, Mugshot? Photo = null);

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
    /// The index as a packet is built with it: every file on the case, its incident and the records the filing sends now, the report's first, then the arrests' booking photos, each with
    /// whether this disclosure sends it (new, or changed since it was sent) or an earlier one did.
    /// </summary>
    /// <param name="disclosure">The disclosure being sent; null for a draft's preview, where nothing was sent before.</param>
    /// <param name="sending">What this disclosure sends.</param>
    /// <param name="onCase">Everything the filing sends as it is now, its photos with their images read.</param>
    public static async Task<IReadOnlyList<FilingPacketAttachment>> IndexAsync(
        IApplicationDbContext db, Guid agencyId, CaseFiling filing, CaseFilingDisclosure? disclosure,
        CaseDisclosableSet sending, CaseDisclosableSet onCase,
        Func<Guid?, string> userName, Func<DateTime, string> local, CancellationToken cancellationToken)
    {
        var labels = await AttachmentIndex.TypeLabelsAsync(db, agencyId, onCase.Files.Select(f => f.File.TypeCode), cancellationToken);
        var sent = sending.Files.Select(f => f.File.Id).Concat(sending.Photos.Select(p => p.Id)).ToHashSet();
        var names = NamesInZip(onCase.Files.Select(f => f.Record).Concat(onCase.Photos.Select(p => p.Record)).OfType<DisclosableRecord>());
        // Each record numbers its files from A1, and a packet can hold those of several.
        (string Reference, string Name) Called(DisclosableRecord? on, string reference) => on is null
            ? (reference, reference)
            : ($"{(on.Kind == FilingRecordKinds.Property ? FilingRecordKinds.Title(on.Kind, on.Number) : on.Number)} {reference}".Trim(), $"{names[on.Id]}-{reference}");
        string Status(string itemType, Guid id) => (Earlier(itemType, id), sent.Contains(id)) switch
        {
            (null, _) => "New",
            ({ } n, true) => $"Changed since disclosure {n}",
            ({ } n, false) => $"Sent with disclosure {n}",
        };
        int? Earlier(string itemType, Guid id) => filing.DisclosedItems
            .Where(i => i.ItemType == itemType && i.ItemId == id && (disclosure is null || i.DisclosureNumber < disclosure.Number))
            .Max(i => (int?)i.DisclosureNumber);
        static FilingPacketRecordRef? On(DisclosableRecord? record) => record is null ? null : new FilingPacketRecordRef(record.Id, record.Kind, record.Number);

        return
        [
            .. onCase.Files.Select(f =>
            {
                var file = f.File;
                var (reference, name) = Called(f.Record, file.Reference);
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
                    Status(CaseFilings.AttachmentItem, file.Id),
                    sent.Contains(file.Id),
                    $"{name}.{RecordFileKinds.DownloadExtension(file.ContentType) ?? "bin"}",
                    Record: On(f.Record));
            }),
            // Never by the name of the file it was added from, which can say anybody's.
            .. onCase.Photos.Select(p =>
            {
                var (reference, name) = Called(p.Record, p.Reference);
                return new FilingPacketAttachment(
                    p.Id, p.Record.Kind, reference, PhotoType, $"Taken {local(p.TakenAtUtc)}", RecordFileKinds.Describe(p.ContentType, null),
                    AttachmentIndex.Size(p.SizeBytes), p.SizeBytes, p.Sha256, userName(p.AddedBy), local(p.AddedAtUtc),
                    Status(CaseFilings.PhotoItem, p.Id), sent.Contains(p.Id), $"{name}.{RecordFileKinds.DownloadExtension(p.ContentType) ?? "bin"}",
                    Record: On(p.Record), IsPhoto: true);
            }),
        ];
    }

    private const string PhotoType = "Booking photo";

    /// <summary>
    /// What each record is called in the names of its files: its number, as far as a file name can hold it, or "item-3". An agency types the number of an arrest or a
    /// citation, so two can be the same, or come to the same: then every one of that kind also has its record number. The files' own references tell the kinds apart.
    /// </summary>
    internal static IReadOnlyDictionary<Guid, string> NamesInZip(IEnumerable<DisclosableRecord> records) => records.DistinctBy(r => r.Id).GroupBy(r => r.Kind)
        .SelectMany(kind =>
        {
            var named = kind.Select(r => (Record: r, Name: r.Kind == FilingRecordKinds.Property
                ? $"item-{r.Number}" : FilingPacket.InFileName(r.Number, FilingRecordKinds.Word(r.Kind)))).ToList();
            var isEnough = named.DistinctBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Count() == named.Count;
            return named.Select(r => (r.Record.Id, Name: isEnough ? r.Name : $"{r.Name}-{r.Record.RecordNumber}"));
        }).ToDictionary(r => r.Id, r => r.Name);

    /// <summary>
    /// The packet as <paramref name="user"/> may be handed it, with the files it lists. Decided on the files and the records as they are now,
    /// whatever the packet says of them: a pseudonym recorded since the packet was sent withholds at once, and a file the agency no longer
    /// holds is not named. A clearance (D13) was given to the file as it is called now, so it shows a file under its present
    /// title only: what the packet called it before may name the victim.
    /// </summary>
    public static async Task<(FilingPacket Packet, IReadOnlyList<FilingPacketFile> Files)> ForReaderAsync(
        IApplicationDbContext db, ICurrentUserContext user, Case caseRecord, CaseFiling filing, FilingPacket packet, CancellationToken cancellationToken)
    {
        packet = await FilingPacketRecords.ForReaderAsync(db, user, caseRecord, filing, packet, cancellationToken);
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
                .. rows.Select(r => r.Record).OfType<FilingPacketRecordRef>().Distinct().Select(r => (r.Kind, r.Id)),
            ], cancellationToken);
        var photos = await PhotosAsync(db, user, rows, cancellationToken);
        var closedItems = await FilingRecords.ItemsClosedToAsync(
            db, rows.Select(r => r.Record).OfType<FilingPacketRecordRef>().Where(r => r.Kind == FilingRecordKinds.Property).Select(r => r.Id).ToHashSet(), cancellationToken);

        var files = rows.Select(row =>
        {
            if (row.IsPhoto)
                return !photos.TryGetValue(row.Id, out var photo) ? new FilingPacketFile(row, null, Withheld: false)
                    : photo.Photo is null ? new FilingPacketFile(row.Without(NoLongerHeld), null, Withheld: true)
                    : new FilingPacketFile(photo.IsOfVictim ? row.Without(AttachmentIndex.WithheldTitle) : row, null, photo.IsOfVictim, photo.Photo);
            if (!held.TryGetValue(row.Id, out var file) || (row.Record is { } on && closedItems.Contains(on.Id)))
                return new FilingPacketFile(row.Without(NoLongerHeld), null, Withheld: true);
            var isAsCleared = string.Equals(row.Title, file.Title, StringComparison.Ordinal);
            if (withholding.Withholds(file, clearanceCounts: isAsCleared))
                return new FilingPacketFile(row.Without(AttachmentIndex.WithheldTitle), file, Withheld: true);
            withholding.RecordShown(file, clearanceCounts: isAsCleared);
            return new FilingPacketFile(row, file, Withheld: false);
        }).ToList();

        var protectedFiles = files.Count(f => f.Withheld && (f.File is not null || f.Photo is not null));
        return (packet with
        {
            Attachments = files.Select(f => f.Row).ToList(),
            Notices = protectedFiles == 0 ? packet.Notices : [.. packet.Notices, WithheldNotice(protectedFiles)],
        }, files);
    }

    /// <summary>
    /// The booking photos among <paramref name="rows"/> as the reader may have them; one that was taken off its arrest is not here. One that is on an arrest a court closed
    /// too is closed with it to whoever may not open that one, whatever else it is on (3.3 D18): no photo. One of a protected victim is withheld from
    /// whoever may not see their name, as the arrest's own page withholds it.
    /// </summary>
    private static async Task<IReadOnlyDictionary<Guid, (Mugshot? Photo, bool IsOfVictim)>> PhotosAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyList<FilingPacketAttachment> rows, CancellationToken cancellationToken)
    {
        var arrestOf = rows.Where(r => r.IsPhoto && r.Record is not null).ToDictionary(r => r.Id, r => r.Record!.Id);
        if (arrestOf.Count == 0)
            return new Dictionary<Guid, (Mugshot?, bool)>();
        var (ids, arrests) = (arrestOf.Keys.ToList(), arrestOf.Values.Distinct().ToList());
        var links = await db.MugshotLinks.AsNoTracking().Where(l => l.OwnerType == MugshotOwnerTypes.Arrest && ids.Contains(l.MugshotId))
            .Select(l => new { l.MugshotId, l.OwnerId }).ToListAsync(cancellationToken);
        var held = links.Where(l => arrestOf[l.MugshotId] == l.OwnerId).Select(l => l.MugshotId).ToList();
        var photos = await db.Mugshots.AsNoTracking().Where(m => held.Contains(m.Id)).ToListAsync(cancellationToken);

        var victimOf = await ArrestedVictimsAsync(db, user, arrests, cancellationToken);
        var closedTo = new HashSet<Guid>();
        foreach (var (id, closed) in await FilingRecords.ClosedPhotosAsync(db, ids, cancellationToken))
            foreach (var arrest in closed)
                if (!await AgencyRecordAccess.CanAccessOwnerAsync(db, AttachmentOwnerTypes.Arrest, arrest, cancellationToken))
                    closedTo.Add(id);
        var result = closedTo.ToDictionary(id => id, _ => ((Mugshot?)null, false));
        foreach (var photo in photos.Where(p => !closedTo.Contains(p.Id)))
        {
            // One of a victim that is shown is named on the request's audit row, as a file of theirs is.
            result.Add(photo.Id, (photo, victimOf(arrestOf[photo.Id], true) is { Hide: true }));
        }
        return result;
    }

    /// <summary>
    /// Whether the person on one of <paramref name="arrests"/> is a protected victim on a report of that arrest, and hidden from <paramref name="user"/>: what decides
    /// whether they are given its booking photos. Asked with true where the photo is shown to them, which the request's audit row then says.
    /// </summary>
    internal static async Task<Func<Guid, bool, ScreenSubstitution.Shown?>> ArrestedVictimsAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyCollection<Guid> arrests, CancellationToken cancellationToken)
    {
        if (arrests.Count == 0)
            return (_, _) => null;
        var people = await db.Arrests.AsNoTracking().ReadToDecide(db.Access).Where(a => arrests.Contains(a.Id) && a.NameId != null)
            .ToDictionaryAsync(a => a.Id, a => a.NameId, cancellationToken);
        var incidents = await PrintPseudonyms.IncidentsOfArrestsAsync(db, arrests, cancellationToken);
        var screens = await ScreenPseudonyms.LoadAsync(db, user, incidents.Values.SelectMany(i => i).Cast<Guid?>(), cancellationToken, asking: people.Values);
        return (arrest, isShown) =>
        {
            var screen = screens.For(incidents.GetValueOrDefault(arrest, []).Cast<Guid?>());
            return isShown ? screen.Person(people.GetValueOrDefault(arrest)) : screen.PersonWithoutReveal(people.GetValueOrDefault(arrest));
        };
    }

    /// <summary>On the cover of a copy with files withheld, so it is not taken for the copy the prosecutor gets.</summary>
    internal static string WithheldNotice(int count) =>
        (count == 1 ? "1 file is withheld from this copy because it" : $"{count} files are withheld from this copy because they")
        + " may name a protected victim. Somebody who may see protected victims' names must make the copy the prosecutor is given.";
}
