using MediatR;
using Modules.Records.Application.Admin;
using Modules.Records.Application.Admin.Commands.AcknowledgeAuditAlert;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Admin.Commands.SetAuditSettings;
using Modules.Records.Application.Admin.Commands.VerifyAuditIntegrity;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Admin.Queries.GetAuditSettings;
using Modules.Records.Application.Admin.Queries.GetAuditStatus;

namespace Modules.Records.UI.Services;

public sealed class AdminService : IAdminService
{
    private readonly ISender _sender;

    public AdminService(ISender sender) => _sender = sender;

    public Task<RebuildReadModelsResult> RebuildReadModelsAsync() =>
        _sender.Send(new RebuildReadModelsCommand());

    public Task<AuditLogQueryResult> GetJurisdictionAuditLogsAsync(AuditLogSearchRequest request) =>
        _sender.Send(new GetJurisdictionAuditLogsQuery(request));

    public Task<AuditLogQueryResult> GetSuperAuditLogsAsync(AuditLogSearchRequest request) =>
        _sender.Send(new GetSuperAuditLogsQuery(request));

    public Task<AuditStatusView> GetAuditStatusAsync() =>
        _sender.Send(new GetAuditStatusQuery());

    public Task<AuditStatusView> GetSuperAuditStatusAsync() =>
        _sender.Send(new GetSuperAuditStatusQuery());

    public Task<AuditVerificationView> VerifyAuditIntegrityAsync() =>
        _sender.Send(new VerifyAuditIntegrityCommand());

    public Task<AuditAlertAcknowledged> AcknowledgeAuditAlertAsync(Guid alertId, string reason) =>
        _sender.Send(new AcknowledgeAuditAlertCommand(alertId, reason));

    public Task<AuditAlertAcknowledged> AcknowledgeSuperAuditAlertAsync(Guid alertId, string reason) =>
        _sender.Send(new AcknowledgeSuperAuditAlertCommand(alertId, reason));

    public Task<AuditSettingsView> GetAuditSettingsAsync() =>
        _sender.Send(new GetAuditSettingsQuery());

    public Task<AuditSettings> SetAuditSettingsAsync(SetAuditSettingsCommand command) =>
        _sender.Send(command);
}
