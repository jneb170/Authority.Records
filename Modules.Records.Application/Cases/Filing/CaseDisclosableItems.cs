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

/// <summary>
/// What on a case falls under the duty to disclose and the RMS holds: the narratives on the incident
/// and every activity-log entry, struck ones included (there is no private stash). Each carries a
/// fingerprint of its content so a later edit or strike shows the item as changed since it was sent.
/// </summary>
public sealed record CaseDisclosableSet(IReadOnlyList<DisclosableNarrative> Narratives, IReadOnlyList<DisclosableActivity> Activities)
{
    public int Count => Narratives.Count + Activities.Count;

    public IReadOnlyList<CaseDisclosedItemRef> Refs =>
        Narratives.Select(n => new CaseDisclosedItemRef(CaseFilings.NarrativeItem, n.Id, n.Fingerprint))
            .Concat(Activities.Select(a => new CaseDisclosedItemRef(CaseFilings.ActivityItem, a.Entry.Id, a.Fingerprint)))
            .ToList();

    /// <summary>The items the prosecutor on <paramref name="filing"/> has not received in their present form: new, or changed since sent.</summary>
    public CaseDisclosableSet NotYetDisclosedTo(CaseFiling filing) => new(
        Narratives.Where(n => filing.LastDisclosureOf(CaseFilings.NarrativeItem, n.Id, n.Fingerprint) is not { Unchanged: true }).ToList(),
        Activities.Where(a => filing.LastDisclosureOf(CaseFilings.ActivityItem, a.Entry.Id, a.Fingerprint) is not { Unchanged: true }).ToList());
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
                .ToList());
    }

    public static string NarrativeFingerprint(string title, string content) => Hash("N", title, content);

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
