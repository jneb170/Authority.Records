using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Narratives;

/// <summary>
/// What a narrative's answer says beside its text (post-MVP item 12): what its kind is called, who wrote it and who changed it
/// last. A writer is named as a member of staff, to whoever may read the narrative: the name is not text of the record and does
/// not pass through the pseudonym screen, and nothing but the name and the badge is read (never an e-mail address, which an
/// account with no name shows on a print).
/// </summary>
internal static class NarrativeDescriptions
{
    /// <param name="agencyId">The agency of the record the narratives are on, whose badges are read; null where none is known.</param>
    /// <param name="withWriters">False for a print, which names the writers itself.</param>
    public static async Task<IReadOnlyList<NarrativeDto>> DescribeAsync(
        IApplicationDbContext db, IUserLookupService users, Guid jurisdictionId, Guid? agencyId,
        IReadOnlyList<NarrativeDto> narratives, bool withWriters, CancellationToken cancellationToken)
    {
        if (narratives.Count == 0)
            return narratives;

        var kinds = await NarrativeKindChoice.LabelsAsync(db, narratives.Select(n => n.KindId), cancellationToken);
        if (!withWriters)
            return narratives.Select(n => n with { Kind = KindOf(n) }).ToList();

        var people = narratives.SelectMany(n => new[] { n.CreatedBy, ChangedByOf(n) ?? Guid.Empty }).Where(id => id != Guid.Empty).Distinct().ToList();
        var names = people.Count == 0
            ? new Dictionary<Guid, string>()
            : await users.GetNamesInJurisdictionAsync(people, jurisdictionId, cancellationToken);
        var badges = people.Count == 0 || agencyId is not { } agency
            ? new Dictionary<Guid, string?>()
            : await db.Personnel.AsNoTracking()
                .Where(p => p.AgencyId == agency && people.Contains(p.UserId) && p.BadgeNumber != null)
                .ToDictionaryAsync(p => p.UserId, p => p.BadgeNumber, cancellationToken);

        return narratives.Select(n => n with
        {
            Kind = KindOf(n),
            WrittenBy = Writer(n.CreatedBy),
            ChangedBy = ChangedByOf(n) is { } changedBy ? Writer(changedBy) : null,
        }).ToList();

        string? KindOf(NarrativeDto n) => n.KindId is { } id ? kinds.GetValueOrDefault(id) : null;

        NarrativeWriterDto Writer(Guid userId) => userId == Guid.Empty
            ? new NarrativeWriterDto(null, null, Automatic: true)
            : new NarrativeWriterDto(
                names.GetValueOrDefault(userId) is { } name && !string.IsNullOrWhiteSpace(name) ? name.Trim() : null,
                badges.GetValueOrDefault(userId));
    }

    /// <summary>Who changed the narrative last, where that is somebody other than its writer.</summary>
    private static Guid? ChangedByOf(NarrativeDto n) => n.ModifiedBy is { } by && by != n.CreatedBy ? by : null;
}
