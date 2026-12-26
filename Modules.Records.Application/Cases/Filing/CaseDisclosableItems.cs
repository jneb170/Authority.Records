using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>An arrest whose narratives and files a filing sends (the owner's ruling of 26 December 2026).</summary>
public sealed record DisclosableArrest(Guid Id, string Number, long RecordNumber);

/// <summary>A narrative on the case's incident (the report or a supplement) or on an arrest a filing sends, as it is now.</summary>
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
    /// <summary>The arrest it is on; null for the report's.</summary>
    public DisclosableArrest? Arrest { get; init; }

    /// <summary>
    /// The fingerprint of the text as recorded, where <see cref="Title"/> or <see cref="Content"/> has details of somebody protected on another
    /// report replaced (<c>FilingArrests</c>); null where it goes as recorded. A prosecutor who was sent the whole text before has nothing new to
    /// receive, and one who was sent it with details replaced is offered it again once they no longer are.
    /// </summary>
    public string? WholeFingerprint { get; init; }

    /// <summary>
    /// The prosecutor on the filing this was read for was last sent the same text with fewer details replaced (<c>FilingArrests</c>): somebody was
    /// protected since.
    /// </summary>
    internal bool SaysNothingNew { get; init; }

    /// <summary>The title a packet gives it.</summary>
    internal string PacketTitle => string.IsNullOrWhiteSpace(Title) ? "Narrative" : Title;

    /// <summary>Whether the prosecutor on <paramref name="filing"/> has all that it says.</summary>
    internal bool IsSentOn(CaseFiling filing) => SaysNothingNew
        || new[] { Fingerprint, WholeFingerprint }.OfType<string>()
            .Any(f => filing.LastDisclosureOf(CaseFilings.NarrativeItem, Id, f) is { Unchanged: true });
}

/// <summary>An activity-log entry on the case, struck or not, as it is now.</summary>
public sealed record DisclosableActivity(CaseActivity Entry, string Fingerprint);

/// <summary>A file on the case, its incident or an arrest a filing sends, not removed, as it is now (roadmap 1.8, D26).</summary>
public sealed record DisclosableAttachment(Attachment File, string Fingerprint)
{
    /// <summary>The arrest it is on; null for the case's and the report's.</summary>
    public DisclosableArrest? Arrest { get; init; }

    /// <summary>Whether the prosecutor on <paramref name="filing"/> has it as it is now.</summary>
    internal bool IsSentOn(CaseFiling filing) => filing.LastDisclosureOf(CaseFilings.AttachmentItem, File.Id, Fingerprint) is { Unchanged: true };
}

/// <summary>
/// What on a case falls under the duty to disclose and the RMS holds: the narratives on the incident,
/// every activity-log entry, struck ones included (there is no private stash), and the files on the case
/// and on its incident (roadmap 1.8, D26). A filing sends its defendant's arrests' narratives and files besides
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
    public int Count => Narratives.Count + Activities.Count + Files.Count;

    /// <summary>What the filing this was read for leaves out; nothing for a case's own items, which are no filing's.</summary>
    internal FilingLeftOut LeftOut { get; init; } = FilingLeftOut.Nothing;

    /// <summary>The arrests' files that its prosecutor was sent and that would stay behind now, somebody having been protected since.</summary>
    internal IReadOnlyList<DisclosableAttachment> SentBefore { get; init; } = [];

    /// <summary>With what <paramref name="filing"/> sends of its arrests: the report's items first, then the arrests', by arrest number.</summary>
    internal CaseDisclosableSet With(FilingArrests arrests, CaseFiling filing)
    {
        var (narratives, files, leftOut, sentBefore) = arrests.For(filing);
        return this with { Narratives = [.. Narratives, .. narratives], Files = [.. Files, .. files], LeftOut = leftOut, SentBefore = sentBefore };
    }

    /// <summary>The arrests that have a narrative here with details of somebody protected on another report replaced, by number.</summary>
    internal IReadOnlyList<string> ArrestsWithDetailsReplaced =>
        Narratives.Where(n => n.WholeFingerprint is not null).Select(n => n.Arrest?.Number).OfType<string>().Distinct().ToList();

    public IReadOnlyList<CaseDisclosedItemRef> Refs =>
        Narratives.Select(n => new CaseDisclosedItemRef(CaseFilings.NarrativeItem, n.Id, n.Fingerprint))
            .Concat(Activities.Select(a => new CaseDisclosedItemRef(CaseFilings.ActivityItem, a.Entry.Id, a.Fingerprint)))
            .Concat(Files.Select(f => new CaseDisclosedItemRef(CaseFilings.AttachmentItem, f.File.Id, f.Fingerprint)))
            .ToList();

    /// <summary>The items the prosecutor on <paramref name="filing"/> has not received in their present form: new, or changed since sent.</summary>
    public CaseDisclosableSet NotYetDisclosedTo(CaseFiling filing) => this with
    {
        Narratives = Narratives.Where(n => !n.IsSentOn(filing)).ToList(),
        Activities = Activities.Where(a => filing.LastDisclosureOf(CaseFilings.ActivityItem, a.Entry.Id, a.Fingerprint) is not { Unchanged: true }).ToList(),
        Files = Files.Where(f => !f.IsSentOn(filing)).ToList(),
    };

    /// <summary>
    /// What an officer can truthfully certify of a supplemental disclosure of this set. "Discovered or acquired after" the filing
    /// (the law's words, CCP art. 2A.209) holds only when the agency came by every item since; one it held already goes because it
    /// was changed, or because no disclosure had it: a file from before files were disclosed (roadmap 1.8, D26), or one that was
    /// removed when the case was filed and restored, or added again, since. So does what was put on the case late: a photo taken, or
    /// work done, before the filing.
    /// </summary>
    /// <param name="heldThen">The hashes of the files the agency held when it filed (<c>CaseDisclosableItems.HeldAtFilingAsync</c>).</param>
    /// <param name="filing">The filing as the statement names it: "filing 1 of case 26-000123".</param>
    public string SinceFiling(DateTime? filedAtUtc, IReadOnlySet<string> heldThen, string agencyName, string filing)
    {
        var allSince = Narratives.All(n => n.WrittenAtUtc > filedAtUtc)
            && Activities.All(a => a.Entry.LoggedOnUtc > filedAtUtc && a.Entry.PerformedOnUtc > filedAtUtc)
            && Files.All(f => f.File.CreatedAt > filedAtUtc && !(f.File.TakenAtUtc <= filedAtUtc) && !heldThen.Contains(f.File.Sha256));
        return allSince
            ? $"discovered or acquired by {agencyName} after {filing}"
            : $"discovered, acquired or changed by {agencyName} after {filing}, or were not in an earlier disclosure";
    }
}

public static class CaseDisclosableItems
{
    /// <summary>What <paramref name="filing"/> sends: everything on the case and its incident, and its defendant's arrests' narratives and files.</summary>
    public static async Task<CaseDisclosableSet> ReadForAsync(
        IApplicationDbContext db, Case caseRecord, CaseFiling filing, CancellationToken cancellationToken) =>
        (await ReadAsync(db, caseRecord, cancellationToken))
            .With(await FilingArrests.ReadAsync(db, caseRecord.IncidentId, [filing], cancellationToken), filing);

    /// <summary>What is on the case and its incident, whoever a filing on it is against.</summary>
    public static async Task<CaseDisclosableSet> ReadAsync(IApplicationDbContext db, Case caseRecord, CancellationToken cancellationToken)
    {
        var onIncident = db.NarrativeLinks
            .Where(l => l.OwnerType == NarrativeOwnerTypes.Incident && l.OwnerId == caseRecord.IncidentId).Select(l => l.NarrativeId);
        var narratives = await NarrativesAsync(db.Narratives.Where(n => onIncident.Contains(n.Id)), cancellationToken);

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
    internal static async Task<IReadOnlyList<DisclosableNarrative>> NarrativesAsync(IQueryable<Narrative> narratives, CancellationToken cancellationToken) =>
        (await narratives.AsNoTracking()
            .Select(n => new { n.Id, n.RecordNumber, n.Title, n.Content, n.CreatedAt, n.CreatedBy, n.ModifiedAt })
            .ToListAsync(cancellationToken))
        .OrderBy(n => n.CreatedAt)
        .ThenBy(n => n.RecordNumber)
        .Select(n => new DisclosableNarrative(
            n.Id, n.RecordNumber, n.Title, n.Content, n.CreatedAt, n.CreatedBy,
            n.ModifiedAt is { } changed && changed > n.CreatedAt.AddMinutes(1) ? changed : null,
            NarrativeFingerprint(n.Title, n.Content)))
        .ToList();

    /// <summary>
    /// Which of <paramref name="files"/> the agency held when it filed, by hash: on the case, its incident, an arrest on the incident or one they are on,
    /// removed ones included. A file moves from one record to another only by being removed and added again, with a new id and date.
    /// </summary>
    internal static async Task<HashSet<string>> HeldAtFilingAsync(
        IApplicationDbContext db, Case caseRecord, IReadOnlyList<DisclosableAttachment> files, DateTime? filedAtUtc, CancellationToken cancellationToken)
    {
        if (files.Count == 0 || filedAtUtc is not { } filedAt)
            return [];
        var hashes = files.Select(f => f.File.Sha256).Distinct().ToList();
        var arrests = (await db.IncidentArrestLinks.AsNoTracking()
                .Where(l => l.IncidentId == caseRecord.IncidentId).Select(l => l.ArrestId).ToListAsync(cancellationToken))
            .Union(files.Select(f => f.Arrest?.Id).OfType<Guid>()).ToList();
        return (await db.Attachments.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(a => (a.OwnerType == AttachmentOwnerTypes.Incident && a.OwnerId == caseRecord.IncidentId)
                        || (a.OwnerType == AttachmentOwnerTypes.Case && a.OwnerId == caseRecord.Id)
                        || (a.OwnerType == AttachmentOwnerTypes.Arrest && arrests.Contains(a.OwnerId)))
            .Where(a => a.CreatedAt <= filedAt && hashes.Contains(a.Sha256))
            .Select(a => a.Sha256)
            .ToListAsync(cancellationToken)).ToHashSet();
    }

    public static string NarrativeFingerprint(string title, string content) => Hash("N", title, content);

    /// <summary>
    /// What the prosecutor was told of a file and sent (roadmap 1.8, D26): its bytes, its type and its title. Its description is not
    /// in a packet, and who added it and when do not change.
    /// </summary>
    public static string AttachmentFingerprint(Attachment a) => Hash("F", a.Sha256, a.TypeCode ?? string.Empty, a.Title);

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
