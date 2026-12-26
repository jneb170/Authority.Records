using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>A narrative on the case's incident (the report or a supplement), as it is now.</summary>
public sealed record DisclosableNarrative(
    Guid Id,
    long RecordNumber,
    string Title,
    string Content,
    DateTime WrittenAtUtc,
    Guid AuthorUserId,
    DateTime? LastChangedAtUtc,
    string Fingerprint);

/// <summary>An activity-log entry on the case, struck or not, as it is now.</summary>
public sealed record DisclosableActivity(CaseActivity Entry, string Fingerprint);

/// <summary>A file on the case or its incident, not removed, as it is now (roadmap 1.8, D26).</summary>
public sealed record DisclosableAttachment(Attachment File, string Fingerprint);

/// <summary>
/// What on a case falls under the duty to disclose and the RMS holds: the narratives on the incident,
/// every activity-log entry, struck ones included (there is no private stash), and the files on the case
/// and on its incident (roadmap 1.8, D26). Each carries a fingerprint of its content so a later edit or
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

    public IReadOnlyList<CaseDisclosedItemRef> Refs =>
        Narratives.Select(n => new CaseDisclosedItemRef(CaseFilings.NarrativeItem, n.Id, n.Fingerprint))
            .Concat(Activities.Select(a => new CaseDisclosedItemRef(CaseFilings.ActivityItem, a.Entry.Id, a.Fingerprint)))
            .Concat(Files.Select(f => new CaseDisclosedItemRef(CaseFilings.AttachmentItem, f.File.Id, f.Fingerprint)))
            .ToList();

    /// <summary>The items the prosecutor on <paramref name="filing"/> has not received in their present form: new, or changed since sent.</summary>
    public CaseDisclosableSet NotYetDisclosedTo(CaseFiling filing) => new(
        Narratives.Where(n => filing.LastDisclosureOf(CaseFilings.NarrativeItem, n.Id, n.Fingerprint) is not { Unchanged: true }).ToList(),
        Activities.Where(a => filing.LastDisclosureOf(CaseFilings.ActivityItem, a.Entry.Id, a.Fingerprint) is not { Unchanged: true }).ToList(),
        Files.Where(f => filing.LastDisclosureOf(CaseFilings.AttachmentItem, f.File.Id, f.Fingerprint) is not { Unchanged: true }).ToList());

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
    public static async Task<CaseDisclosableSet> ReadAsync(IApplicationDbContext db, Case caseRecord, CancellationToken cancellationToken)
    {
        var narratives = await (
                from link in db.NarrativeLinks.AsNoTracking()
                where link.OwnerType == NarrativeOwnerTypes.Incident && link.OwnerId == caseRecord.IncidentId
                join narrative in db.Narratives.AsNoTracking() on link.NarrativeId equals narrative.Id
                select new { narrative.Id, narrative.RecordNumber, narrative.Title, narrative.Content, narrative.CreatedAt, narrative.CreatedBy, narrative.ModifiedAt })
            .ToListAsync(cancellationToken);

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
            narratives
                .DistinctBy(n => n.Id)
                .OrderBy(n => n.CreatedAt)
                .ThenBy(n => n.RecordNumber)
                .Select(n => new DisclosableNarrative(
                    n.Id, n.RecordNumber, n.Title, n.Content, n.CreatedAt, n.CreatedBy,
                    n.ModifiedAt is { } changed && changed > n.CreatedAt.AddMinutes(1) ? changed : null,
                    NarrativeFingerprint(n.Title, n.Content)))
                .ToList(),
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

    /// <summary>
    /// Which of <paramref name="files"/> the agency held when it filed, by hash: on the case, its incident or an arrest on the incident,
    /// removed ones included. A file moves from one record to another only by being removed and added again, with a new id and date.
    /// </summary>
    internal static async Task<HashSet<string>> HeldAtFilingAsync(
        IApplicationDbContext db, Case caseRecord, IReadOnlyList<DisclosableAttachment> files, DateTime? filedAtUtc, CancellationToken cancellationToken)
    {
        if (files.Count == 0 || filedAtUtc is not { } filedAt)
            return [];
        var hashes = files.Select(f => f.File.Sha256).Distinct().ToList();
        var arrests = await db.IncidentArrestLinks.AsNoTracking()
            .Where(l => l.IncidentId == caseRecord.IncidentId).Select(l => l.ArrestId).ToListAsync(cancellationToken);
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
