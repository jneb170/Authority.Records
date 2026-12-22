using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Hotkeys;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Configurations.Mine;

/// <summary>
/// The one path a person's own settings change by (roadmap 3.11, D25 to D28), whichever route asked: <c>/me/settings</c>, or
/// <c>/me/hotkeys</c> for its last release. The values have been through their settings' rules; what is judged here is what
/// depends on the layers above and on the person's other values: a lock, and two shortcuts with the same keys.
/// </summary>
internal static class OwnSettings
{
    /// <summary>The audit row's <c>RecordType</c>: a person's own preference, not a record.</summary>
    public const string RecordType = "UserPreference";

    /// <param name="field">The field of the request that holds the value of the change at an index, for a refusal of it.</param>
    /// <returns>What the person has after the change.</returns>
    public static async Task<MySettings> ChangeAsync(
        IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyRolePermissions roles,
        IReadOnlyList<MySettingChange> changes, Func<int, string> field, CancellationToken cancellationToken)
    {
        SharedDemoAccount.RefuseOwnSettings(currentUser);

        var me = tenant.GetUserId();
        var region = MySettings.RegionOf(tenant);
        var mine = await MySettings.ReadMineAsync(db, tenant, currentUser, roles, cancellationToken);
        var rows = await MySettings.OwnRows(db, region, me).ToListAsync(cancellationToken);
        var before = rows.ToDictionary(r => r.Key, r => r.Value, StringComparer.Ordinal);
        var wanted = changes.Select(c => (Setting: SettingsCatalog.Get(c.Key), To: Wanted(c, mine))).ToList();
        EnsureUsable(mine, before, wanted, field);

        var changed = new Dictionary<string, object>(StringComparer.Ordinal);
        var now = DateTime.UtcNow;
        foreach (var (definition, to) in wanted)
        {
            var row = rows.FirstOrDefault(r => r.Key == definition.Key);
            if (string.Equals(row?.Value, to, StringComparison.Ordinal))
                continue;
            changed[definition.Title] = new { From = row?.Value, To = to };
            if (row is null)
                db.UserSettings.Add(new UserSetting(region ?? Guid.Empty, me, definition.Key, to!, now));
            else if (to is null)
                db.UserSettings.Remove(row);
            else
                row.Change(to, now);
        }
        if (changed.Count == 0)
            return mine;

        // A preference of the person's own (D28). Somebody working in no agency gives the row neither agency nor region, so it
        // is not shown to every agency of the region as one of its own.
        var (jurisdictionId, agencyId, _) = AuditActor.Of(tenant);
        db.AuditLogReadModels.Add(AuditLogReadModel.Create(
            id: Guid.NewGuid(),
            eventId: Guid.NewGuid(),
            eventType: "UserSettingsChanged",
            severity: "Information",
            occurredOnUtc: now,
            jurisdictionId: jurisdictionId,
            aggregateId: me,
            aggregateVersion: 0,
            recordType: RecordType,
            actionType: "Updated",
            userId: me,
            message: $"Own settings changed: {string.Join(", ", changed.Keys)}.",
            payload: JsonSerializer.Serialize(new { Changed = changed }),
            agencyId: agencyId));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // The same person saved from another device at the same moment (the unique key, or a row changed or removed). Theirs
            // came first: when it says the same, there is nothing left to do, and when it says otherwise this one is refused,
            // to be made again. With nothing changed since the read, the database failed for another reason.
            var stored = await MySettings.OwnRows(db, region, me).AsNoTracking()
                .ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.Ordinal, cancellationToken);
            if (wanted.Any(w => stored.GetValueOrDefault(w.Setting.Key) != w.To))
            {
                if (wanted.Any(w => stored.GetValueOrDefault(w.Setting.Key) != before.GetValueOrDefault(w.Setting.Key)))
                    throw new RecordVersionConflictException("setting of yours");
                throw;
            }
        }
        return await MySettings.ReadMineAsync(db, tenant, currentUser, roles, cancellationToken);
    }

    /// <summary>
    /// The value to keep, or null for none: what the person would have anyway is no choice of their own (D36). But not of a setting
    /// an agency may hold: what this one gives another may not, and the person's own is one for all of them (D25).
    /// </summary>
    private static string? Wanted(MySettingChange change, MySettings mine)
    {
        if (string.IsNullOrWhiteSpace(change.Value))
            return null;
        var definition = SettingsCatalog.Get(change.Key);
        var to = definition.Canonical(change.Value);
        return !definition.Layers.HasFlag(SettingLayers.Agency) && definition.SameValue(to, mine.WithoutOwn(definition).Value) ? null : to;
    }

    /// <summary>
    /// Refuses a value a lock would keep out of use (D7, D20), a screen the person can't open, and a change that leaves two of the person's actions with the same
    /// keys. A value sent as it is stored is no change and is not judged, so what a lock or another agency's keys put aside is kept
    /// while something else is saved. Two actions that share the agency's own keys are the agency's to part.
    /// </summary>
    private static void EnsureUsable(
        MySettings mine, IReadOnlyDictionary<string, string> before,
        IReadOnlyList<(SettingDefinition Setting, string? To)> wanted, Func<int, string> field)
    {
        var after = mine.WithOwn(wanted.ToDictionary(w => w.Setting.Key, w => w.To, StringComparer.Ordinal));
        var failures = new List<ValidationFailure>();
        for (var i = 0; i < wanted.Count; i++)
        {
            var (setting, to) = wanted[i];
            if (before.GetValueOrDefault(setting.Key) == to)
                continue;
            var refusal = to is not null && mine.LockedBy(setting) is { } by
                ? $"{Whose(by)} has set \"{setting.Title}\" to {setting.Shown(mine.WithoutOwn(setting).Value)} and locked it, so you can't choose your own."
                : to is not null && !mine.CanOpen(setting, to)
                ? $"You can't open {setting.Shown(to)}, so you can't choose it for \"{setting.Title}\"."
                : setting.Kind == SettingKind.KeyCombination ? SharedKeys(setting, to)
                : null;
            if (refusal is not null)
                failures.Add(new ValidationFailure(field(i), refusal));
        }
        if (failures.Count > 0)
            throw new ValidationException(failures);

        string? SharedKeys(SettingDefinition shortcut, string? to)
        {
            // By what they chose, so that both of two choices with the same keys say so; and by what they press here, where one of
            // theirs another agency's keys put aside has gone back to keys this change asks for.
            if (to is not null)
                return AgencyShortcuts.Shared(shortcut.Key, to, key => Chosen(SettingsCatalog.Get(key)) ?? after.WithoutOwn(SettingsCatalog.Get(key)).Value!)
                    ?? (after.KeysTakenBy(shortcut) is { } taken ? AgencyShortcuts.AlreadyUsed(to, taken) : null);
            // Going back, where one of theirs that is in use goes: only keys they chose for another action are in the way.
            if (mine.InUse(shortcut).Source != SettingSource.User)
                return null;
            var back = after.WithoutOwn(shortcut).Value!;
            return AgencyShortcuts.HeldBy(shortcut.Key, back, key => Chosen(SettingsCatalog.Get(key)) ?? "") is { } by
                ? $"{AgencyShortcuts.Label(shortcut)} would go back to {back}, which you chose for {AgencyShortcuts.Label(by)}. Change {AgencyShortcuts.Label(by)} first."
                : null;
        }

        // A role's value is the agency's to give and to lock.
        static string Whose(SettingSource by) => by == SettingSource.Region ? "Your region" : "Your agency";

        string? Chosen(SettingDefinition shortcut) => after.LockedBy(shortcut) is null ? after.Own(shortcut) : null;
    }
}
