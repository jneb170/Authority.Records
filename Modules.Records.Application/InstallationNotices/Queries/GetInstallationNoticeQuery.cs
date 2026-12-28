using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Queries.GetMaintenanceNotice;

namespace Modules.Records.Application.InstallationNotices.Queries;

/// <summary>
/// The maintenance notice for every agency (roadmap 1.6, D32), while it still applies: shown beside the agency's own
/// (<see cref="GetMaintenanceNoticeQuery"/>), in the same shape and under the same permission, which every role holds by default.
/// It says nothing of who set it. Null once its time has passed, or when none is set.
/// </summary>
[RequiresPermission(Permissions.ConfigRead)]
[Audited(AuditKind.Reference)]
public sealed record GetInstallationNoticeQuery : IRequest<MaintenanceNoticeDto?>;

public sealed class GetInstallationNoticeHandler(IInstallationNoticeStore notices, TimeProvider time)
    : IRequestHandler<GetInstallationNoticeQuery, MaintenanceNoticeDto?>
{
    public async Task<MaintenanceNoticeDto?> Handle(GetInstallationNoticeQuery request, CancellationToken cancellationToken) =>
        await notices.FindAsync(cancellationToken) is { } notice && notice.AtUtc > time.GetUtcNow().UtcDateTime
            ? new MaintenanceNoticeDto(notice.Message, notice.AtUtc)
            : null;
}
