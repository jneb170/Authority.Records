using System.Text.Json;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Commands;

/// <summary>
/// The change row for a jurisdiction setting that raises no event (a region's value, <see cref="Modules.Records.Domain.Entities.JurisdictionSetting"/>,
/// and the Google Maps key, <see cref="JurisdictionConfiguration"/>), written in the same save as the setting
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

    /// <summary>How much of a value a change row keeps: a shortcut copied from the old columns can be any text up to 500 characters.</summary>
    private const int MaxValueKept = 64;

    /// <summary>A value as its change row keeps it, scrubbed as typed text, since an old one was stored before it had rules.</summary>
    public static string Kept(string value, IAuditIdentifierTokenizer tokenizer) =>
        AuditCriteria.ScrubFreeText(value.Length <= MaxValueKept ? value : value[..MaxValueKept], tokenizer);

    /// <param name="agencyId">The one agency the row is about, for its own trail; none for what every agency of the region uses.</param>
    public static AuditLogReadModel Create(
        Guid jurisdictionId, Guid rowId, ITenantProvider tenant, string eventType, string severity, string message, object payload,
        Guid? agencyId = null)
    {
        var userId = tenant.GetUserId();
        return AuditLogReadModel.Create(
            id: Guid.NewGuid(),
            eventId: Guid.NewGuid(),
            eventType: eventType,
            severity: severity,
            occurredOnUtc: DateTime.UtcNow,
            jurisdictionId: jurisdictionId,
            aggregateId: rowId,
            aggregateVersion: 0,
            recordType: RecordType,
            actionType: "Updated",
            userId: userId == Guid.Empty ? null : userId,
            message: message,
            payload: JsonSerializer.Serialize(payload),
            agencyId: agencyId);
    }
}
