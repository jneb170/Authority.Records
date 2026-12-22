using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Commands.UpdateJurisdictionHotkeys;

/// <summary>
/// Saves the jurisdiction's shortcut overrides, and a change row naming each shortcut that changed, from and to, in the
/// same save (roadmap 1.4 PR 4c). A shortcut is a key combination, not a secret, so its value is kept, scrubbed as typed
/// text since the command carries whatever its caller sent.
/// <para>
/// Each is the region's value of a setting (roadmap 3.11, D12), read from its row. The old column is written in the same
/// save until PR 4b drops it, so that the previous image, which reads the column, still sees the change (D14).
/// </para>
/// </summary>
public sealed class UpdateJurisdictionHotkeysHandler(
    IApplicationDbContext dbContext,
    ITenantProvider tenantProvider,
    IAuditIdentifierTokenizer tokenizer) : IRequestHandler<UpdateJurisdictionHotkeysCommand>
{
    /// <summary>How much of a shortcut's value the change row keeps.</summary>
    private const int MaxShortcutLength = 64;

    public async Task Handle(UpdateJurisdictionHotkeysCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var config = await dbContext.JurisdictionConfigurations
            .FirstOrDefaultAsync(x => x.JurisdictionId == jurisdictionId, cancellationToken);

        if (config is null)
        {
            config = new JurisdictionConfiguration(jurisdictionId, false, false);
            dbContext.JurisdictionConfigurations.Add(config);
        }

        var rows = await RegionSettingRows.LoadAsync(
            dbContext, jurisdictionId, Shortcuts(config).Select(s => s.Key).ToList(), cancellationToken);
        var before = Shortcuts(config).Select(s => InUseBefore(rows, s.Key, s.Value)).ToList();
        config.UpdateHotkeys(request.HotkeyNew, request.HotkeyModify, request.HotkeySave, request.HotkeyRelease);
        foreach (var (_, key, value) in Shortcuts(config))
            rows.Set(key, value, tenantProvider.GetUserId());
        var changed = Shortcuts(config)
            .Zip(before, (now, was) => (now.Name, From: was, To: now.Value))
            .Where(s => !string.Equals(s.From, s.To, StringComparison.Ordinal))
            .ToList();

        if (changed.Count > 0)
        {
            dbContext.AuditLogReadModels.Add(JurisdictionSettingChangeRows.Create(
                config, tenantProvider,
                eventType: "JurisdictionHotkeysChanged",
                severity: "Information",
                message: $"Keyboard shortcuts changed: {string.Join(", ", changed.Select(s => s.Name))}.",
                payload: new
                {
                    Changed = changed.ToDictionary(
                        s => s.Name,
                        s => new { From = Kept(s.From), To = Kept(s.To) }),
                }));
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static IReadOnlyList<(string Name, string Key, string? Value)> Shortcuts(JurisdictionConfiguration config) =>
    [
        ("New", ConfigurationKeys.HotkeyNew, config.HotkeyNew),
        ("Modify", ConfigurationKeys.HotkeyModify, config.HotkeyModify),
        ("Save", ConfigurationKeys.HotkeySave, config.HotkeySave),
        ("Release", ConfigurationKeys.HotkeyRelease, config.HotkeyRelease),
    ];

    /// <summary>
    /// The shortcut before this save, as its change row names it: the row's, which is the one in use. With no row it is the
    /// application's default, named when the column says it was chosen. The two differ only after the previous image ran on
    /// this database and changed the column alone.
    /// </summary>
    private static string? InUseBefore(RegionSettingRows rows, string key, string? column) =>
        rows.Value(key) ?? (RegionSettingRows.IsDefault(key, column) ? column : null);

    /// <summary>The value as the row keeps it; null is the application's default shortcut.</summary>
    private string? Kept(string? value) =>
        value is null ? null : AuditCriteria.ScrubFreeText(value.Length <= MaxShortcutLength ? value : value[..MaxShortcutLength], tokenizer);
}
