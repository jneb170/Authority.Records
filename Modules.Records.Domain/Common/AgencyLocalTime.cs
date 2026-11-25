namespace Modules.Records.Domain.Common;

/// <summary>
/// Which of the two instants to take for a wall-clock time that happens twice, in the hour repeated when
/// daylight saving ends (01:30 on the first Sunday in November in US zones).
/// </summary>
public enum AmbiguousTimeChoice
{
    /// <summary>The second occurrence, after the clocks go back (01:30 CST). What the code has always assumed.</summary>
    Standard,

    /// <summary>The first occurrence, before the clocks go back (01:30 CDT).</summary>
    Daylight,
}

/// <summary>How an <see cref="AgencyLocalTime"/> was read from the wall-clock time it was given.</summary>
public enum LocalTimeReading
{
    /// <summary>The wall-clock time happens exactly once in the zone, or the time was given as a UTC instant.</summary>
    Exact,

    /// <summary>The wall-clock time happens twice (daylight saving ended); one occurrence was chosen.</summary>
    Ambiguous,

    /// <summary>The wall-clock time does not exist (daylight saving started); it was moved forward past the gap.</summary>
    Nonexistent,
}

/// <summary>
/// A past event's time under the #134 convention (option A, decided in #196): the UTC instant, plus the UTC
/// offset in force at that instant in the record's zone, plus that zone's IANA id. UTC plus the offset rebuilds
/// the wall-clock time the officer saw, with its label, whatever the agency's zone is later set to.
/// </summary>
/// <remarks>
/// It replaces the separate conversions in the UI clock, <c>CaseClock</c> and the datetime-local helper. Since #134
/// step 4 the readers read the new columns through it (<see cref="FromStored"/>); the old wall-clock columns are still
/// written beside them until step 5 drops them.
/// </remarks>
public readonly record struct AgencyLocalTime
{
    private AgencyLocalTime(DateTime utc, short offsetMinutes, string timeZoneId, LocalTimeReading reading)
    {
        Utc = utc;
        OffsetMinutes = offsetMinutes;
        TimeZoneId = timeZoneId;
        Reading = reading;
    }

    /// <summary>The instant, with <see cref="DateTimeKind.Utc"/>.</summary>
    public DateTime Utc { get; }

    /// <summary>Minutes east of UTC at <see cref="Utc"/> in <see cref="TimeZoneId"/>: -300 for CDT, -360 for CST.</summary>
    public short OffsetMinutes { get; }

    /// <summary>The IANA id of the zone the time was read in.</summary>
    public string TimeZoneId { get; }

    /// <summary>Whether the wall-clock time was exact, ambiguous or nonexistent in the zone.</summary>
    public LocalTimeReading Reading { get; }

    /// <summary>The wall-clock time in the zone (<see cref="DateTimeKind.Unspecified"/>).</summary>
    public DateTime Local => DateTime.SpecifyKind(Utc.AddMinutes(OffsetMinutes), DateTimeKind.Unspecified);

    /// <summary>The wall-clock time with its offset.</summary>
    public DateTimeOffset ToDateTimeOffset() => new(Local, TimeSpan.FromMinutes(OffsetMinutes));

    /// <summary>
    /// The time of a UTC instant in <paramref name="zone"/>. A <see cref="DateTimeKind.Unspecified"/> value (as EF
    /// materializes from SQLite) is read as UTC; a <see cref="DateTimeKind.Local"/> one is converted first.
    /// </summary>
    public static AgencyLocalTime FromUtc(DateTime utc, TimeZoneInfo zone)
    {
        var instant = utc.Kind switch
        {
            DateTimeKind.Local => utc.ToUniversalTime(),
            _ => DateTime.SpecifyKind(utc, DateTimeKind.Utc),
        };
        return new AgencyLocalTime(instant, Minutes(zone.GetUtcOffset(instant)), AgencyTimeZone.IanaId(zone), LocalTimeReading.Exact);
    }

    /// <summary>
    /// The time of a wall-clock time in <paramref name="zone"/>. The value's <see cref="DateTime.Kind"/> is
    /// ignored: it is always read as wall-clock time in the zone.
    /// </summary>
    /// <param name="ambiguous">
    /// Which instant to take when the time happens twice. <see cref="AmbiguousTimeChoice.Standard"/> matches what
    /// the code has always done; a caller that asked the user passes the answer.
    /// </param>
    /// <remarks>
    /// A time in the gap when daylight saving starts is moved forward by the length of the gap (02:30 on the
    /// spring-forward day reads as 03:30 CDT), as the UI clock and <c>CaseClock</c> have always read it.
    /// <see cref="Reading"/> says when either happened, so a caller can log or refuse it.
    /// </remarks>
    public static AgencyLocalTime FromLocal(DateTime local, TimeZoneInfo zone, AmbiguousTimeChoice ambiguous = AmbiguousTimeChoice.Standard)
    {
        var wallClock = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        var ianaId = AgencyTimeZone.IanaId(zone);

        if (zone.IsInvalidTime(wallClock))
        {
            // The offset in force before the gap: read the time with it, which lands after the gap.
            var before = zone.GetUtcOffset(wallClock.AddDays(-1));
            var shifted = DateTime.SpecifyKind(wallClock - before, DateTimeKind.Utc);
            return new AgencyLocalTime(shifted, Minutes(zone.GetUtcOffset(shifted)), ianaId, LocalTimeReading.Nonexistent);
        }

        if (zone.IsAmbiguousTime(wallClock))
        {
            // The larger offset is the earlier instant (before the clocks went back), the smaller the later one.
            var offsets = zone.GetAmbiguousTimeOffsets(wallClock);
            var offset = ambiguous == AmbiguousTimeChoice.Daylight ? offsets.Max() : offsets.Min();
            var instant = DateTime.SpecifyKind(wallClock - offset, DateTimeKind.Utc);
            return new AgencyLocalTime(instant, Minutes(offset), ianaId, LocalTimeReading.Ambiguous);
        }

        var utc = TimeZoneInfo.ConvertTimeToUtc(wallClock, zone);
        return new AgencyLocalTime(utc, Minutes(wallClock - utc), ianaId, LocalTimeReading.Exact);
    }

    /// <summary>
    /// A record's stored time (#134 step 4): its UTC column, the offset in force when it was entered, and the zone it
    /// keeps. Null when the instant or offset is empty (a row the startup backfill has not reached yet).
    /// </summary>
    public static AgencyLocalTime? FromStored(DateTime? utc, short? offsetMinutes, string? timeZoneId)
    {
        if (utc is not { } stored || offsetMinutes is not { } offset)
            return null;

        var instant = stored.Kind == DateTimeKind.Local ? stored.ToUniversalTime() : DateTime.SpecifyKind(stored, DateTimeKind.Utc);
        return new AgencyLocalTime(instant, offset, timeZoneId ?? string.Empty, LocalTimeReading.Exact);
    }

    /// <summary>
    /// The label printed beside the time: the abbreviation of the record's own zone at the instant ("CDT"), taken from
    /// the stored offset, or the offset itself ("UTC-05:00") when this host does not know the zone or its rules now
    /// give another offset at that instant.
    /// </summary>
    public string ZoneLabel
    {
        get
        {
            if (AgencyTimeZone.TryFind(TimeZoneId, out var zone)
                && Minutes(zone.GetUtcOffset(Utc)) == OffsetMinutes)
                return AgencyTimeZone.Abbreviation(zone, Utc);

            var offset = TimeSpan.FromMinutes(OffsetMinutes);
            return $"UTC{(offset < TimeSpan.Zero ? "-" : "+")}{offset.Duration():hh\\:mm}";
        }
    }

    /// <summary>
    /// The answer to give for <see cref="Local"/> so that it is read back as this instant: the daylight or standard
    /// occurrence when the wall-clock time happens twice in <paramref name="zone"/>, else null. Used where a known
    /// instant is sent back through an entry command (the demo seed).
    /// </summary>
    public AmbiguousTimeChoice? ChoiceIn(TimeZoneInfo zone)
    {
        if (!IsAmbiguous(Local, zone))
            return null;

        var offsets = zone.GetAmbiguousTimeOffsets(Local);
        return OffsetMinutes == Minutes(offsets.Max()) ? AmbiguousTimeChoice.Daylight : AmbiguousTimeChoice.Standard;
    }

    /// <summary>True when <paramref name="local"/> happens twice in <paramref name="zone"/>.</summary>
    public static bool IsAmbiguous(DateTime local, TimeZoneInfo zone)
        => zone.IsAmbiguousTime(DateTime.SpecifyKind(local, DateTimeKind.Unspecified));

    /// <summary>True when <paramref name="local"/> does not exist in <paramref name="zone"/>.</summary>
    public static bool IsNonexistent(DateTime local, TimeZoneInfo zone)
        => zone.IsInvalidTime(DateTime.SpecifyKind(local, DateTimeKind.Unspecified));

    private static short Minutes(TimeSpan offset) => checked((short)Math.Round(offset.TotalMinutes));
}

/// <summary>
/// The rules a record follows for its own zone while the #134 columns are written beside the old ones (until step 5).
/// </summary>
public static class RecordTimeZone
{
    /// <summary>Longest IANA id the record columns hold.</summary>
    public const int MaxIdLength = 64;

    /// <summary>
    /// The zone a record's times are read in: the zone stored on the record, which it keeps when the agency's
    /// <see cref="ConfigurationKeys.TimeZoneId"/> changes later (#196, question 2), else the agency's zone at
    /// save time. Null when the record has none and no agency zone was given.
    /// <para>
    /// A stored zone this host does not know (a record imported from, or written on, a host with other zone data)
    /// is read in the agency's zone, the closest thing known to where it was entered, or in the default zone when
    /// no agency zone was given. The case is reported to <see cref="UnknownStoredZone"/>, which the host logs.
    /// </para>
    /// </summary>
    public static TimeZoneInfo? Resolve(string? recordTimeZoneId, TimeZoneInfo? agencyTimeZone)
    {
        if (string.IsNullOrWhiteSpace(recordTimeZoneId))
            return agencyTimeZone;

        if (AgencyTimeZone.TryFind(recordTimeZoneId, out var stored))
            return stored;

        var fallback = agencyTimeZone ?? AgencyTimeZone.FromConfigValue(null);
        ReportUnknownStoredZone(recordTimeZoneId, fallback);
        return fallback;
    }

    /// <summary>
    /// Raised when a record's stored zone is unknown on this host and <see cref="Resolve"/> falls back: the stored
    /// id, then the IANA id of the zone used instead. The domain has no logger, so the host subscribes and logs it
    /// (<c>RecordTimeZoneLogging</c> in Shared.Infrastructure).
    /// </summary>
    public static event Action<string, string>? UnknownStoredZone;

    private static void ReportUnknownStoredZone(string storedId, TimeZoneInfo fallback)
    {
        try
        {
            UnknownStoredZone?.Invoke(storedId, AgencyTimeZone.IanaId(fallback));
        }
        catch (Exception)
        {
            // Reporting must never stop a record from being saved.
        }
    }

    /// <summary>
    /// The wall-clock time a record's stored instant and offset name, or <paramref name="wallClock"/> (the old column)
    /// when the row has not been backfilled. The two differ only for a legacy time in a spring-forward gap, which the
    /// backfill stored as the time after the gap; screens show, and saves send back, this one.
    /// </summary>
    public static DateTime StoredWallClock(DateTime wallClock, DateTime? utc, short? offsetMinutes)
        => AgencyLocalTime.FromStored(utc, offsetMinutes, null)?.Local ?? wallClock;

    /// <summary>
    /// Whether <paramref name="local"/>, sent back by a save, is the record's stored time unchanged: equal to the old
    /// column or to the wall-clock time its instant and offset name (<see cref="StoredWallClock"/>).
    /// </summary>
    public static bool IsSameWallClock(DateTime local, DateTime wallClock, DateTime? utc, short? offsetMinutes)
        => local == wallClock || local == StoredWallClock(wallClock, utc, offsetMinutes);

    /// <summary>
    /// The zone to read a record's time in when the record is saved, and the zone id the record keeps (#134).
    /// <list type="bullet">
    /// <item>A time the user has just entered or changed (<paramref name="timeEntered"/>) was typed on a screen
    /// that shows, and labels it with, the agency's <b>current</b> zone, and the deadline code reads the old
    /// columns in that zone too. So it is read in <paramref name="agencyTimeZone"/>, which becomes the record's
    /// zone: the time was entered now. Without an agency zone the record's zone is cleared, so the instant is left
    /// empty and the startup backfill reads it in the agency's zone, rather than in a zone the user did not see.</item>
    /// <item>A time that did not change keeps the record's stored zone (#196, question 2), or takes the agency's
    /// when the record has none yet.</item>
    /// </list>
    /// Either way the old and new columns name the same instant at every write.
    /// </summary>
    public static TimeZoneInfo? ForWrite(string? recordTimeZoneId, TimeZoneInfo? agencyTimeZone, bool timeEntered, out string? zoneIdToStore)
    {
        if (timeEntered)
        {
            zoneIdToStore = agencyTimeZone is null ? null : AgencyTimeZone.IanaId(agencyTimeZone);
            return agencyTimeZone;
        }

        var zone = Resolve(recordTimeZoneId, agencyTimeZone);
        zoneIdToStore = !string.IsNullOrWhiteSpace(recordTimeZoneId) ? recordTimeZoneId
            : zone is null ? null
            : AgencyTimeZone.IanaId(zone);
        return zone;
    }

    /// <summary>
    /// Whether an arrest or citation wall-clock time was entered without a time of day. The create screens
    /// enter a date only and store midnight (inconsistency 6 in <c>Documents/time-handling-decision.md</c>), so
    /// until they ask for a time with an explicit "time unknown" choice (#196, question 4) a time of exactly
    /// 00:00:00 is taken as "time not entered". A real arrest at midnight is flagged too; the explicit choice
    /// will end that.
    /// </summary>
    public static bool IsTimeNotEntered(DateTime wallClock) => wallClock.TimeOfDay == TimeSpan.Zero;
}
