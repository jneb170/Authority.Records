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
[PrivilegedFunction]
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
            .Must(at => SetInstallationNoticeHandler.WholeMinute(at.UtcDateTime) > clock.GetUtcNow().UtcDateTime)
            .WithMessage("Choose a time still to come: the notice shows until then.");
    }
}

public sealed class SetInstallationNoticeHandler(IInstallationNoticeStore notices, ITenantProvider tenant, TimeProvider time)
    : IRequestHandler<SetInstallationNoticeCommand, InstallationNoticeDto>
{
    public Task<InstallationNoticeDto> Handle(SetInstallationNoticeCommand request, CancellationToken cancellationToken) =>
        notices.SetAsync(
            MaintenanceNotice.Message(request.Message)!.ReplaceLineEndings("\n"), WholeMinute(request.AtUtc.UtcDateTime), tenant.GetUserId(),
            time.GetUtcNow().UtcDateTime, request.ExpectedVersion, cancellationToken);

    // Kept as the form can send it again (minutes, and a text box's line ends): otherwise saving a notice unchanged would be a change, and
    // users would count as told from then. A minute is also what users are shown and what a release is checked to.
    internal static DateTime WholeMinute(DateTime utc) => new(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMinute, DateTimeKind.Utc);
}
