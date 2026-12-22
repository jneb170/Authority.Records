using System.Text.Json;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Commands;

/// <summary>
/// The change row for a jurisdiction setting that raises no event (the keyboard shortcuts, the Google Maps key:
/// <see cref="JurisdictionConfiguration"/>, <see cref="Modules.Records.Domain.Entities.JurisdictionSetting"/>), written in the same save as the setting
/// (roadmap 1.4 PR 4c). Without it a
/// setting change was in the trail only through its request's access row, which is written apart from the change and
/// can be lost with it (D10). A row is written only when something changed.
/// </summary>
/// <remarks>
/// The settings are the jurisdiction's, shared by each of its agencies, so the row has no agency: every agency's audit
/// readers in the jurisdiction see who changed what they use, as D19 tells each of a jurisdiction's agencies about a
/// change to it. The actor is still the user who made the change.
/// </remarks>
internal static class JurisdictionSettingChangeRows
{
    /// <summary>The <c>RecordType</c> of a configuration change row, as the name auto-linking setting's is.</summary>
    public const string RecordType = "Configuration";

    public static AuditLogReadModel Create(
        JurisdictionConfiguration config, ITenantProvider tenant, string eventType, string severity, string message, object payload)
    {
        var userId = tenant.GetUserId();
        return AuditLogReadModel.Create(
            id: Guid.NewGuid(),
            eventId: Guid.NewGuid(),
            eventType: eventType,
            severity: severity,
            occurredOnUtc: DateTime.UtcNow,
            jurisdictionId: config.JurisdictionId,
            aggregateId: config.Id,
            aggregateVersion: 0,
            recordType: RecordType,
            actionType: "Updated",
            userId: userId == Guid.Empty ? null : userId,
            message: message,
            payload: JsonSerializer.Serialize(payload),
            agencyId: null);
    }
}
