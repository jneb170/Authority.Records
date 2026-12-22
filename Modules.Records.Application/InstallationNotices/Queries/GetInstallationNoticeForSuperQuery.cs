using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.InstallationNotices.Queries;

/// <summary>
/// The installation's notice as Super set it, its time passed or not, with who set it and when (roadmap 1.6, D32). Super works in
/// no agency and holds no <c>config.read</c>, so this is also where Super's own banner reads it.
/// </summary>
[RequiresPermission(Permissions.SuperJurisdictions)]
[Audited(AuditKind.Reference)]
public sealed record GetInstallationNoticeForSuperQuery : IRequest<InstallationNoticeDto?>;

public sealed class GetInstallationNoticeForSuperHandler(IInstallationNoticeStore notices)
    : IRequestHandler<GetInstallationNoticeForSuperQuery, InstallationNoticeDto?>
{
    public Task<InstallationNoticeDto?> Handle(GetInstallationNoticeForSuperQuery request, CancellationToken cancellationToken) =>
        notices.FindAsync(cancellationToken);
}
