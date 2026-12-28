using System.Globalization;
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
/// <param name="CallDays">Null until the agency sets it: no call is deleted.</param>
/// <param name="CallDraftDays">How many days after a call a draft report is still started, on a connection whose rule has them started (D17).</param>
/// <param name="AcceptLockWaitMinutes">How long the engine looks again for a report somebody is editing before it leaves a correction to a person (PR 22).</param>
public sealed record InterfaceSettings(
    int ContentDays,
    int? CallDays,
    int KeyGraceHours,
    int KeyLifetimeDays,
    int SendTries,
    int NoAnswerAlertMinutes,
    int AlertDays,
    int QueueFlagMinutes,
    bool SecondPersonActivates,
    int CallDraftDays,
    int AcceptLockWaitMinutes)
{
    public static async Task<InterfaceSettings> ReadAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        From(await AgencySettings.ReadAsync(db, agencyId, cancellationToken));

    public static InterfaceSettings From(AgencySettings settings) => new(
        settings.EffectiveInt(ConfigurationKeys.InterfaceContentDays),
        settings.Effective(ConfigurationKeys.InterfaceCallDays) is { } days ? int.Parse(days, CultureInfo.InvariantCulture) : null,
        settings.EffectiveInt(ConfigurationKeys.InterfaceKeyGraceHours),
        settings.EffectiveInt(ConfigurationKeys.InterfaceKeyLifetimeDays),
        settings.EffectiveInt(ConfigurationKeys.InterfaceSendTries),
        settings.EffectiveInt(ConfigurationKeys.InterfaceNoAnswerAlertMinutes),
        settings.EffectiveInt(ConfigurationKeys.InterfaceAlertDays),
        settings.EffectiveInt(ConfigurationKeys.InterfaceQueueFlagMinutes),
        string.Equals(settings.Effective(ConfigurationKeys.InterfaceSecondPersonActivates), AttachmentSettingValues.On, StringComparison.Ordinal),
        settings.EffectiveInt(ConfigurationKeys.InterfaceCallDraftDays),
        settings.EffectiveInt(ConfigurationKeys.InterfaceAcceptLockWaitMinutes));
}
