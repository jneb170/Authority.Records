using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>An arrest, a citation or an item of the report whose narratives, files and photos a filing sends (the owner's rulings of 26 December 2026).</summary>
/// <param name="Kind">One of <see cref="FilingRecordKinds"/>.</param>
/// <param name="Number">The arrest's or the citation's number, or the item's on the report.</param>
/// <param name="PersonNameId">Who was arrested or cited; null for an item, and where nobody is named.</param>
public sealed record DisclosableRecord(Guid Id, string Kind, string Number, long RecordNumber, Guid? PersonNameId)
{
    /// <summary>Where the arrest or the citation was; null for an item.</summary>
    internal Guid? LocationId { get; init; }

    /// <summary>When the arrest or the citation was entered.</summary>
    internal DateTime AddedAtUtc { get; init; }

    /// <summary>When it happened; null where only the time on the clock is known.</summary>
    internal DateTime? HappenedAtUtc { get; init; }

    /// <summary>An arrest or a citation as a disclosure records it (<see cref="CaseFilings.ArrestItem"/>, <see cref="CaseFilings.CitationItem"/>): that the packet lists it.</summary>
    internal CaseDisclosedItemRef Ref => new(Kind == FilingRecordKinds.Citation ? CaseFilings.CitationItem : CaseFilings.ArrestItem, Id, CaseDisclosableItems.RecordFingerprint(Id));

    /// <summary>Whether a packet that the prosecutor on <paramref name="filing"/> has lists it.</summary>
    internal bool IsSentOn(CaseFiling filing) => filing.LastDisclosureOf(Ref.ItemType, Id, Ref.Fingerprint) is { Unchanged: true };
}

/// <summary>A narrative on the case's incident (the report or a supplement) or on a record a filing sends, as it is now.</summary>
public sealed record DisclosableNarrative(
    Guid Id,
    long RecordNumber,
    string Title,
    string Content,
    DateTime WrittenAtUtc,
    Guid AuthorUserId,
    DateTime? LastChangedAtUtc,
    string Fingerprint)
{
    /// <summary>The arrest or the citation it is on; null for the report's.</summary>
    public DisclosableRecord? Record { get; init; }

    /// <summary>
    /// The fingerprint of the text as recorded, where <see cref="Title"/> or <see cref="Content"/> has details of somebody protected on another
    /// report replaced (<c>FilingRecords</c>); null where it goes as recorded. A prosecutor who was sent the whole text before has nothing new to
    /// receive, and one who was sent it with details replaced is offered it again once they no longer are.
    /// </summary>
    public string? WholeFingerprint { get; init; }

    /// <summary>
    /// The prosecutor on the filing this was read for was last sent the same text with fewer details replaced (<c>FilingRecords</c>): somebody was
    /// protected since. It holds though the narrative was given another kind, or an affidavit was sworn to, since.
    /// </summary>
    internal bool SaysNothingNew { get; init; }

    /// <summary>
    /// What kind of narrative it is (post-MVP item 12): the item of the agency's list and what the list calls it now; null for one
    /// with none. A packet heads the narrative with it, and a narrative given another kind since it was sent is sent again, unless
    /// it <see cref="SaysNothingNew"/>.
    /// </summary>
    public Guid? KindId { get; init; }

    /// <inheritdoc cref="KindId"/>
    public string? Kind { get; init; }

    /// <summary>
    /// Whether an arrest's affidavit was sworn to (one of <see cref="Arrests.Affidavits.AffidavitLines.States"/>), which a packet says in the kind's
    /// place; null for any other narrative. One sworn to since it was sent is sent again, as one given another kind is.
    /// </summary>
    internal string? Affidavit { get; init; }

    /// <summary>The title a packet gives it.</summary>
    internal string PacketTitle => string.IsNullOrWhiteSpace(Title) ? "Narrative" : Title;

    /// <summary>Whether the prosecutor on <paramref name="filing"/> has all that it says.</summary>
    internal bool IsSentOn(CaseFiling filing) => SaysNothingNew
        || new[] { Fingerprint, WholeFingerprint }.OfType<string>()
            .Any(f => filing.LastDisclosureOf(CaseFilings.NarrativeItem, Id, f) is { Unchanged: true });
}

/// <summary>An activity-log entry on the case, struck or not, as it is now.</summary>
public sealed record DisclosableActivity(CaseActivity Entry, string Fingerprint);

/// <summary>A file on the case, its incident or a record a filing sends, not removed, as it is now (roadmap 1.8, D26).</summary>
public sealed record DisclosableAttachment(Attachment File, string Fingerprint)
{
    /// <summary>The arrest, the citation or the item it is on; null for the case's and the report's.</summary>
    public DisclosableRecord? Record { get; init; }

    /// <summary>Whether the prosecutor on <paramref name="filing"/> has it as it is now.</summary>
    internal bool IsSentOn(CaseFiling filing) => filing.LastDisclosureOf(CaseFilings.AttachmentItem, File.Id, Fingerprint) is { Unchanged: true };
}

/// <summary>
/// A booking photo of an arrest a filing sends (the owner's ruling of 26 December 2026). Its image never changes: a new one is another photo, so it is
/// new to a prosecutor or it is not.
/// </summary>
/// <param name="TakenAtUtc">When it was taken, as whoever added it recorded.</param>
public sealed record DisclosablePhoto(
    Guid Id, string ContentType, string StoragePath, Guid AddedBy, DateTime AddedAtUtc, DateTime TakenAtUtc, DisclosableRecord Record)
{
    /// <summary>Taken of the stored image when a packet is built (<see cref="CaseDisclosableSet.WithImagesReadAsync"/>): none is recorded with a photo.</summary>
    public string? Sha256 { get; init; }

    public long SizeBytes { get; init; }

    /// <summary>"PHOTO-3F9A21": from its id, so that it is the same in every packet, whatever photos were added or taken off since.</summary>
    internal string Reference => ReferenceOf(Id);

    internal static string ReferenceOf(Guid photoId) => $"PHOTO-{photoId.ToString("N")[^6..].ToUpperInvariant()}";

    internal string Fingerprint => CaseDisclosableItems.PhotoFingerprint(Id);

    internal bool IsSentOn(CaseFiling filing) => filing.LastDisclosureOf(CaseFilings.PhotoItem, Id, Fingerprint) is { Unchanged: true };
}

/// <summary>
/// What on a case falls under the duty to disclose and the RMS holds: the narratives on the incident,
/// every activity-log entry, struck ones included (there is no private stash), and the files on the case
/// and on its incident (roadmap 1.8, D26). A filing sends the report's arrests and citations, and the narratives, files and booking photos of those and of its property, besides
/// (<see cref="With"/>). Each carries a fingerprint of its content so a later edit or
/// strike, or a file's new title or type, shows the item as changed since it was sent.
/// </summary>
/// <remarks>
/// It holds every file, one that may name a protected victim included: such a file is disclosed like the rest, and
/// whoever shows the set decides what its reader may see of it (<see cref="Attachments.AttachmentWithholding"/>).
/// </remarks>
public sealed record CaseDisclosableSet(
    IReadOnlyList<DisclosableNarrative> Narratives, IReadOnlyList<DisclosableActivity> Activities, IReadOnlyList<DisclosableAttachment> Files)
{
    public int Count => Narratives.Count + Activities.Count + Files.Count + Photos.Count + Records.Count;

    /// <summary>
    /// The arrests and citations that the filing this was read for sends besides the arrest it names, with something on them or not: the packet lists each. One
    /// that is entered or linked after the case was filed is new to the prosecutor though it has nothing on it. None for a case's own items.
    /// </summary>
    public IReadOnlyList<DisclosableRecord> Records { get; init; } = [];

    /// <summary>The booking photos of the arrests the filing this was read for sends; none for a case's own items.</summary>
    public IReadOnlyList<DisclosablePhoto> Photos { get; init; } = [];

    /// <summary>The records whose person the packet does not name (<see cref="FilingSends.Unnamed"/>).</summary>
    internal IReadOnlySet<Guid> Unnamed { get; init; } = new HashSet<Guid>();

    /// <summary>The records whose place the packet does not say (<see cref="FilingSends.Unplaced"/>).</summary>
    internal IReadOnlySet<Guid> Unplaced { get; init; } = new HashSet<Guid>();

    /// <summary>What this filing's prosecutor was told already of records whose person or place would be withheld now (<see cref="FilingSends.Told"/>).</summary>
    internal IReadOnlyDictionary<Guid, FilingRecordTold> Told { get; init; } = new Dictionary<Guid, FilingRecordTold>();

    /// <summary>The arrest that the filing this was read for names, if the reader may see it.</summary>
    internal DisclosableRecord? Named { get; init; }

    /// <summary>
    /// The arrest that the filing this was read for names, and the arrests and citations that go with it, with something to send or not, as a packet lists them: arrests
    /// first, and of each kind its defendant's first.
    /// </summary>
    internal IReadOnlyList<DisclosableRecord> Listed { get; private init; } = [];

    /// <summary>What the filing this was read for leaves out; nothing for a case's own items, which are no filing's.</summary>
    internal FilingLeftOut LeftOut { get; init; } = FilingLeftOut.Nothing;

    /// <summary>The records' files that its prosecutor was sent and that would stay behind now, somebody having been protected since.</summary>
    internal IReadOnlyList<DisclosableAttachment> SentBefore { get; init; } = [];

    /// <summary>The arrests' booking photos, the same.</summary>
    internal IReadOnlyList<DisclosablePhoto> PhotosSentBefore { get; init; } = [];

    /// <summary>With what <paramref name="filing"/> sends of the report's records: the report's own items first, then theirs, by record.</summary>
    internal CaseDisclosableSet With(FilingRecords records, CaseFiling filing)
    {
        var sends = records.For(filing);
        return this with
        {
            Narratives = [.. Narratives, .. sends.Narratives], Files = [.. Files, .. sends.Files], Photos = sends.Photos,
            LeftOut = sends.LeftOut, SentBefore = sends.SentBefore, PhotosSentBefore = sends.PhotosSentBefore,
            Records = sends.Going.Where(r => r.Id != filing.ArrestId).ToList(),
            Unnamed = sends.Unnamed, Unplaced = sends.Unplaced, Told = sends.Told, Named = sends.Named,
            Listed = sends.Going.Append(sends.Named).OfType<DisclosableRecord>().DistinctBy(r => r.Id).OrderBy(r => r.Kind != FilingRecordKinds.Arrest)
                .ThenBy(r => r.PersonNameId != filing.DefendantNameId).ThenBy(r => r.Number, StringComparer.Ordinal).ThenBy(r => r.RecordNumber).ToList(),
        };
    }

    /// <summary>
    /// With each photo's image read, for its size and SHA-256. One whose image is missing cannot be sent, so it is not in the packet, which says so, and is
    /// not recorded as disclosed.
    /// </summary>
    internal async Task<CaseDisclosableSet> WithImagesReadAsync(IMugshotStorageService images, CaseFiling filing, CancellationToken cancellationToken)
    {
        if (Photos.Count == 0)
            return this;
        var read = new List<DisclosablePhoto>();
        foreach (var photo in Photos)
        {
            await using var image = await images.OpenReadAsync(photo.StoragePath, cancellationToken);
            if (image is not null)
                read.Add(photo with { SizeBytes = image.Length, Sha256 = await RecordFileHashes.ComputeAsync(image, cancellationToken) });
        }
        return WithPhotos(read, filing);
    }

    /// <summary>As <see cref="WithImagesReadAsync"/>, for a screen, which has been told whose images are missing and needs neither size nor hash.</summary>
    internal CaseDisclosableSet WithoutImages(IReadOnlySet<Guid> missing, CaseFiling filing) =>
        Photos.Any(p => missing.Contains(p.Id)) ? WithPhotos(Photos.Where(p => !missing.Contains(p.Id)).ToList(), filing) : this;

    /// <summary>Those of <paramref name="photos"/> whose image is missing.</summary>
    internal static async Task<IReadOnlySet<Guid>> MissingImagesAsync(
        IMugshotStorageService images, IEnumerable<DisclosablePhoto> photos, CancellationToken cancellationToken)
    {
        var missing = new HashSet<Guid>();
        foreach (var photo in photos.DistinctBy(p => p.Id))
        {
            await using var image = await images.OpenReadAsync(photo.StoragePath, cancellationToken);
            if (image is null)
                missing.Add(photo.Id);
        }
        return missing;
    }

    /// <summary>With <paramref name="photos"/> alone, and the others, whose images are missing, among what is left out.</summary>
    private CaseDisclosableSet WithPhotos(IReadOnlyList<DisclosablePhoto> photos, CaseFiling filing)
    {
        var missing = Photos.ExceptBy(photos.Select(p => p.Id), p => p.Id).Where(p => !p.IsSentOn(filing)).GroupBy(p => p.Record)
            .Select(g => new FilingPacketRecordLeftOut(g.Key.Id, g.Key.Kind, g.Key.Number, Photos: g.Count(), Reason: FilingPacketRecordLeftOut.NoImage));
        return this with { Photos = photos, LeftOut = LeftOut with { Records = [.. LeftOut.Records, .. missing] } };
    }

    /// <summary>The records with details of somebody protected on another report replaced: in a narrative here, or where the packet says whose each record is, and where it was.</summary>
    internal IReadOnlyList<DisclosableRecord> WithDetailsReplaced =>
        Listed.Where(r => Unnamed.Contains(r.Id) || Unplaced.Contains(r.Id)
                          || Narratives.Any(n => n.WholeFingerprint is not null && n.Record?.Id == r.Id)).ToList();

    public IReadOnlyList<CaseDisclosedItemRef> Refs =>
        Narratives.Select(n => new CaseDisclosedItemRef(CaseFilings.NarrativeItem, n.Id, n.Fingerprint))
            .Concat(Activities.Select(a => new CaseDisclosedItemRef(CaseFilings.ActivityItem, a.Entry.Id, a.Fingerprint)))
            .Concat(Files.Select(f => new CaseDisclosedItemRef(CaseFilings.AttachmentItem, f.File.Id, f.Fingerprint)))
            .Concat(Photos.Select(p => new CaseDisclosedItemRef(CaseFilings.PhotoItem, p.Id, p.Fingerprint)))
            .Concat(Records.Select(r => r.Ref))
            .ToList();

    /// <summary>The items the prosecutor on <paramref name="filing"/> has not received in their present form: new, or changed since sent.</summary>
    public CaseDisclosableSet NotYetDisclosedTo(CaseFiling filing) => this with
    {
        Narratives = Narratives.Where(n => !n.IsSentOn(filing)).ToList(),
        Activities = Activities.Where(a => filing.LastDisclosureOf(CaseFilings.ActivityItem, a.Entry.Id, a.Fingerprint) is not { Unchanged: true }).ToList(),
        Files = Files.Where(f => !f.IsSentOn(filing)).ToList(),
        Photos = Photos.Where(p => !p.IsSentOn(filing)).ToList(),
        Records = Records.Where(r => !r.IsSentOn(filing)).ToList(),
    };

    /// <summary>
    /// What an officer can truthfully certify of a supplemental disclosure of this set. "Discovered or acquired after" the filing
    /// (the law's words, CCP art. 2A.209) holds only when the agency came by every item since; one it held already goes because it
    /// was changed, or because no disclosure had it: a file from before files were disclosed (roadmap 1.8, D26), or one that was
    /// removed when the case was filed and restored, or added again, since. So does what was put on the case late: a photo taken,
    /// work done, or an arrest made, before the filing.
    /// </summary>
    /// <param name="heldThen">The hashes of the files the agency held when it filed (<c>CaseDisclosableItems.HeldAtFilingAsync</c>).</param>
    /// <param name="filing">The filing as the statement names it: "filing 1 of case 26-000123".</param>
    public string SinceFiling(DateTime? filedAtUtc, IReadOnlySet<string> heldThen, string agencyName, string filing)
    {
        var allSince = Narratives.All(n => n.WrittenAtUtc > filedAtUtc)
            && Activities.All(a => a.Entry.LoggedOnUtc > filedAtUtc && a.Entry.PerformedOnUtc > filedAtUtc)
            && Files.All(f => f.File.CreatedAt > filedAtUtc && !(f.File.TakenAtUtc <= filedAtUtc) && !heldThen.Contains(f.File.Sha256))
            && Photos.All(p => p.AddedAtUtc > filedAtUtc && p.TakenAtUtc > filedAtUtc && !(p.Sha256 is { } hash && heldThen.Contains(hash)))
            && Records.All(r => r.AddedAtUtc > filedAtUtc && r.HappenedAtUtc > filedAtUtc);
        return allSince
            ? $"discovered or acquired by {agencyName} after {filing}"
            : $"discovered, acquired or changed by {agencyName} after {filing}, or were not in an earlier disclosure";
    }
}

public static class CaseDisclosableItems
{
    /// <summary>
    /// What <paramref name="filing"/> sends: everything on the case and its incident, and the report's arrests and citations with the narratives, files and booking photos of its records
    /// (<see cref="FilingRecords"/>), the photos with their images read.
    /// </summary>
    public static async Task<CaseDisclosableSet> ReadForAsync(
        IApplicationDbContext db, IMugshotStorageService images, Case caseRecord, CaseFiling filing, CancellationToken cancellationToken) =>
        await (await ReadAsync(db, caseRecord, cancellationToken))
            .With(await FilingRecords.ReadAsync(db, caseRecord.IncidentId, [filing], cancellationToken), filing)
            .WithImagesReadAsync(images, filing, cancellationToken);

    /// <summary>What is on the case and its incident, whoever a filing on it is against.</summary>
    public static async Task<CaseDisclosableSet> ReadAsync(IApplicationDbContext db, Case caseRecord, CancellationToken cancellationToken)
    {
        var onIncident = db.NarrativeLinks
            .Where(l => l.OwnerType == NarrativeOwnerTypes.Incident && l.OwnerId == caseRecord.IncidentId).Select(l => l.NarrativeId);
        var narratives = await NarrativesAsync(db, db.Narratives.Where(n => onIncident.Contains(n.Id)), cancellationToken);

        var activities = await db.CaseActivities.AsNoTracking()
            .Where(a => a.CaseId == caseRecord.Id)
            .ToListAsync(cancellationToken);

        // The agency's files on the two records, removed ones left out. No owner check here: every caller that hands out what is
        // read has refused, or leaves out, the incident's from whoever may not see it.
        var files = await db.Attachments.AsNoTracking()
            .Where(a => (a.OwnerType == AttachmentOwnerTypes.Incident && a.OwnerId == caseRecord.IncidentId)
                        || (a.OwnerType == AttachmentOwnerTypes.Case && a.OwnerId == caseRecord.Id))
            .ToListAsync(cancellationToken);

        return new CaseDisclosableSet(
            narratives,
            activities
                .OrderBy(a => a.PerformedOnUtc)
                .ThenBy(a => a.LoggedOnUtc)
                .Select(a => new DisclosableActivity(a, ActivityFingerprint(a)))
                .ToList(),
            // The report's files, then the case's own, each in the order they were added.
            files
                .OrderBy(f => f.OwnerType == AttachmentOwnerTypes.Case)
                .ThenBy(f => f.Sequence)
                .Select(f => new DisclosableAttachment(f, AttachmentFingerprint(f)))
                .ToList());
    }

    /// <summary>The narratives as a packet sends them, oldest first. No owner check here either: the caller has decided whose they are.</summary>
    internal static async Task<IReadOnlyList<DisclosableNarrative>> NarrativesAsync(
        IApplicationDbContext db, IQueryable<Narrative> narratives, CancellationToken cancellationToken)
    {
        var rows = await narratives.AsNoTracking()
            .Select(n => new { n.Id, n.RecordNumber, n.Title, n.Content, n.CreatedAt, n.CreatedBy, n.ModifiedAt, n.KindId })
            .ToListAsync(cancellationToken);
        var kinds = await Narratives.NarrativeKindChoice.LabelsAsync(db, rows.Select(n => n.KindId), cancellationToken);
        // An affidavit has no kind; whether it was sworn to stands in its place.
        var affidavits = await Arrests.Affidavits.AffidavitLines.StatesAsync(db, rows.ConvertAll(n => n.Id), cancellationToken);
        return rows
            .OrderBy(n => n.CreatedAt)
            .ThenBy(n => n.RecordNumber)
            .Select(n => new DisclosableNarrative(
                n.Id, n.RecordNumber, n.Title, n.Content, n.CreatedAt, n.CreatedBy,
                n.ModifiedAt is { } changed && changed > n.CreatedAt.AddMinutes(1) ? changed : null,
                NarrativeFingerprint(n.Title, n.Content, n.KindId, affidavits.GetValueOrDefault(n.Id)))
            {
                KindId = n.KindId,
                Affidavit = affidavits.GetValueOrDefault(n.Id),
                Kind = affidavits.GetValueOrDefault(n.Id) ?? (n.KindId is { } kind ? kinds.GetValueOrDefault(kind) : null),
            })
            .ToList();
    }

    /// <summary>
    /// Which of the files and booking photos of <paramref name="items"/> the agency held when it filed, by hash: on the case, its incident, an arrest, a citation or an item on
    /// the incident or one they are on, removed ones included. A file moves from one record to another only by being removed and added again, with a new id and date.
    /// A photo has no hash but the one a packet took, so one that was taken off and added again is known by the packets that sent it.
    /// </summary>
    internal static async Task<HashSet<string>> HeldAtFilingAsync(
        IApplicationDbContext db, Case caseRecord, CaseDisclosableSet items, CaseFiling filing, CancellationToken cancellationToken)
    {
        var (files, photos) = (items.Files, items.Photos.Select(p => p.Sha256).OfType<string>().ToHashSet());
        if (files.Count + photos.Count == 0 || filing.FiledAtUtc is not { } filedAt)
            return [];
        var hashes = files.Select(f => f.File.Sha256).Union(photos).ToList();
        var records = (await db.IncidentArrestLinks.AsNoTracking()
                .Where(l => l.IncidentId == caseRecord.IncidentId).Select(l => l.ArrestId).ToListAsync(cancellationToken))
            .Concat(await db.IncidentCitationLinks.AsNoTracking()
                .Where(l => l.IncidentId == caseRecord.IncidentId).Select(l => l.CitationId).ToListAsync(cancellationToken))
            .Concat(await db.PropertyInvolvements.AsNoTracking()
                .Where(p => p.OwnerType == InvolvementOwnerTypes.Incident && p.OwnerId == caseRecord.IncidentId).Select(p => p.PropertyItemId).ToListAsync(cancellationToken))
            .Union(files.Select(f => f.Record?.Id).Concat(items.Photos.Select(p => (Guid?)p.Record.Id)).OfType<Guid>()).ToList();
        var kinds = new[] { AttachmentOwnerTypes.Arrest, AttachmentOwnerTypes.Citation, AttachmentOwnerTypes.Property };
        var held = (await db.Attachments.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(a => (a.OwnerType == AttachmentOwnerTypes.Incident && a.OwnerId == caseRecord.IncidentId)
                        || (a.OwnerType == AttachmentOwnerTypes.Case && a.OwnerId == caseRecord.Id)
                        || (kinds.Contains(a.OwnerType) && records.Contains(a.OwnerId)))
            .Where(a => a.CreatedAt <= filedAt && hashes.Contains(a.Sha256))
            .Select(a => a.Sha256)
            .ToListAsync(cancellationToken)).ToHashSet();
        if (photos.Count > 0)
            foreach (var content in await db.CaseFilingPackets.AsNoTracking().Where(p => p.FilingId == filing.Id).Select(p => p.Content).ToListAsync(cancellationToken))
                held.UnionWith((FilingPacket.Deserialize(content).Attachments ?? []).Where(f => f.IsPhoto && f.Sha256 is { } hash && photos.Contains(hash)).Select(f => f.Sha256!));
        return held;
    }

    /// <summary>
    /// What the prosecutor was sent of a narrative: its title, its text and, where it has one, its kind (post-MVP item 12), by the
    /// item's id, so that relabelling an item of the list changes no narrative. One with no kind has the fingerprint it had before
    /// kinds existed, so nothing sent before is offered again.
    /// </summary>
    /// <param name="affidavit"><see cref="DisclosableNarrative.Affidavit"/>, which no kind reads as: a kind's is an id.</param>
    public static string NarrativeFingerprint(string title, string content, Guid? kindId = null, string? affidavit = null) =>
        (affidavit ?? kindId?.ToString()) is { } kind ? Hash("N", title, content, kind) : Hash("N", title, content);

    /// <summary>
    /// What the prosecutor was told of a file and sent (roadmap 1.8, D26): its bytes, its type and its title. Its description is not
    /// in a packet, and who added it and when do not change.
    /// </summary>
    public static string AttachmentFingerprint(Attachment a) => Hash("F", a.Sha256, a.TypeCode ?? string.Empty, a.Title);

    /// <summary>A photo is one image for good, so its id says it all.</summary>
    public static string PhotoFingerprint(Guid id) => Hash("P", id.ToString());

    /// <summary>
    /// That a packet lists an arrest or a citation. What the list says of it is, like the rest of the report's facts, as it stands on the day of each disclosure: a correction
    /// goes with the next one and does not ask for one.
    /// </summary>
    public static string RecordFingerprint(Guid id) => Hash("R", id.ToString());

    public static string ActivityFingerprint(CaseActivity a) => Hash(
        "A",
        a.TypeCode,
        Instant(a.PerformedOnUtc),
        a.PerformedByUserId.ToString(),
        a.Summary,
        a.NarrativeId?.ToString() ?? string.Empty,
        a.StruckOnUtc is { } struck ? Instant(struck) : string.Empty,
        a.StrikeReason ?? string.Empty);

    // The "O" format ends in "Z" for a DateTime of kind Utc and in nothing for Unspecified. Fingerprints
    // already stored on filings were made from values read back as Unspecified (before
    // DateTimeKindConvention, roadmap 1.6D), so the kind is dropped: the same instant gives the same
    // fingerprint whatever its kind, and the stored ones stay valid.
    private static string Instant(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Unspecified).ToString("O");

    private static string Hash(params string[] parts)
    {
        // Length-prefixed so ("ab", "c") and ("a", "bc") differ.
        var builder = new StringBuilder();
        foreach (var part in parts)
            builder.Append(part.Length).Append(':').Append(part).Append('|');
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(bytes, 0, 16).ToLowerInvariant();
    }
}
