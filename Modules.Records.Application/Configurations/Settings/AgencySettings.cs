using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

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

    private AgencySettings(IReadOnlyDictionary<string, StoredSetting> stored)
    {
        _stored = stored;
        State = StateProfile.FromConfigValue(StoredValue(ConfigurationKeys.AgencyState));
    }

    /// <summary>The agency's state, which some defaults and legal floors follow.</summary>
    public StateProfile State { get; }

    /// <summary>Every stored row, the keys the catalog does not declare included.</summary>
    public IEnumerable<StoredSetting> Stored => _stored.Values;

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

    private static IQueryable<StoredSetting> Rows(IApplicationDbContext db, Guid agencyId, bool anyJurisdiction)
    {
        var rows = db.AgencyConfigurations.AsNoTracking();
        if (anyJurisdiction)
            rows = rows.IgnoreQueryFilters([QueryFilterNames.Jurisdiction]);
        return rows
            .Where(c => c.AgencyId == agencyId)
            .Select(c => new StoredSetting(c.Key, c.Value, c.ModifiedAt ?? c.CreatedAt, c.ModifiedBy ?? c.CreatedBy));
    }

    /// <summary>For tests and callers that already hold the rows.</summary>
    public static AgencySettings From(IEnumerable<StoredSetting> rows) =>
        new(rows.GroupBy(r => r.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal));

    /// <summary>
    /// The agency's stored value of a declared setting, or null when unset: the row itself, for the screens, the export and
    /// the import that show or carry it. A value to act on is <see cref="Effective"/>.
    /// </summary>
    public string? StoredValue(string key)
    {
        SettingsCatalog.Get(key);
        return _stored.TryGetValue(key, out var row) ? row.Value : null;
    }

    /// <summary>The value the application uses: the stored value as its reader takes it, otherwise the default.</summary>
    public string? Effective(string key) => Effective(SettingsCatalog.Get(key));

    internal string? Effective(SettingDefinition definition) => Rule(definition).Resolve(Row(definition.Key), State);

    /// <summary>
    /// <see cref="Effective"/> and the layer it came from (roadmap 3.11, D6 and D29), judged with the agency's own rules
    /// (<paramref name="context"/>): shown as "Set by" beside the value.
    /// </summary>
    public SettingInUse InUse(string key, SettingContext context) => InUse(SettingsCatalog.Get(key), context);

    internal SettingInUse InUse(SettingDefinition definition, SettingContext context) =>
        Rule(definition).InUse(Row(definition.Key), context);

    /// <summary><see cref="Effective"/> as a whole number, for a <see cref="SettingKind.WholeNumber"/> setting.</summary>
    public int EffectiveInt(string key) =>
        int.TryParse(Effective(key), out var value)
            ? value
            : throw new InvalidOperationException($"{key} does not resolve to a whole number.");

    internal DateTime? ChangedAt(string key) => _stored.TryGetValue(key, out var row) ? row.ChangedAtUtc : null;

    /// <summary>The account that last changed the stored value; null when unset or not known (a row the application wrote).</summary>
    internal Guid? ChangedBy(string key) =>
        _stored.TryGetValue(key, out var row) && row.ChangedBy is { } by && by != Guid.Empty ? by : null;

    private string? Row(string key) => _stored.TryGetValue(key, out var row) ? row.Value : null;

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
