using Modules.Records.Application.Admin;
using Modules.Records.Application.Admin.Commands.AcknowledgeAuditAlert;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Admin.Commands.SetAuditSettings;
using Modules.Records.Application.Admin.Commands.VerifyAuditIntegrity;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Admin.Queries.GetAuditSettings;
using Modules.Records.Application.Admin.Queries.GetAuditStatus;

namespace Modules.Records.UI.Services;

public interface IAdminService
{
    Task<RebuildReadModelsResult> RebuildReadModelsAsync();
    Task<AuditLogQueryResult> GetJurisdictionAuditLogsAsync(AuditLogSearchRequest request);
    Task<AuditLogQueryResult> GetSuperAuditLogsAsync(AuditLogSearchRequest request);

    // The Logs pages' integrity panel (roadmap 1.4 PR 6c): the same requests /api/v1/audit sends, and Super's own.
    Task<AuditStatusView> GetAuditStatusAsync();
    Task<AuditStatusView> GetSuperAuditStatusAsync();
    Task<AuditVerificationView> VerifyAuditIntegrityAsync();
    Task<AuditAlertAcknowledged> AcknowledgeAuditAlertAsync(Guid alertId, string reason);
    Task<AuditAlertAcknowledged> AcknowledgeSuperAuditAlertAsync(Guid alertId, string reason);
    Task<AuditSettingsView> GetAuditSettingsAsync();
    Task<AuditSettings> SetAuditSettingsAsync(SetAuditSettingsCommand command);
}
