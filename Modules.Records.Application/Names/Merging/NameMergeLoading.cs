using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Names.Merging;

/// <summary>Loading shared by the merge and unmerge commands.</summary>
internal static class NameMergeLoading
{
    /// <summary>A name with every kind of detail row and its descriptor history, as merge and unmerge need.</summary>
    public static IQueryable<Name> WithAllDetail(this IQueryable<Name> names) =>
        names
            .Include(n => n.Aliases)
            .Include(n => n.AdditionalDatesOfBirth)
            .Include(n => n.Identifiers)
            .Include(n => n.ScarsMarksTattoos)
            .Include(n => n.Addresses)
            .Include(n => n.Emails)
            .Include(n => n.Employers)
            .Include(n => n.OrganizationContacts)
            .Include(n => n.DescriptorHistory);

    /// <summary>A tracked name in the user's jurisdiction with all of its detail.</summary>
    public static async Task<Name> LoadAsync(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        Guid nameId,
        CancellationToken cancellationToken)
    {
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var name = await db.Names
            .Where(n => n.Id == nameId && n.JurisdictionId == jurisdictionId)
            .WithAllDetail()
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new DomainException("name.merge.not-found", "One of the names was not found. It may have been deleted.");
        await NameProfileRules.SetSealedSourcesAsync(db, name, newSource: null, cancellationToken);
        return name;
    }

    /// <summary>Evidence catalogue entries from stored codes; a code no longer in the catalogue is left out.</summary>
    public static IReadOnlyList<MatchEvidence> Evidence(string? codes)
    {
        var byCode = NameMatchEvidence.All.ToDictionary(e => e.Code, StringComparer.Ordinal);
        return (codes ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(code => byCode.TryGetValue(code, out var e) ? e : null)
            .OfType<MatchEvidence>()
            .ToList();
    }

    public static string Codes(NameMatchResult result) => string.Join(',', result.Evidence.Select(e => e.Code));
}
