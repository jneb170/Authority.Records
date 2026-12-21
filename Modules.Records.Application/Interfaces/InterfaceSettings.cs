using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Interfaces;

/// <summary>
/// One agency's interface settings (roadmap 1G.0, D34), resolved through <see cref="AgencySettings"/> so a value
/// outside its range or a missing row reads as the catalog's default. The connection handlers read the second-person
/// rule now; the others are read by the parts of the engine that use them (keys, the sender, the content cleaner,
/// the alerts and the review queue), all through here.
/// </summary>
public sealed record InterfaceSettings(
    int ContentDays,
    int KeyGraceHours,
    int KeyLifetimeDays,
    int SendTries,
    int NoAnswerAlertMinutes,
    int QueueFlagMinutes,
    bool SecondPersonActivates)
{
    public static async Task<InterfaceSettings> ReadAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        From(await AgencySettings.ReadAsync(db, agencyId, cancellationToken));

    public static InterfaceSettings From(AgencySettings settings) => new(
        settings.EffectiveInt(ConfigurationKeys.InterfaceContentDays),
        settings.EffectiveInt(ConfigurationKeys.InterfaceKeyGraceHours),
        settings.EffectiveInt(ConfigurationKeys.InterfaceKeyLifetimeDays),
        settings.EffectiveInt(ConfigurationKeys.InterfaceSendTries),
        settings.EffectiveInt(ConfigurationKeys.InterfaceNoAnswerAlertMinutes),
        settings.EffectiveInt(ConfigurationKeys.InterfaceQueueFlagMinutes),
        string.Equals(settings.Effective(ConfigurationKeys.InterfaceSecondPersonActivates), AttachmentSettingValues.On, StringComparison.Ordinal));
}
