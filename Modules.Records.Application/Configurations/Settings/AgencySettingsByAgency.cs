namespace Modules.Records.Application.Configurations.Settings;

/// <summary>
/// Many agencies' settings, read in one query by <see cref="AgencySettings.ReadEveryAgencyAsync"/> or
/// <see cref="AgencySettings.ReadAgenciesAsync"/> (roadmap 3.11, D10).
/// <para>
/// <see cref="For"/> always answers with a full reader, never with "none": an agency that stores nothing has the defaults,
/// and what compares agencies (the strictest session limit of someone who works for two) must count it with them. It answers
/// only for what was read. A setting the read did not name, or an agency outside the ones it was limited to, is refused,
/// because the default in its place would pass for the agency's own value.
/// </para>
/// </summary>
public sealed class AgencySettingsByAgency
{
    private readonly IReadOnlyDictionary<Guid, AgencySettings> _stored;
    private readonly AgencySettings _nothingStored;
    private readonly IReadOnlySet<Guid>? _limitedTo;

    /// <param name="stored">The agencies with a stored row among the settings read.</param>
    /// <param name="nothingStored">What every other agency gets.</param>
    /// <param name="limitedTo">The agencies the read was limited to; null when it read every one.</param>
    internal AgencySettingsByAgency(
        IReadOnlyDictionary<Guid, AgencySettings> stored, AgencySettings nothingStored, IReadOnlySet<Guid>? limitedTo)
    {
        _stored = stored;
        _nothingStored = nothingStored;
        _limitedTo = limitedTo;
    }

    /// <summary>
    /// The agencies that store at least one of the settings read, or their state. Setting up an agency stores its state, so
    /// this is every agency that was set up, for a caller that looks for the ones with a value of some kind.
    /// </summary>
    public IEnumerable<Guid> AgencyIds => _stored.Keys;

    /// <summary>The agency's settings: its stored values, and the defaults for what it does not store.</summary>
    public AgencySettings For(Guid agencyId) =>
        _limitedTo is null || _limitedTo.Contains(agencyId)
            ? _stored.GetValueOrDefault(agencyId, _nothingStored)
            : throw new InvalidOperationException(
                $"Agency {agencyId} was not among the agencies this read was limited to: name it in the read, so that the defaults are not " +
                "taken for its own values (roadmap 3.11, D10).");
}
