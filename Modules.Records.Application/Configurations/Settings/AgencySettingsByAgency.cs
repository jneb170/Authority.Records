namespace Modules.Records.Application.Configurations.Settings;

/// <summary>
/// Many agencies' settings, read at once by <see cref="AgencySettings.ReadEveryAgencyAsync"/> or
/// <see cref="AgencySettings.ReadAgenciesAsync"/> (roadmap 3.11, D10).
/// <para>
/// It always answers with a full reader, never with "none": an agency that stores nothing has the defaults, and what
/// compares agencies (the strictest session limit of someone who works for two) must count it with them. It answers only
/// for what was read. A setting the read did not name, or an agency outside the ones it was limited to, is refused, because
/// the default in its place would pass for the agency's own value.
/// </para>
/// <para>
/// A setting the region may hold needs the agency's region. A read of the signed-in user's jurisdiction knows it; a read of
/// every jurisdiction's is told it (<see cref="For(Guid, Guid)"/>), because an agency that stores nothing has no row to tell
/// its region by. Asked with the agency alone, such a setting is refused, never answered without the region's value.
/// </para>
/// </summary>
public sealed class AgencySettingsByAgency
{
    private static readonly IReadOnlyDictionary<string, RegionSetting> NoRegionValues = new Dictionary<string, RegionSetting>();

    private readonly IReadOnlyDictionary<(Guid JurisdictionId, Guid AgencyId), IReadOnlyDictionary<string, StoredSetting>> _stored;
    private readonly IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, RegionSetting>> _regions;
    private readonly IReadOnlySet<string> _read;
    private readonly IReadOnlySet<Guid>? _limitedTo;
    private readonly bool _oneJurisdiction;
    private readonly ILookup<Guid, IReadOnlyDictionary<string, StoredSetting>> _byAgency;

    /// <param name="stored">The rows of each agency that stores one of the settings read.</param>
    /// <param name="regions">The values of each region that holds one of them.</param>
    /// <param name="read">The settings read.</param>
    /// <param name="limitedTo">The agencies the read was limited to; null when it read every one.</param>
    /// <param name="oneJurisdiction">Whether it read the signed-in user's jurisdiction alone, so every agency is of that region.</param>
    internal AgencySettingsByAgency(
        IReadOnlyDictionary<(Guid JurisdictionId, Guid AgencyId), IReadOnlyDictionary<string, StoredSetting>> stored,
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, RegionSetting>> regions,
        IReadOnlySet<string> read,
        IReadOnlySet<Guid>? limitedTo,
        bool oneJurisdiction)
    {
        _stored = stored;
        _regions = regions;
        _read = read;
        _limitedTo = limitedTo;
        _oneJurisdiction = oneJurisdiction;
        _byAgency = stored.ToLookup(s => s.Key.AgencyId, s => s.Value);
    }

    /// <summary>
    /// The agencies that store at least one of the settings read, or their state. Setting up an agency stores its state, so
    /// this is every agency that was set up, for a caller that looks for the ones with a value of some kind.
    /// </summary>
    public IEnumerable<Guid> AgencyIds => _byAgency.Select(a => a.Key);

    /// <summary>
    /// The agency's settings: its stored values, and the defaults for what it does not store. From a read of every
    /// jurisdiction's agencies, a setting the region may hold is refused: name the jurisdiction too.
    /// </summary>
    public AgencySettings For(Guid agencyId) =>
        AgencySettings.OfBulk(
            _byAgency[Read(agencyId)].FirstOrDefault(),
            _oneJurisdiction ? _regions.Values.SingleOrDefault() ?? NoRegionValues : null,
            _read);

    /// <summary>
    /// The settings of an agency of the named jurisdiction, its region's values included. <see cref="Guid.Empty"/> as the
    /// agency is an account that belongs to none: the region's values, and the defaults.
    /// </summary>
    public AgencySettings For(Guid jurisdictionId, Guid agencyId) =>
        AgencySettings.OfBulk(
            // Nobody's rows: whatever is stored under no agency is not a choice an agency made.
            agencyId == Guid.Empty ? null : _stored.GetValueOrDefault((jurisdictionId, Read(agencyId))),
            _regions.GetValueOrDefault(jurisdictionId, NoRegionValues),
            _read);

    private Guid Read(Guid agencyId) =>
        _limitedTo is null || agencyId == Guid.Empty || _limitedTo.Contains(agencyId)
            ? agencyId
            : throw new InvalidOperationException(
                $"Agency {agencyId} was not among the agencies this read was limited to: name it in the read, so that the defaults are not " +
                "taken for its own values (roadmap 3.11, D10).");
}
