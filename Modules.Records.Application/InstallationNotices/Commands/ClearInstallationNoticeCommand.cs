using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.InstallationNotices.Commands;

/// <summary>Takes the installation's notice away, for Super (roadmap 1.6, D32): no agency is shown it from its next read on.</summary>
[RequiresPermission(Permissions.SuperJurisdictions)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record ClearInstallationNoticeCommand(Guid ExpectedVersion) : IRequest;

public sealed class ClearInstallationNoticeHandler(IInstallationNoticeStore notices) : IRequestHandler<ClearInstallationNoticeCommand>
{
    public Task Handle(ClearInstallationNoticeCommand request, CancellationToken cancellationToken) =>
        notices.ClearAsync(request.ExpectedVersion, cancellationToken);
}
