using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Printing;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Items;

/// <summary>
/// Evidence tag numbers (roadmap 1.11, D3). A tag names one item of the agency for ever, whichever source it came from: unique in
/// the agency (the database's unique index on agency and tag is the last word), a disposed item's never reused, never changed. (Of an item
/// that a court order removed with its report nothing is left, its tag included: roadmap 1.20 PR 4d-1.)
/// Under <c>Generated</c> the next number of the agency's year from <c>EvidenceTagFormat</c>, through the agency's sequence
/// counter as incident numbers are, skipping any tag already used (a pre-printed bag may hold it); under <c>PrePrinted</c> the
/// number on the bag, typed or scanned, normalized and refused when used.
/// </summary>
public static class EvidenceTagNumbers
{
    /// <summary>The agency sequence counter's key for generated tags.</summary>
    public const string SequenceKey = "EvidenceTag";

    /// <summary>How many used numbers in a row are skipped before giving up (a format whose numbers are all taken).</summary>
    private const int MaxSkipped = 1000;

    /// <summary>
    /// The next generated tag of the agency, from <paramref name="format"/> (read through <see cref="EvidenceTags.FormatFromSetting"/>),
    /// its date tokens in the agency's own time zone. Reserves each number in its own save (<see cref="AgencyNumbers.ReserveAsync"/>):
    /// call it before making any other change on the context. A number skipped by a later failure is harmless.
    /// </summary>
    public static async Task<string> NextGeneratedAsync(
        IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider timeZones, string? format, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var template = EvidenceTags.FormatFromSetting(format);
        var agencyId = tenant.GetAgencyId();
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), timeZones.GetTimeZone(agencyId));

        for (var skipped = 0; skipped <= MaxSkipped; skipped++)
        {
            var (year, number) = await AgencyNumbers.ReserveAsync(db, tenant, timeZones, SequenceKey, nowUtc, cancellationToken);
            var tag = IncidentNumFormatter.Format(template, year, local.Month, local.Day, number);
            if (tag.Length > EvidenceTags.MaxLength)
                throw new DomainException("evidence.tag-format-full",
                    $"This year's evidence tags no longer fit the tag format's run of x. Lengthen the run in {nameof(Domain.Common.ConfigurationKeys.EvidenceTagFormat)}.");
            if (!await IsUsedAsync(db, agencyId, tag, cancellationToken))
                return tag;
        }

        throw new DomainException("evidence.tag-format-full", "No unused tag number could be found. Check the tag format.");
    }

    /// <summary>
    /// The tag on a pre-printed bag, upper-cased and trimmed, or a refusal when it is not 4 to 30 letters, digits and dashes, or the
    /// agency has already used it (on any item, disposed or not).
    /// </summary>
    public static async Task<string> CheckPrePrintedAsync(IApplicationDbContext db, Guid agencyId, string? typed, CancellationToken cancellationToken)
    {
        var tag = EvidenceTags.NormalizePrePrinted(typed)
            ?? throw new DomainException("evidence.tag", $"A tag is {EvidenceTags.MinLength} to {EvidenceTags.MaxLength} letters, digits and dashes.");
        if (await IsUsedAsync(db, agencyId, tag, cancellationToken))
            throw new DomainException("evidence.tag-used", "That tag is already used by another item of the agency. Use a new bag.");
        return tag;
    }

    /// <summary>Whether the agency has an item with <paramref name="tag"/>, in any status.</summary>
    public static Task<bool> IsUsedAsync(IApplicationDbContext db, Guid agencyId, string tag, CancellationToken cancellationToken)
        => db.EvidenceItems.AnyAsync(i => i.AgencyId == agencyId && i.TagNumber == tag, cancellationToken);
}
