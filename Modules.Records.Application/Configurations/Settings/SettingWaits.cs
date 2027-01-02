using System.Globalization;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Configurations.Settings;

/// <summary>A change of a setting that has not taken effect yet (roadmap 1.11, D27).</summary>
/// <param name="Value">The value the setting takes, or null when it goes back to its default.</param>
public sealed record WaitingChange(string? Value, DateTime TakesEffectAtUtc)
{
    /// <summary>The stored form: when, then a space and the value; the time alone for a reset.</summary>
    public override string ToString() => Value is null ? WaitTime.Write(TakesEffectAtUtc) : $"{WaitTime.Write(TakesEffectAtUtc)} {Value}";

    /// <summary>The change <paramref name="stored"/> writes, or null when it cannot be read, so that nothing is loosened by it.</summary>
    public static WaitingChange? Find(string? stored)
    {
        if (stored is null)
            return null;
        var space = stored.IndexOf(' ');
        return WaitTime.Find(space < 0 ? stored : stored[..space]) is { } at
            ? new WaitingChange(space < 0 ? null : stored[(space + 1)..], at)
            : null;
    }
}

/// <summary>
/// A state the agency left while it held evidence (roadmap 1.11, D27; owner, 9 December 2026): its evidence rules apply beside the new
/// state's until <paramref name="UntilUtc"/>. One of <see cref="ConfigurationKeys.EvidenceFormerStates"/>, or, for the state's records
/// schedule, of <see cref="ConfigurationKeys.RetentionFormerStates"/> (roadmap 1.20R, D6).
/// </summary>
public sealed record FormerState(string Code, DateTime UntilUtc)
{
    public static string? Write(IEnumerable<FormerState> states)
    {
        var text = string.Join(",", states.Select(s => $"{s.Code} {WaitTime.Write(s.UntilUtc)}"));
        return text.Length == 0 ? null : text;
    }

    public static IReadOnlyList<FormerState> Read(string? stored) =>
        (stored ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(part => part.Split(' ', 2))
        .Where(p => p.Length == 2 && UsStates.Normalize(p[0]) == p[0] && WaitTime.Find(p[1]) is not null)
        .Select(p => new FormerState(p[0], WaitTime.Find(p[1])!.Value))
        .ToList();

    /// <summary>
    /// The former states once the agency moves to <paramref name="to"/>: <paramref name="before"/>, whose time has not run out, and the state
    /// it leaves where that has rules of its own (<paramref name="leftHasRules"/>). A state it comes back to is no former one.
    /// </summary>
    internal static string? After(IEnumerable<FormerState> before, AgencySettings settings, bool leftHasRules, StateProfile to)
    {
        var former = before.Where(s => s.Code != settings.State.Code && s.Code != to.Code);
        if (leftHasRules)
            former = former.Append(new FormerState(settings.State.Code, settings.ReadAtUtc + SettingWaits.Wait));
        return Write(former) is { Length: > ConfigurationKeys.MaxValueLength }
            ? throw new ValidationException([new ValidationFailure("Value",
                $"The agency's state has changed too many times in {SettingWaits.Wait.Days} days, and the rules of each state it left still apply. Change it once the first of them has run out.")])
            : Write(former);
    }

    /// <summary>Writes <paramref name="states"/> under <paramref name="key"/>, for the caller to save with the state itself.</summary>
    internal static async Task KeepAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, Guid userId, string key, string? states, bool imported,
        CancellationToken cancellationToken)
    {
        var rows = await db.AgencyConfigurations
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(c => c.AgencyId == agencyId && c.Key == key)
            .OrderBy(c => c.IsDeleted)
            .ToListAsync(cancellationToken);
        SettingWaits.Put(db, jurisdictionId, agencyId, userId, key, states, rows, imported);
    }
}

/// <summary>How a time is written inside a setting's value: a UTC instant to the second.</summary>
internal static class WaitTime
{
    private const string Format = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    public static string Write(DateTime utc) => utc.ToString(Format, CultureInfo.InvariantCulture);

    public static DateTime? Find(string text) =>
        DateTime.TryParseExact(text, Format, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc)
            ? utc
            : null;
}

/// <summary>
/// The wait on a setting whose loosening does not take effect at once (roadmap 1.11, D27; <see cref="SettingDefinition.Loosening"/>):
/// how long evidence is kept, who witnesses its intake and what class it takes, and how long records are kept (roadmap 1.20R, D6). One
/// person with the right to change them could otherwise make evidence disposable and dispose of it the same afternoon.
/// <para>
/// The setting's own row always holds the value in use, and the change waits in the setting named by
/// <see cref="LooseningWait.WaitingKey"/>. <see cref="AgencySettings"/> reads the change in place of the row once its time has come, so
/// every reader agrees and nothing has to run at that hour; the next save tidies the rows. A release that does not know the wait reads
/// the own row alone: the stricter value.
/// </para>
/// </summary>
public static class SettingWaits
{
    /// <summary>How long a loosening waits, and how long a state's evidence rules and records schedule outlast the agency's leaving it (D27).</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromDays(30);

    /// <summary>The settings whose loosening waits, the categories' classes last: what loosens them is judged by the others.</summary>
    internal static IReadOnlyList<SettingDefinition> Delayed => DelayedSettings.Value;

    private static readonly Lazy<IReadOnlyList<SettingDefinition>> DelayedSettings =
        new(() => SettingsCatalog.All.Where(d => d.Loosening is not null).OrderBy(d => d.Key == ConfigurationKeys.EvidenceCategoryClasses).ToList());

    /// <summary>The setting whose waiting change <paramref name="key"/> holds, or null when it holds none.</summary>
    public static SettingDefinition? WaitsFor(string key) => Delayed.FirstOrDefault(d => d.Loosening!.WaitingKey == key);

    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>
    /// One save of these settings at a time in this process, so that a loosening is judged against the value in use and never against one
    /// another save has just made stricter: dispose the result when the save is done. Not re-entrant.
    /// </summary>
    internal static async Task<IDisposable> SerializeAsync(CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken);
        return new Release();
    }

    private sealed class Release : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                Gate.Release();
        }
    }

    /// <summary>
    /// The stored rows as they stand at <paramref name="nowUtc"/>: a change whose time has come in place of its setting's own row, and
    /// the changes still waiting, by setting.
    /// </summary>
    internal static (IReadOnlyDictionary<string, StoredSetting> Stored, IReadOnlyDictionary<string, WaitingChange> Waiting) Read(
        IReadOnlyDictionary<string, StoredSetting> stored, DateTime nowUtc)
    {
        Dictionary<string, StoredSetting>? now = null;
        var waiting = new Dictionary<string, WaitingChange>(StringComparer.Ordinal);
        foreach (var definition in Delayed)
        {
            if (!stored.TryGetValue(definition.Loosening!.WaitingKey, out var row) || WaitingChange.Find(row.Value) is not { } change)
                continue;
            if (change.TakesEffectAtUtc > nowUtc)
            {
                waiting[definition.Key] = change;
                continue;
            }
            now ??= new Dictionary<string, StoredSetting>(stored, StringComparer.Ordinal);
            now.Remove(row.Key);
            if (change.Value is null)
                now.Remove(definition.Key);
            else
                now[definition.Key] = row with { Key = definition.Key, Value = change.Value };
        }
        return (now ?? stored, waiting);
    }

    /// <summary>
    /// The value of a setting whose loosening waits as it is used now, and as it will be once a change that waits takes effect: another
    /// setting judged by it is judged by both, or a change saved late in the wait would have next to none of its own.
    /// </summary>
    internal static IReadOnlyList<string?> NowAndLater(AgencySettings settings, string key) =>
        settings.Waiting(key) is { } waiting
            ? [settings.Effective(key), SettingsCatalog.Get(key).Resolve(waiting.Value, settings.State)]
            : [settings.Effective(key)];

    /// <summary>What a save leaves stored: the setting's own value (null for none) and the change that waits (null for none).</summary>
    internal sealed record Move(string? Own, WaitingChange? Waiting, bool ChangesAnything, bool StartsAWait, bool WithdrawsAWait);

    /// <summary>
    /// What storing <paramref name="value"/>, canonical and checked, does (null: a reset to the default). What it tightens takes effect
    /// at once. What it loosens waits; a second loosening replaces the first and starts the wait again, while saving the value that waits
    /// already changes nothing. A change that loosens nothing takes effect at once and withdraws the one that waited.
    /// </summary>
    /// <param name="state">The state whose floors apply: the agency's, or the one an import moves it to.</param>
    internal static Move Plan(SettingDefinition definition, AgencySettings settings, string? value, StateProfile state)
    {
        var own = settings.StoredValue(definition.Key);
        var waiting = settings.Waiting(definition.Key);
        var from = definition.Resolve(own, state)!;
        var to = definition.Resolve(value, state)!;
        var kept = definition.Loosening!.KeptMeanwhile(from, to, settings);
        if (string.Equals(kept, to, StringComparison.Ordinal))
            return new Move(value, null, waiting is not null || !string.Equals(own, value, StringComparison.Ordinal), StartsAWait: false, waiting is not null);

        var keptOwn = string.Equals(kept, from, StringComparison.Ordinal) ? own : kept;
        var same = waiting is not null && string.Equals(waiting.Value, value, StringComparison.Ordinal);
        return new Move(
            keptOwn, same ? waiting : new WaitingChange(value, settings.ReadAtUtc + Wait),
            !same || !string.Equals(own, keptOwn, StringComparison.Ordinal), StartsAWait: !same, WithdrawsAWait: false);
    }

    /// <summary>
    /// <see cref="Plan"/> for the values one import brings, by setting, canonical and checked (null: a reset): each judged by the others as
    /// the import leaves them.
    /// </summary>
    internal static IReadOnlyDictionary<string, Move> PlanTogether(
        AgencySettings settings, IReadOnlyDictionary<string, string?> values, StateProfile state)
    {
        var moves = new Dictionary<string, Move>(StringComparer.Ordinal);
        foreach (var definition in Delayed)
        {
            if (!values.TryGetValue(definition.Key, out var value))
                continue;
            moves[definition.Key] = Plan(definition, settings, value, state);
            settings = settings.With(definition, moves[definition.Key]);
        }
        return moves;
    }

    /// <summary>
    /// Why a loosening of the setting to <paramref name="value"/> cannot be stored, or null: the time it waits for takes room too, and
    /// the stricter mix that applies meanwhile can be longer than both values it is made of (roadmap 1.20R, D6).
    /// </summary>
    internal static string? Refusal(SettingDefinition definition, Move move) =>
        move.Waiting is { } waiting && waiting.ToString().Length > ConfigurationKeys.MaxValueLength
            ? $"{definition.Title} can be at most {ConfigurationKeys.MaxValueLength - WaitTime.Write(default).Length - 1} characters when the change " +
              $"loosens it, because the change waits {Wait.Days} days and is stored with the day it takes effect."
            : move.Own is { Length: > ConfigurationKeys.MaxValueLength }
                ? $"{definition.Title} can't be saved like this: for the {Wait.Days} days the change waits, the stricter of the old and the new " +
                  $"value applies, and written out that is longer than {ConfigurationKeys.MaxValueLength} characters. Use shorter text in it."
                : null;

    /// <summary>
    /// Stores <paramref name="value"/>, canonical and checked (null: a reset), by <see cref="Plan"/> and saves. Gives the id of the row
    /// that holds the setting, or of the change that waits where the setting has no row of its own.
    /// </summary>
    internal static async Task<Guid> SaveAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, Guid userId, SettingDefinition definition, string? value,
        CancellationToken cancellationToken)
    {
        using var serialized = await SerializeAsync(cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var move = Plan(definition, settings, value, settings.State);
        if (Refusal(definition, move) is { } refusal)
            throw new ValidationException([new ValidationFailure("Value", refusal)]);
        var rows = await RowsAsync(db, agencyId, [definition], cancellationToken);
        Apply(db, jurisdictionId, agencyId, userId, definition, move, rows, imported: false);
        await db.SaveChangesAsync(cancellationToken);
        return (rows.Find(r => r.Key == definition.Key && !r.IsDeleted) ?? rows.Find(r => r.Key == definition.Loosening!.WaitingKey && !r.IsDeleted))?.Id
               ?? Guid.Empty;
    }

    /// <summary>
    /// The rows of the settings and of the changes that wait for them, deleted ones included: the unique index still holds a reset
    /// setting's row, which is restored rather than a second one added.
    /// </summary>
    internal static async Task<List<AgencyConfiguration>> RowsAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyCollection<SettingDefinition> definitions, CancellationToken cancellationToken)
    {
        var keys = definitions.SelectMany(d => new[] { d.Key, d.Loosening!.WaitingKey }).ToList();
        return keys.Count == 0
            ? []
            : await db.AgencyConfigurations
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(c => c.AgencyId == agencyId && keys.Contains(c.Key))
                .OrderBy(c => c.IsDeleted)
                .ToListAsync(cancellationToken);
    }

    /// <summary>Brings both of a setting's rows to what <paramref name="move"/> leaves, touching only one that differs. Does not save.</summary>
    internal static void Apply(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, Guid userId, SettingDefinition definition, Move move,
        List<AgencyConfiguration> rows, bool imported)
    {
        Put(db, jurisdictionId, agencyId, userId, definition.Key, move.Own, rows, imported);
        Put(db, jurisdictionId, agencyId, userId, definition.Loosening!.WaitingKey, move.Waiting?.ToString(), rows, imported);
    }

    /// <summary>Stores <paramref name="value"/> under <paramref name="key"/>, or removes the row for null, where that changes it. Does not save.</summary>
    internal static void Put(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, Guid userId, string key, string? value,
        List<AgencyConfiguration> rows, bool imported)
    {
        var row = rows.Find(r => r.Key == key);
        var stored = row is { IsDeleted: false } ? row.Value : null;
        if (string.Equals(stored, value, StringComparison.Ordinal))
            return;
        if (row is null)
        {
            row = imported
                ? AgencyConfiguration.Imported(jurisdictionId, agencyId, key, value!)
                : new AgencyConfiguration(jurisdictionId, agencyId, key, value!);
            db.AgencyConfigurations.Add(row);
            rows.Add(row);
        }
        else if (imported)
        {
            row.ApplyImported(value, userId);
        }
        else if (value is null)
        {
            row.SoftDelete(userId);
        }
        else
        {
            row.RestoreWith(value, userId);
        }
    }
}
