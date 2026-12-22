using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Configurations.Settings;

/// <summary>
/// An agency's settings, read in one query and resolved through <see cref="SettingsCatalog"/> (roadmap 1.26). New code
/// reads settings through this, rather than querying <see cref="IApplicationDbContext.AgencyConfigurations"/> and
/// parsing a value with its own fallback.
/// <para>
/// The reader of rule settings (roadmap 3.11, D3): it takes an agency and never a user, so no rule depends on who asks,
/// and it refuses an experience setting, whose value can differ by role and user. A value is resolved through the layers
/// (D6): the agency's stored value, else the state's default, else the product's; <see cref="InUse"/> says which. The
/// region joins the chain with its table (PR 4a). With no value above the agency the answer is
/// <see cref="SettingDefinition.Resolve"/>'s to the character.
/// </para>
/// </summary>
public sealed class AgencySettings
{
    private readonly IReadOnlyDictionary<string, StoredSetting> _stored;

    /// <summary>The keys that were read; null when every one was. Only these can be asked for.</summary>
    private readonly IReadOnlySet<string>? _read;

    private AgencySettings(IReadOnlyDictionary<string, StoredSetting> stored, IReadOnlySet<string>? read = null)
    {
        _stored = stored;
        _read = read;
        State = StateProfile.FromConfigValue(StoredValue(ConfigurationKeys.AgencyState));
    }

    /// <summary>The agency's state, which some defaults and legal floors follow.</summary>
    public StateProfile State { get; }

    /// <summary>
    /// Every row the agency stores, the keys the catalog does not declare included (of a bulk read, the rows of the keys it
    /// named): for the settings page and the import. Never a value to act on, as <see cref="StoredValue"/> is not.
    /// </summary>
    internal IEnumerable<StoredSetting> StoredRows => _stored.Values;

    /// <summary>
    /// The settings of an agency of the signed-in user's jurisdiction. An agency of another jurisdiction reads as one with
    /// nothing stored, and a row that was reset (soft-deleted) is not read.
    /// </summary>
    public static Task<AgencySettings> ReadAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        ReadAsync(db, agencyId, anyJurisdiction: false, cancellationToken);

    /// <summary>
    /// As <see cref="ReadAsync(IApplicationDbContext, Guid, CancellationToken)"/>, and with
    /// <paramref name="anyJurisdiction"/> past the jurisdiction filter: for an answer that must not depend on whose request
    /// asked, such as one kept for every user of the agency or given to a Super user. Only that filter is lifted, so a reset
    /// row stays out, and only the named agency is read.
    /// </summary>
    public static async Task<AgencySettings> ReadAsync(
        IApplicationDbContext db, Guid agencyId, bool anyJurisdiction, CancellationToken cancellationToken) =>
        From(await Rows(db, agencyId, anyJurisdiction).ToListAsync(cancellationToken));

    /// <summary>
    /// <see cref="ReadAsync(IApplicationDbContext, Guid, bool, CancellationToken)"/> for a caller that cannot wait: a
    /// validator, a domain policy or a permission check, which run synchronously.
    /// </summary>
    public static AgencySettings Read(IApplicationDbContext db, Guid agencyId, bool anyJurisdiction = false) =>
        From(Rows(db, agencyId, anyJurisdiction).ToList());

    /// <summary>
    /// The settings named by <paramref name="keys"/> of every agency, in one query: the bulk form, for what asks about many
    /// agencies at once (the sign-in limits, the lock sweep, the notices between agencies). See
    /// <see cref="AgencySettingsByAgency"/> for what it answers and refuses. <paramref name="anyJurisdiction"/> decides
    /// whose agencies: false for those of the signed-in user's jurisdiction, true for every jurisdiction's, which only an
    /// answer that names no agency to a user may ask for.
    /// </summary>
    public static Task<AgencySettingsByAgency> ReadEveryAgencyAsync(
        IApplicationDbContext db, IReadOnlyCollection<string> keys, bool anyJurisdiction, CancellationToken cancellationToken) =>
        ReadManyAsync(db, agencyIds: null, keys, anyJurisdiction, cancellationToken);

    /// <summary>
    /// As <see cref="ReadEveryAgencyAsync"/>, for <paramref name="agencyIds"/> alone; the answer refuses any other agency.
    /// </summary>
    public static Task<AgencySettingsByAgency> ReadAgenciesAsync(
        IApplicationDbContext db, IEnumerable<Guid> agencyIds, IReadOnlyCollection<string> keys, bool anyJurisdiction,
        CancellationToken cancellationToken) =>
        ReadManyAsync(db, agencyIds.ToHashSet(), keys, anyJurisdiction, cancellationToken);

    private static async Task<AgencySettingsByAgency> ReadManyAsync(
        IApplicationDbContext db, HashSet<Guid>? agencyIds, IReadOnlyCollection<string> keys, bool anyJurisdiction,
        CancellationToken cancellationToken)
    {
        // The state always comes with them: some defaults and floors follow it, and without its row it would read as the
        // default state.
        var read = keys.Select(k => Rule(SettingsCatalog.Get(k)).Key).Append(ConfigurationKeys.AgencyState).ToHashSet(StringComparer.Ordinal);
        if (agencyIds is { Count: 0 })
            return new AgencySettingsByAgency(new Dictionary<Guid, AgencySettings>(), new AgencySettings(NothingStored, read), agencyIds);

        var query = Table(db, anyJurisdiction).Where(c => read.Contains(c.Key));
        if (agencyIds is not null)
            query = query.Where(c => agencyIds.Contains(c.AgencyId));
        var rows = await query
            .Select(c => new { c.AgencyId, Setting = new StoredSetting(c.Key, c.Value, c.ModifiedAt ?? c.CreatedAt, c.ModifiedBy ?? c.CreatedBy) })
            .ToListAsync(cancellationToken);
        return new AgencySettingsByAgency(
            rows.GroupBy(r => r.AgencyId).ToDictionary(g => g.Key, g => new AgencySettings(ByKey(g.Select(r => r.Setting)), read)),
            new AgencySettings(NothingStored, read),
            agencyIds);
    }

    private static readonly Dictionary<string, StoredSetting> NothingStored = [];

    private static IQueryable<StoredSetting> Rows(IApplicationDbContext db, Guid agencyId, bool anyJurisdiction) =>
        Table(db, anyJurisdiction)
            .Where(c => c.AgencyId == agencyId)
            .Select(c => new StoredSetting(c.Key, c.Value, c.ModifiedAt ?? c.CreatedAt, c.ModifiedBy ?? c.CreatedBy));

    /// <summary>
    /// The one place a setting's value is read from the table. The deleted-row filter always stays on, so a reset setting is at
    /// its default. Private, so that no other code reads the table past the closed list (<c>SettingsTableAccessTests</c>).
    /// </summary>
    private static IQueryable<AgencyConfiguration> Table(IApplicationDbContext db, bool anyJurisdiction)
    {
        var rows = db.AgencyConfigurations.AsNoTracking();
        return anyJurisdiction ? rows.IgnoreQueryFilters([QueryFilterNames.Jurisdiction]) : rows;
    }

    /// <summary>For tests and callers that already hold the rows.</summary>
    public static AgencySettings From(IEnumerable<StoredSetting> rows) => new(ByKey(rows));

    private static Dictionary<string, StoredSetting> ByKey(IEnumerable<StoredSetting> rows) =>
        rows.GroupBy(r => r.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

    /// <summary>
    /// The agency's stored value of a declared setting, or null when unset: the row itself, for the screens, the export and
    /// the import that show or carry it. A value to act on is <see cref="Effective"/>.
    /// </summary>
    public string? StoredValue(string key)
    {
        SettingsCatalog.Get(key);
        return Row(key)?.Value;
    }

    /// <summary>The value the application uses: the stored value as its reader takes it, otherwise the default.</summary>
    public string? Effective(string key) => Effective(SettingsCatalog.Get(key));

    internal string? Effective(SettingDefinition definition) => Rule(definition).Resolve(Row(definition.Key)?.Value, State);

    /// <summary>
    /// <see cref="Effective"/> and the layer it came from (roadmap 3.11, D6 and D29), judged with the agency's own rules
    /// (<paramref name="context"/>): shown as "Set by" beside the value.
    /// </summary>
    public SettingInUse InUse(string key, SettingContext context) => InUse(SettingsCatalog.Get(key), context);

    internal SettingInUse InUse(SettingDefinition definition, SettingContext context) =>
        Rule(definition).InUse(Row(definition.Key)?.Value, context);

    /// <summary><see cref="Effective"/> as a whole number, for a <see cref="SettingKind.WholeNumber"/> setting.</summary>
    public int EffectiveInt(string key) =>
        int.TryParse(Effective(key), out var value)
            ? value
            : throw new InvalidOperationException($"{key} does not resolve to a whole number.");

    internal DateTime? ChangedAt(string key) => Row(key)?.ChangedAtUtc;

    /// <summary>The account that last changed the stored value; null when unset or not known (a row the application wrote).</summary>
    internal Guid? ChangedBy(string key) =>
        Row(key)?.ChangedBy is { } by && by != Guid.Empty ? by : null;

    /// <summary>
    /// The key's stored row, or null when unset. A key a bulk read did not name is refused: answered as unset, the default
    /// would pass for the agency's value, and an agency that chose a stricter one would lose it in silence.
    /// </summary>
    private StoredSetting? Row(string key) =>
        _read is null || _read.Contains(key)
            ? _stored.GetValueOrDefault(key)
            : throw new InvalidOperationException(
                $"\"{key}\" was not among the settings this read named ({string.Join(", ", _read.Order(StringComparer.Ordinal))}): name it in the read, " +
                "so that its default is not taken for the agency's own value (roadmap 3.11, D10).");

    /// <summary>D3: a rule setting, or a refusal. An experience setting is read with the user, through the user's own reader.</summary>
    private static SettingDefinition Rule(SettingDefinition definition) =>
        definition.Purpose == SettingPurpose.Rule
            ? definition
            : throw new InvalidOperationException(
                $"\"{definition.Key}\" is an experience setting, whose value can differ by role and user: read it through the user's settings, " +
                $"never through {nameof(AgencySettings)}, so that no rule depends on who asks (roadmap 3.11, D3).");
}

/// <summary>One stored setting row, with when and by whom it was last changed where that is known.</summary>
public sealed record StoredSetting(string Key, string Value, DateTime? ChangedAtUtc, Guid? ChangedBy = null);
