using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Policies;

namespace Modules.Records.Application.Arrests.Queries.GetArrestReadiness;

/// <summary>
/// What the arrest still lacks that the rules already in force require (roadmap 2.6): the linked name, an arrest time not
/// in the future and, where the agency's jurisdiction requires it, finality (the arrest close policy's rules,
/// <see cref="ArrestClosePolicy.Requirements"/>), and the arrest type where the agency's ArrestType picklist requires one
/// (the save's rule, <c>SaveArrestPageCommandValidator</c>). Nothing new is required here. Where the agency reviews arrest
/// reports, the review panel says whether approval is needed; it is not an item of the record. Null when the arrest is not
/// found.
/// </summary>
/// <remarks>A view of the arrest, as <c>GetArrestActionsQuery</c> is: the same permission and the same audit subject.</remarks>
[RequiresPermission(Permissions.ArrestRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record GetArrestReadinessQuery(Guid ArrestId) : IRequest<ArrestReadinessDto?>;

/// <param name="Missing">Item codes (<see cref="ArrestReadinessItems"/>) not yet met, in display order.</param>
/// <param name="MissingText">The same as a phrase, e.g. "a linked name and an arrest type"; empty when nothing is missing.</param>
public sealed record ArrestReadinessDto(IReadOnlyList<string> Missing, string MissingText)
{
    public bool IsComplete => Missing.Count == 0;
}

public sealed class GetArrestReadinessHandler(
    IApplicationDbContext db,
    IJurisdictionRulesService jurisdictionRules,
    IAgencyTimeZoneProvider agencyTimeZones)
    : IRequestHandler<GetArrestReadinessQuery, ArrestReadinessDto?>
{
    private static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        [ArrestReadinessItems.Arrestee] = "a linked name",
        [ArrestReadinessItems.ArrestDate] = "an arrest time that is not in the future",
        [ArrestReadinessItems.ArrestType] = "an arrest type",
        [ArrestReadinessItems.Finalized] = "to mark the arrest final",
    };

    public async Task<ArrestReadinessDto?> Handle(GetArrestReadinessQuery request, CancellationToken cancellationToken)
    {
        // As the arrest's own read finds it: visible to the caller (the agency, tenant and record-restriction filters apply).
        var arrest = await db.Arrests.AsNoTracking()
            .WhereVisibleTo(db.Access)
            .FirstOrDefaultAsync(a => a.Id == request.ArrestId, cancellationToken);
        if (arrest is null)
            return null;

        var failing = ArrestClosePolicy
            .Requirements(jurisdictionRules.MustCloseAllArrests(arrest.JurisdictionId), DateTime.UtcNow, agencyTimeZones.GetTimeZone(arrest.AgencyId))
            .Where(r => !r.Specification.IsSatisfiedBy(arrest))
            .Select(r => r.Item)
            .ToList();

        // The arrest type sits between the date and finality in the page's order.
        if (arrest.ArrestTypeId is null && await ArrestTypeRequiredAsync(arrest.AgencyId, cancellationToken))
            failing.Insert(failing.Count(i => i is ArrestReadinessItems.Arrestee or ArrestReadinessItems.ArrestDate), ArrestReadinessItems.ArrestType);

        return new ArrestReadinessDto(failing, JoinLabels(failing));
    }

    /// <summary>Whether the agency requires an arrest type (its <see cref="PicklistTypes.ArrestType"/> picklist setting), as the save does.</summary>
    private Task<bool> ArrestTypeRequiredAsync(Guid agencyId, CancellationToken cancellationToken) =>
        db.PicklistSettings.AsNoTracking()
            .AnyAsync(s => s.AgencyId == agencyId && s.PicklistType == PicklistTypes.ArrestType && s.IsRequired, cancellationToken);

    private static string JoinLabels(IReadOnlyList<string> codes)
    {
        var labels = codes.Select(c => Labels.GetValueOrDefault(c, c)).ToList();
        return labels.Count switch
        {
            0 => string.Empty,
            1 => labels[0],
            _ => string.Join(", ", labels.Take(labels.Count - 1)) + " and " + labels[^1],
        };
    }
}
