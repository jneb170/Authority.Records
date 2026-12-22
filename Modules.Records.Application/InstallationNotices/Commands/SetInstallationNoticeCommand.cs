using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Queries.GetMaintenanceNotice;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.InstallationNotices.Commands;

/// <summary>
/// Sets the maintenance notice for every agency of the installation (roadmap 1.6, D32; CJIS CM-3), in place of the one there.
/// Super's: it needs <c>super.jurisdictions</c>, which no agency role holds. Any time still to come is taken: how far ahead a
/// release must be announced is the release workflow's to enforce, through <see cref="InstallationNoticeCheck"/>. Its audit row
/// says who asked and how it ended, and the account row of the save says what changed: a refused change leaves only the first.
/// </summary>
[RequiresPermission(Permissions.SuperJurisdictions)]
[Audited(AuditKind.Admin)]
public sealed record SetInstallationNoticeCommand(
    string Message,
    DateTimeOffset AtUtc,
    Guid? ExpectedVersion) : IRequest<InstallationNoticeDto>;

public sealed class SetInstallationNoticeValidator : AbstractValidator<SetInstallationNoticeCommand>
{
    public SetInstallationNoticeValidator(TimeProvider? time = null)
    {
        var clock = time ?? TimeProvider.System;
        RuleFor(c => c.Message)
            .Must(m => MaintenanceNotice.Message(m) is not null)
            .WithMessage($"Write the message, in at most {ConfigurationKeys.MaxMaintenanceNoticeLength} characters.");
        RuleFor(c => c.AtUtc)
            .Must(at => at > clock.GetUtcNow())
            .WithMessage("Choose a time still to come: the notice shows until then.");
    }
}

public sealed class SetInstallationNoticeHandler(IInstallationNoticeStore notices, ITenantProvider tenant, TimeProvider time)
    : IRequestHandler<SetInstallationNoticeCommand, InstallationNoticeDto>
{
    public Task<InstallationNoticeDto> Handle(SetInstallationNoticeCommand request, CancellationToken cancellationToken) =>
        notices.SetAsync(
            MaintenanceNotice.Message(request.Message)!, WholeSeconds(request.AtUtc.UtcDateTime), tenant.GetUserId(),
            time.GetUtcNow().UtcDateTime, request.ExpectedVersion, cancellationToken);

    // A dismissal knows a notice by its time in whole seconds (web/src/layout/maintenanceNotice.ts).
    private static DateTime WholeSeconds(DateTime utc) => new(utc.Ticks - utc.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
}
