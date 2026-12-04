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

        var before = Shortcuts(config);
        config.UpdateHotkeys(request.HotkeyNew, request.HotkeyModify, request.HotkeySave, request.HotkeyRelease);
        var changed = Shortcuts(config)
            .Zip(before, (now, was) => (now.Name, From: was.Value, To: now.Value))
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

    private static IEnumerable<(string Name, string? Value)> Shortcuts(JurisdictionConfiguration config) =>
    [
        ("New", config.HotkeyNew),
        ("Modify", config.HotkeyModify),
        ("Save", config.HotkeySave),
        ("Release", config.HotkeyRelease),
    ];

    /// <summary>The value as the row keeps it; null is the application's default shortcut.</summary>
    private string? Kept(string? value) =>
        value is null ? null : AuditCriteria.ScrubFreeText(value.Length <= MaxShortcutLength ? value : value[..MaxShortcutLength], tokenizer);
}
