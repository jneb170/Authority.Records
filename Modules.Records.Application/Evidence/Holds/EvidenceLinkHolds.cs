using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Application.Evidence.Holds;

/// <summary>
/// Releases the holds a link between two reports gives, when someone who may release a hold ends the link (roadmap 1.11, D11 and D26):
/// a release for each item and each report that held it so, or whose end its days count from (D12), naming who ended it, which the separation check of a disposition reads
/// (D15, PR 5a). <c>EvidenceReportGuard.EndLinksAsync</c> asks it.
/// </summary>
public sealed class EvidenceLinkHolds(ICurrentUserContext currentUser, ITenantProvider tenant, IUserLookupService users)
{
    internal bool MayRelease => currentUser.HasPermission(Permissions.EvidenceHold);

    /// <summary>Adds the releases to the caller's save: they are recorded with the link's end or not at all.</summary>
    internal async Task ReleaseAsync(IApplicationDbContext db, IReadOnlyCollection<(Guid ItemId, string SourceType, Guid SourceId)> held,
        CancellationToken cancellationToken)
    {
        var actor = await EvidenceItemRules.ActorAsync(tenant, users, cancellationToken);
        var now = DateTime.UtcNow;
        foreach (var (itemId, sourceType, sourceId) in held)
            db.EvidenceHoldReleases.Add(EvidenceHoldRelease.OfEndedLink(
                tenant.GetJurisdictionId(), db.Access.AgencyId, itemId, sourceType, sourceId, actor, now));
    }
}
