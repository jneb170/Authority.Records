using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// The demo's file space (roadmap 1.8, A4): a demo account's upload is refused once the demo jurisdiction's stored files,
/// every agency's and removed ones included (their files stay until the next reset), would pass
/// <c>Demo:RateLimit:MaxAttachmentTotalMegabytes</c> (0 turns it off). The creation quota counts the upload as one record
/// (<c>DemoRateLimitBehavior</c>); this bounds the disk.
/// </summary>
internal static class AttachmentDemoSpace
{
    public const string FullMessage = "The demo's file space is full until the next reset.";

    public static async Task EnsureRoomAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, ITenantProvider tenant, DemoRateLimitOptions options, long length,
        CancellationToken cancellationToken)
    {
        var limit = options.MaxAttachmentTotalMegabytes;
        if (!currentUser.IsDemoUser || limit <= 0)
            return;
        var jurisdictionId = tenant.GetJurisdictionId();
        var stored = await db.Attachments.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .Where(a => a.JurisdictionId == jurisdictionId)
            .SumAsync(a => (long?)a.SizeBytes, cancellationToken) ?? 0;
        if (stored + length > limit * 1024L * 1024L)
            throw new DemoLimitExceededException(FullMessage);
    }
}
