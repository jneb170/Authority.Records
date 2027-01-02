using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Evidence;
using Modules.Records.Domain.Retention;

namespace Modules.Records.Application.Configurations.Settings;

/// <summary>
/// An agency's settings, read in one query and resolved through <see cref="SettingsCatalog"/> (roadmap 1.26). New code
/// reads settings through this, rather than querying <see cref="IApplicationDbContext.AgencyConfigurations"/> and
/// parsing a value with its own fallback.
/// <para>
/// The reader of rule settings (roadmap 3.11, D3): it takes an agency and never a user, so no rule depends on who asks,
/// and it refuses an experience setting, whose value can differ by role and user (<see cref="MySettings"/> reads those). A
/// value is resolved through the layers (D6): the agency's stored value, else its region's, else the state's default, else
/// the product's; <see cref="InUse(string, SettingContext)"/> says which. With no value above the agency the answer is
/// <see cref="SettingDefinition.Resolve"/>'s to the character.
/// </para>
/// </summary>
public sealed class AgencySettings
{
    private readonly IReadOnlyDictionary<string, StoredSetting> _stored;

    /// <summary>The keys that were read; null when every one was. Only these can be asked for.</summary>
    private readonly IReadOnlySet<string>? _read;

    /// <summary>
    /// The values of the agency's region; null when the read did not know which region that is, and then a setting the region
    /// may hold cannot be asked for.
    /// </summary>
    private readonly IReadOnlyDictionary<string, RegionSetting>? _region;

    /// <summary>The changes that have not taken effect yet, by setting (roadmap 1.11, D27).</summary>
    private readonly IReadOnlyDictionary<string, WaitingChange> _waiting;

    private AgencySettings(
        IReadOnlyDictionary<string, StoredSetting> stored, IReadOnlyDictionary<string, RegionSetting>? region, IReadOnlySet<string>? read = null,
        DateTime? nowUtc = null)
    {
        ReadAtUtc = nowUtc ?? DateTime.UtcNow;
        // A change that waited and whose time has come is the stored value from here on, for every reader alike.
        (_stored, _waiting) = SettingWaits.Read(stored, ReadAtUtc);
        _region = region;
        _read = read;
        State = StateProfile.FromConfigValue(StoredValue(ConfigurationKeys.AgencyState));
    }

    /// <summary>The agency's state, which some defaults and legal floors follow.</summary>
    public StateProfile State { get; }

    /// <summary>When the settings were read, which decides what waiting change has taken effect.</summary>
    internal DateTime ReadAtUtc { get; }

    /// <summary>
    /// The states whose evidence rules bind the agency (roadmap 1.11, D18 and D27): its own, and for 30 days each state it left while it
    /// held evidence.
    /// </summary>
    public IReadOnlyList<StateProfile> EvidenceStates =>
        [State, .. FormerStates.Where(s => s.Code != State.Code).Select(s => new StateProfile(s.Code))];

    /// <summary>The least the law has each class of evidence kept in any of <see cref="EvidenceStates"/>.</summary>
    public IReadOnlyList<EvidenceRetentionFloor> EvidenceFloors =>
        EvidenceStates.SelectMany(s => s.EvidenceRetentionFloors).Distinct().ToList();

    /// <summary>
    /// The law on the disposal of evidence of each of <see cref="EvidenceStates"/> that has one: the agency's own state's, cited to it, and for
    /// 30 days that of a state it left, applied without a citation (D18, D27).
    /// </summary>
    public IReadOnlyList<EvidenceAppliedLaw> EvidenceDispositionLaws => EvidenceStates
        .Where(s => s.EvidenceDispositionLaw is not null)
        .Select(s => new EvidenceAppliedLaw(s.EvidenceDispositionLaw!, IsCited: s.Code == State.Code))
        .ToList();

    /// <summary>
    /// The class each evidence category gives an item, with none taken out from under the law (<see cref="EvidenceCategoryClasses.AtLeast"/>):
    /// a mapping stored before the agency came to the state is no way round it.
    /// </summary>
    internal IReadOnlyList<(string Category, string Class)> EvidenceCategoryMapping => EvidenceCategoryClasses.AtLeast(
        EvidenceCategoryClasses.FromSetting(Effective(ConfigurationKeys.EvidenceCategoryClasses)), EvidenceFloors);

    /// <summary>The states the agency left whose evidence rules still apply.</summary>
    internal IReadOnlyList<FormerState> FormerStates =>
        FormerState.Read(StoredValue(ConfigurationKeys.EvidenceFormerStates)).Where(s => s.UntilUtc > ReadAtUtc).ToList();

    /// <summary>
    /// The states whose records schedule, and whose way of telling how grave an offense is, bind the agency (roadmap 1.20R, D6 and D7): its own
    /// first, and for 30 days each state it left while its own schedule let anything go.
    /// </summary>
    internal IReadOnlyList<StateProfile> RetentionStates =>
        [State, .. RetentionFormerStates.Where(s => s.Code != State.Code).Select(s => new StateProfile(s.Code))];

    /// <summary>The records schedule of each of <see cref="RetentionStates"/>.</summary>
    internal IReadOnlyList<StateRecordsSchedule> RecordsSchedules => [.. RetentionStates.Select(s => s.RecordsSchedule)];

    /// <summary>The states the agency left whose records schedule still applies.</summary>
    internal IReadOnlyList<FormerState> RetentionFormerStates =>
        FormerState.Read(StoredValue(ConfigurationKeys.RetentionFormerStates)).Where(s => s.UntilUtc > ReadAtUtc).ToList();

    /// <summary>The change of the setting that has not taken effect yet, or null.</summary>
    internal WaitingChange? Waiting(string key)
    {
        _ = Row(SettingsCatalog.Get(key)); // refused where a bulk read did not name the setting
        return _waiting.GetValueOrDefault(key);
    }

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
    /// row stays out, and only the named agency is read. The region's values are not read then, because the agency alone does
    /// not say which region it is in, so a setting the region may hold is refused.
    /// </summary>
    public static async Task<AgencySettings> ReadAsync(
        IApplicationDbContext db, Guid agencyId, bool anyJurisdiction, CancellationToken cancellationToken)
    {
        var rows = await Rows(db, agencyId, anyJurisdiction).ToListAsync(cancellationToken);
        var region = anyJurisdiction ? null : ByKey(await RegionRows(db).ToListAsync(cancellationToken));
        return new AgencySettings(ByKey(rows), region);
    }

    /// <summary>
    /// <see cref="ReadAsync(IApplicationDbContext, Guid, bool, CancellationToken)"/> for a caller that cannot wait: a
    /// validator, a domain policy or a permission check, which run synchronously.
    /// </summary>
    public static AgencySettings Read(IApplicationDbContext db, Guid agencyId, bool anyJurisdiction = false) =>
        new(ByKey(Rows(db, agencyId, anyJurisdiction).ToList()), anyJurisdiction ? null : ByKey(RegionRows(db).ToList()));

    /// <summary>
    /// The settings of an agency of the named jurisdiction, the region's values included, whoever is signed in: for a caller
    /// that acts on a record and knows both from it (the close rules).
    /// </summary>
    public static AgencySettings ReadOf(IApplicationDbContext db, Guid jurisdictionId, Guid agencyId) =>
        new(
            ByKey(Stored(Table(db, anyJurisdiction: true).Where(c => c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId)).ToList()),
            ByKey(Regional(RegionTable(db, anyJurisdiction: true).Where(s => s.JurisdictionId == jurisdictionId)).ToList()));

    /// <summary>
    /// An agency about to be set up in the named jurisdiction: its state and nothing else of its own, with the region's values,
    /// so that setup knows what the new agency has without a choice (roadmap 3.11, D17).
    /// </summary>
    public static async Task<AgencySettings> ReadForNewAsync(
        IApplicationDbContext db, Guid jurisdictionId, StateProfile state, CancellationToken cancellationToken) =>
        From([new StoredSetting(ConfigurationKeys.AgencyState, state.Code, ChangedAtUtc: null)],
            await Regional(RegionTable(db, anyJurisdiction: true).Where(s => s.JurisdictionId == jurisdictionId)).ToListAsync(cancellationToken));

    /// <summary>
    /// The settings named by <paramref name="keys"/> of every agency, in one read: the bulk form, for what asks about many
    /// agencies at once (the sign-in limits, the lock sweep, the notices between agencies). See
    /// <see cref="AgencySettingsByAgency"/> for what it answers and refuses. <paramref name="anyJurisdiction"/> decides
    /// whose agencies: false for those of the signed-in user's jurisdiction, true for every jurisdiction's, which only an
    /// answer that names no agency to a user may ask for. The regions' values come with it when a named setting may be held
    /// by a region.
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
        var read = keys.Append(ConfigurationKeys.AgencyState).ToHashSet(StringComparer.Ordinal);
        // So does the change that waits for a setting: without it, one whose time has come would be missed.
        read.UnionWith(SettingWaits.Delayed.Where(d => read.Contains(d.Key)).Select(d => d.Loosening!.WaitingKey).ToList());
        // An experience setting is refused for one agency when it is asked for (Rule); its rows are read here all the same,
        // for MySettings, which is laid over the answer.
        var regional = read.Where(k => SettingsCatalog.Get(k).Layers.HasFlag(SettingLayers.Region)).ToList();

        var rows = new List<BulkRow>();
        if (agencyIds is not { Count: 0 })
        {
            var query = Table(db, anyJurisdiction).Where(c => read.Contains(c.Key));
            if (agencyIds is not null)
                query = query.Where(c => agencyIds.Contains(c.AgencyId));
            rows = await query
                .Select(c => new BulkRow(c.JurisdictionId, c.AgencyId, new StoredSetting(c.Key, c.Value, c.ModifiedAt ?? c.CreatedAt, c.ModifiedBy ?? c.CreatedBy, c.Locked)))
                .ToListAsync(cancellationToken);
        }

        var regions = regional.Count == 0
            ? []
            : (await RegionTable(db, anyJurisdiction).Where(s => regional.Contains(s.Key))
                .Select(s => new { s.JurisdictionId, Setting = new RegionSetting(s.Key, s.Value, s.Locked) })
                .ToListAsync(cancellationToken))
                .GroupBy(s => s.JurisdictionId)
                .ToDictionary(g => g.Key, g => (IReadOnlyDictionary<string, RegionSetting>)ByKey(g.Select(s => s.Setting)));

        return new AgencySettingsByAgency(
            rows.GroupBy(r => (r.JurisdictionId, r.AgencyId)).ToDictionary(g => g.Key, g => (IReadOnlyDictionary<string, StoredSetting>)ByKey(g.Select(r => r.Setting))),
            regions, read, agencyIds, oneJurisdiction: !anyJurisdiction);
    }

    private sealed record BulkRow(Guid JurisdictionId, Guid AgencyId, StoredSetting Setting);

    /// <summary>One agency's settings out of a bulk read: <paramref name="region"/> is null where its region is not known.</summary>
    internal static AgencySettings OfBulk(
        IReadOnlyDictionary<string, StoredSetting>? stored, IReadOnlyDictionary<string, RegionSetting>? region, IReadOnlySet<string> read) =>
        new(stored ?? NothingStored, region, read);

    /// <summary>
    /// The same agency with another value of its region's for one setting, or none: what a region's change would do to it,
    /// asked before it is saved (D7, D16).
    /// </summary>
    internal AgencySettings WithRegion(string key, RegionSetting? region)
    {
        var values = (_region ?? throw new InvalidOperationException("This read did not know which region the agency is in."))
            .Where(r => r.Key != key).ToDictionary(StringComparer.Ordinal);
        if (region is not null)
            values[key] = region;
        return new AgencySettings(_stored, values, _read, ReadAtUtc);
    }

    /// <summary>The same agency once <paramref name="move"/> is saved: what a setting judged beside it in one import is judged by.</summary>
    internal AgencySettings With(SettingDefinition definition, SettingWaits.Move move)
    {
        var rows = new Dictionary<string, StoredSetting>(_stored, StringComparer.Ordinal);
        Put(definition.Key, move.Own);
        Put(definition.Loosening!.WaitingKey, move.Waiting?.ToString());
        return new AgencySettings(rows, _region, _read, ReadAtUtc);

        void Put(string key, string? value)
        {
            if (value is null)
                rows.Remove(key);
            else
                rows[key] = new StoredSetting(key, value, ReadAtUtc);
        }
    }

    private static readonly Dictionary<string, StoredSetting> NothingStored = [];

    private static IQueryable<StoredSetting> Rows(IApplicationDbContext db, Guid agencyId, bool anyJurisdiction) =>
        Stored(Table(db, anyJurisdiction).Where(c => c.AgencyId == agencyId));

    private static IQueryable<StoredSetting> Stored(IQueryable<AgencyConfiguration> rows) =>
        rows.Select(c => new StoredSetting(c.Key, c.Value, c.ModifiedAt ?? c.CreatedAt, c.ModifiedBy ?? c.CreatedBy, c.Locked));

    /// <summary>The values of the signed-in user's own region: the jurisdiction filter stays on, so never another's.</summary>
    private static IQueryable<RegionSetting> RegionRows(IApplicationDbContext db) => Regional(RegionTable(db, anyJurisdiction: false));

    /// <summary>The one place a region's value is read from its table, as <see cref="Table"/> is for an agency's.</summary>
    private static IQueryable<JurisdictionSetting> RegionTable(IApplicationDbContext db, bool anyJurisdiction)
    {
        var rows = db.JurisdictionSettings.AsNoTracking();
        return anyJurisdiction ? rows.IgnoreQueryFilters([QueryFilterNames.Jurisdiction]) : rows;
    }

    private static IQueryable<RegionSetting> Regional(IQueryable<JurisdictionSetting> rows) =>
        rows.Select(s => new RegionSetting(s.Key, s.Value, s.Locked));

    /// <summary>
    /// The one place a setting's value is read from the table. The deleted-row filter always stays on, so a reset setting is at
    /// its default. Private, so that no other code reads the table past the closed list (<c>SettingsTableAccessTests</c>).
    /// </summary>
    private static IQueryable<AgencyConfiguration> Table(IApplicationDbContext db, bool anyJurisdiction)
    {
        var rows = db.AgencyConfigurations.AsNoTracking();
        return anyJurisdiction ? rows.IgnoreQueryFilters([QueryFilterNames.Jurisdiction]) : rows;
    }

    /// <summary>
    /// For tests and callers that already hold the rows: the agency's, and its region's when it has any; as they stand at
    /// <paramref name="nowUtc"/>, now unless said.
    /// </summary>
    public static AgencySettings From(IEnumerable<StoredSetting> rows, IEnumerable<RegionSetting>? region = null, DateTime? nowUtc = null) =>
        new(ByKey(rows), ByKey(region ?? []), nowUtc: nowUtc);

    private static Dictionary<string, StoredSetting> ByKey(IEnumerable<StoredSetting> rows) =>
        rows.GroupBy(r => r.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

    private static Dictionary<string, RegionSetting> ByKey(IEnumerable<RegionSetting> rows) =>
        rows.ToDictionary(r => r.Key, StringComparer.Ordinal);

    /// <summary>
    /// The agency's stored value of a declared setting, or null when unset (or not the agency's to hold): the row itself,
    /// for the screens, the export and the import that show or carry it. A value to act on is <see cref="Effective(string)"/>.
    /// </summary>
    public string? StoredValue(string key) => Row(SettingsCatalog.Get(key))?.Value;

    /// <summary>The value the application uses: the agency's or its region's as the reader takes it, otherwise the default.</summary>
    public string? Effective(string key) => Effective(SettingsCatalog.Get(key));

    internal string? Effective(SettingDefinition definition) =>
        Region(Rule(definition)) is { } region
            ? definition.InUse(Row(definition)?.Value, region, StateOnly.Of(State)).Value
            : definition.Resolve(Row(definition)?.Value, State);

    /// <summary>
    /// What the agency's own value of a setting no region holds comes to in <paramref name="state"/>: for a state it left whose rules still
    /// apply.
    /// </summary>
    internal string? EffectiveIn(StateProfile state, string key) => SettingsCatalog.Get(key) is var definition && SettingLayerRules.HeldByRegion(definition)
        ? throw new InvalidOperationException($"A region may hold {key}, so the agency's own value alone does not say what is used.")
        : definition.Resolve(Row(definition)?.Value, state);

    /// <summary>
    /// <see cref="Effective"/> and the layer it came from (roadmap 3.11, D6 and D29), judged with the agency's own rules
    /// (<paramref name="context"/>): shown as "Set by" beside the value.
    /// </summary>
    public SettingInUse InUse(string key, SettingContext context) => InUse(SettingsCatalog.Get(key), context);

    internal SettingInUse InUse(SettingDefinition definition, SettingContext context) =>
        Rule(definition).InUse(Row(definition)?.Value, Region(definition), context);

    /// <summary>
    /// What the agency uses without a value of its own (roadmap 3.11, D29): its region's, its state's or the product's. What
    /// a reset goes back to.
    /// </summary>
    internal SettingInUse Inherited(SettingDefinition definition, SettingContext context) =>
        Rule(definition).InUse(null, Region(definition), context);

    /// <summary>
    /// What the region's lock on the setting means for this agency (D7 to D9): <see cref="RegionLock.None"/> too where the
    /// region's value does not count for it, since its lock goes with it.
    /// </summary>
    internal RegionLock LockOn(SettingDefinition definition, SettingContext context) =>
        Region(definition) is { Locked: true } region && definition.RegionCounts(region.Value, context)
            ? definition.LockMeans
            : RegionLock.None;

    /// <summary>
    /// Why the region's lock would keep <paramref name="value"/> out of use, or null when it would be used: a save of it is
    /// refused rather than stored where nobody would see it work (D7, D8). The agency's rules are the caller's to have asked.
    /// </summary>
    internal string? LockRefusal(SettingDefinition definition, string value, SettingContext context) =>
        LockOn(definition, context) == RegionLock.None || !definition.LocksOut(Region(definition)!, value, context.State)
            ? null
            : SettingWrites.LockRefusal(definition, Inherited(definition, context).Value);

    /// <summary>
    /// Whether the agency has a value of its own that the region's lock keeps out of use (D7, D8). One the rules now refuse is
    /// out of use for that, and would not return with the lock's end.
    /// </summary>
    internal bool OwnIsLockedOut(SettingDefinition definition, SettingContext context) =>
        Row(definition)?.Value is { } own && definition.Validate(own, context) is null && LockRefusal(definition, own, context) is not null;

    /// <summary><see cref="OwnIsLockedOut(SettingDefinition, SettingContext)"/>, judged by the agency's state alone.</summary>
    internal bool OwnIsLockedOut(SettingDefinition definition) => OwnIsLockedOut(definition, StateOnly.Of(State));

    /// <summary>
    /// The value in use and its layer, judged by the agency's state alone: for a setting the region may hold, whose agency
    /// check reads nothing else (D9), where the caller has no roles to give.
    /// </summary>
    internal SettingInUse InUse(SettingDefinition definition) => InUse(definition, StateOnly.Of(State));

    /// <summary>
    /// The agency's settings of both kinds, judged by its state alone: for a setting the region may hold, as
    /// <see cref="InUse(SettingDefinition)"/>.
    /// </summary>
    internal AgencyLayers LayersByState() => new(this, StateOnly.Of(State));

    /// <summary>As <see cref="SettingDefinition.RegionCounts"/>, for this agency's state.</summary>
    internal bool RegionCounts(SettingDefinition definition, string value) => definition.RegionCounts(value, StateOnly.Of(State));

    /// <summary><see cref="Effective"/> as a whole number, for a <see cref="SettingKind.WholeNumber"/> setting.</summary>
    public int EffectiveInt(string key) =>
        int.TryParse(Effective(key), out var value)
            ? value
            : throw new InvalidOperationException($"{key} does not resolve to a whole number.");

    internal DateTime? ChangedAt(string key) => Row(SettingsCatalog.Get(key))?.ChangedAtUtc;

    /// <summary>The account that last changed the stored value; null when unset or not known (a row the application wrote).</summary>
    internal Guid? ChangedBy(string key) =>
        Row(SettingsCatalog.Get(key))?.ChangedBy is { } by && by != Guid.Empty ? by : null;

    /// <summary>
    /// The setting's stored row, or null when unset. A key a bulk read did not name is refused: answered as unset, the default
    /// would pass for the agency's value, and an agency that chose a stricter one would lose it in silence. A row under a key
    /// the agency may not hold (<see cref="SettingLayerRules.HeldByAgency"/>) is not its value, so it is not read.
    /// </summary>
    internal StoredSetting? Row(SettingDefinition definition) =>
        _read is null || _read.Contains(definition.Key)
            ? SettingLayerRules.HeldByAgency(definition) ? _stored.GetValueOrDefault(definition.Key) : null
            : throw new InvalidOperationException(
                $"\"{definition.Key}\" was not among the settings this read named ({string.Join(", ", _read.Order(StringComparer.Ordinal))}): name it in the read, " +
                "so that its default is not taken for the agency's own value (roadmap 3.11, D10).");

    /// <summary>
    /// The region's value of the setting, or null when it has none or may not hold the setting. Refused when this read did not
    /// know the agency's region: answered as "none", a region's stricter value would be ignored in silence.
    /// </summary>
    internal RegionSetting? Region(SettingDefinition definition) =>
        !definition.Layers.HasFlag(SettingLayers.Region) ? null
        : _region is not null ? _region.GetValueOrDefault(definition.Key)
        : throw new InvalidOperationException(
            $"\"{definition.Key}\" may be held by the region, and this read did not know which region the agency is in: read it with " +
            "the jurisdiction, so that the region's value is not ignored (roadmap 3.11, D6).");

    /// <summary>D3: a rule setting, or a refusal. An experience setting is read with the user, through the user's own reader.</summary>
    private static SettingDefinition Rule(SettingDefinition definition) =>
        definition.Purpose == SettingPurpose.Rule
            ? definition
            : throw new InvalidOperationException(
                $"\"{definition.Key}\" is an experience setting, whose value can differ by role and user: read it through the user's settings, " +
                $"never through {nameof(AgencySettings)}, so that no rule depends on who asks (roadmap 3.11, D3).");

    /// <summary>
    /// What a region's value is judged by when the caller gives no roles: the agency's state. Only a check that reads the
    /// state alone may sit on a setting a region may hold (<see cref="SettingLayerRules.AgencyChecksOfTheStateOnly"/>, D9), so
    /// one that asks for a role is a setting declared wrongly, and fails here.
    /// </summary>
    private sealed class StateOnly : IAgencyRolePermissions
    {
        private static readonly StateOnly NoRoles = new();

        public static SettingContext Of(StateProfile state) => new(state, Guid.Empty, NoRoles);

        public IReadOnlySet<string> For(Guid agencyId, string role) => throw Refusal();
        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) => throw Refusal();
        public void Invalidate(Guid agencyId) => throw Refusal();

        private static InvalidOperationException Refusal() =>
            new("A setting the region may hold is checked against the agency's state alone (roadmap 3.11, D5 and D9), and this one asked for its roles.");
    }
}

/// <summary>
/// One stored setting row, with when and by whom it was last changed where that is known, and whether the agency locked it
/// against its roles and people (roadmap 3.11, D20).
/// </summary>
public sealed record StoredSetting(string Key, string Value, DateTime? ChangedAtUtc, Guid? ChangedBy = null, bool Locked = false);
