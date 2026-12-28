using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests.Custody;

/// <summary>
/// Which arrests' clocks run, and which are due or past (post-MVP item 5, D13 to D15): one rule, asked by the arrests list's two filters
/// ("Magistrate due" and "Held past a limit") in the database, from cutoff instants worked out once, and by the arrest's own page
/// (<see cref="ArrestCustodyClocks"/>). It counts a person the agency holds: taken to jail or held at a hospital, and not released. While
/// nobody has said where the person went, it counts an arrest of the last <see cref="UnansweredDays"/> days as held, unless its type
/// says that they were not taken into custody here, so that a forgotten answer does not hide a person who is waiting; older ones are
/// from before the custody record, or were never answered. A juvenile's custody has its own rules (<see cref="JuvenileCustody"/>), a grown
/// person's detention for what they did as a child is the juvenile court's, and an archived arrest can no longer be answered: none is counted.
/// One restricted as a juvenile's by the agency's own age alone is an adult's by law, and is (<see cref="JuvenileCustody.AdultsByLawAsync"/>).
/// </summary>
internal static class ArrestsHeld
{
    public const int UnansweredDays = 7;

    private const string Felony = "felony";
    private static readonly IReadOnlyList<OffenseLevel> FelonyLevels = [.. Enum.GetValues<OffenseLevel>().Where(l => l.IsFelony())];

    public static ArrestCustodyLimits Limits(AgencySettings settings) => new(
        Hours(settings, ConfigurationKeys.ArrestMagistrateHours),
        Hours(settings, ConfigurationKeys.ArrestMisdemeanorReleaseHours),
        Hours(settings, ConfigurationKeys.ArrestFelonyReleaseHours),
        settings.EffectiveInt(ConfigurationKeys.ArrestMagistrateWarningHours),
        settings.EffectiveInt(ConfigurationKeys.ArrestReleaseWarningHours),
        settings.State.ReleaseCountsFromMedicalRelease);

    private static int? Hours(AgencySettings settings, string key) => settings.Effective(key) is null ? null : settings.EffectiveInt(key);

    public static TimeZoneInfo AgencyZone(AgencySettings settings) => AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));

    /// <summary>The active agency's arrests no magistrate has seen and whose limit is near or past, for the list's filter.</summary>
    public static async Task<IQueryable<Guid>> MagistrateDueAsync(IApplicationDbContext db, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var (rows, settings, _) = await HeldAsync(db, nowUtc, cancellationToken);
        var limits = Limits(settings);
        var asked = limits.MagistrateHours is not null;
        var (at, local) = Cutoff(ArrestCustodyLimits.DueFrom(nowUtc, limits.MagistrateHours ?? 0, limits.MagistrateWarningHours), settings);
        return rows.Where(r => asked && r.MagistrateAtUtc == null
                && ((r.ArrestedAtUtc != null && r.ArrestedAtUtc <= at) || (r.ArrestedAtUtc == null && r.ArrestedAt <= local)))
            .Select(r => r.Id);
    }

    /// <summary>The active agency's arrests past the magistrate limit or a release limit, for the list's filter.</summary>
    public static async Task<IQueryable<Guid>> PastALimitAsync(IApplicationDbContext db, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var (rows, settings, onWarrant) = await HeldAsync(db, nowUtc, cancellationToken);
        var limits = Limits(settings);
        var (magistrate, felony, misdemeanor) = (limits.MagistrateHours is not null, limits.FelonyReleaseHours is not null, limits.MisdemeanorReleaseHours is not null);
        var (magistrateAt, magistrateLocal) = Cutoff(ArrestCustodyLimits.PastBefore(nowUtc, limits.MagistrateHours ?? 0), settings);
        var (felonyAt, felonyLocal) = Cutoff(ArrestCustodyLimits.PastBefore(nowUtc, limits.FelonyReleaseHours ?? 0), settings);
        var (misdemeanorAt, misdemeanorLocal) = Cutoff(ArrestCustodyLimits.PastBefore(nowUtc, limits.MisdemeanorReleaseHours ?? 0), settings);
        var fromHospital = limits.ReleaseCountsFromMedicalRelease;
        var felonies = FelonyArrests(db);

        // Each half as ArrestCustodyClocks says it: "past" is after the limit, not at it, and a release limit counts from the medical release,
        // from the arrest, or not yet (a person still at the hospital whom no magistrate has seen).
        return rows.Select(r => new
            {
                Arrest = r,
                FromMedicalRelease = fromHospital && r.MedicalReleaseAtUtc != null
                    && (r.MagistrateAtUtc == null || r.MagistrateAtUtc >= r.MedicalReleaseAtUtc),
                FromArrest = !fromHospital
                    || (r.MedicalReleaseAtUtc != null && r.MagistrateAtUtc != null && r.MagistrateAtUtc < r.MedicalReleaseAtUtc)
                    || (r.MedicalReleaseAtUtc == null && (r.Answer != ArrestCustodyAnswers.Hospital || r.MagistrateAtUtc != null)),
            })
            .Where(h => (magistrate && h.Arrest.MagistrateAtUtc == null
                    && ((h.Arrest.ArrestedAtUtc != null && h.Arrest.ArrestedAtUtc < magistrateAt)
                        || (h.Arrest.ArrestedAtUtc == null && h.Arrest.ArrestedAt < magistrateLocal)))
                || (h.Arrest.ProbableCauseAtUtc == null
                    && (h.Arrest.ArrestTypeId == null || !onWarrant.Contains(h.Arrest.ArrestTypeId.Value))
                    && ((felony && felonies.Contains(h.Arrest.Id)
                            && ((h.FromMedicalRelease && h.Arrest.MedicalReleaseAtUtc < felonyAt)
                                || (h.FromArrest && ((h.Arrest.ArrestedAtUtc != null && h.Arrest.ArrestedAtUtc < felonyAt)
                                    || (h.Arrest.ArrestedAtUtc == null && h.Arrest.ArrestedAt < felonyLocal)))))
                        || (misdemeanor && !felonies.Contains(h.Arrest.Id)
                            && ((h.FromMedicalRelease && h.Arrest.MedicalReleaseAtUtc < misdemeanorAt)
                                || (h.FromArrest && ((h.Arrest.ArrestedAtUtc != null && h.Arrest.ArrestedAtUtc < misdemeanorAt)
                                    || (h.Arrest.ArrestedAtUtc == null && h.Arrest.ArrestedAt < misdemeanorLocal))))))))
            .Select(h => h.Arrest.Id);
    }

    /// <summary>One arrest's clocks as they stand now, an adult's: none for a juvenile's; the caller has read the arrest as its reader may see it.</summary>
    public static async Task<IReadOnlyList<ArrestClock>> ClocksAsync(
        IApplicationDbContext db, Guid agencyId, AgencySettings settings, Guid arrestId, RecordStatus status, Guid? arrestTypeId, DateTime arrestedAtUtc,
        ArrestCustodyEntry? custody, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (await JuvenileArrests(db).ContainsAsync(arrestId, cancellationToken)
            && !(await JuvenileCustody.AdultsByLawAsync(db, settings, db.Arrests.AsNoTracking().Where(a => a.Id == arrestId), cancellationToken)).Contains(arrestId))
            return [];

        var types = await TypesAsync(db, agencyId, settings, cancellationToken);
        if (custody?.Answer is null && (status == RecordStatus.Archived || arrestedAtUtc < nowUtc.AddDays(-UnansweredDays)
                || (arrestTypeId is { } notHeld && types.NotHeld.Contains(notHeld))))
            return [];

        var clocks = ArrestCustodyClocks.For(custody, arrestedAtUtc, await FelonyArrests(db).ContainsAsync(arrestId, cancellationToken),
            arrestTypeId is { } type && types.OnWarrant.Contains(type), Limits(settings), nowUtc);
        // Nothing on an archived arrest can be answered any more, so a clock nobody stopped is not shown as running.
        return status == RecordStatus.Archived ? clocks.Where(c => c.EndedAtUtc is not null).ToList() : clocks;
    }

    private static async Task<(IQueryable<HeldArrest> Rows, AgencySettings Settings, IReadOnlyList<Guid> OnWarrant)> HeldAsync(
        IApplicationDbContext db, DateTime nowUtc, CancellationToken cancellationToken)
    {
        // The list is of the active agency's arrests, and which of them its reader may see is the list's to say.
        var agencyId = db.Access.AgencyId;
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var (onWarrant, notHeld) = await TypesAsync(db, agencyId, settings, cancellationToken);
        var (recentAt, recentLocal) = Cutoff(nowUtc.AddDays(-UnansweredDays), settings);
        var juveniles = JuvenileArrests(db);
        // Only those that can be held: the rest are left out below.
        var adultsByLaw = (await JuvenileCustody.AdultsByLawAsync(db, settings,
            from a in db.Arrests.AsNoTracking()
            join c in db.ArrestCustodies.AsNoTracking() on a.Id equals c.ArrestId into recorded
            from c in recorded.DefaultIfEmpty()
            where a.AgencyId == agencyId && a.Status != RecordStatus.Archived && c.ReleasedAtUtc == null
                && (ArrestCustodyAnswers.Holding.Contains(c.Answer!)
                    || (c.Answer == null && ((a.ArrestedAtUtc != null && a.ArrestedAtUtc >= recentAt) || (a.ArrestedAtUtc == null && a.ArrestedAt >= recentLocal))))
            select a, cancellationToken)).ToList();

        var rows = from a in db.Arrests.AsNoTracking()
                   join c in db.ArrestCustodies.AsNoTracking() on a.Id equals c.ArrestId into recorded
                   from c in recorded.DefaultIfEmpty()
                   where a.AgencyId == agencyId && a.Status != RecordStatus.Archived && (!juveniles.Contains(a.Id) || adultsByLaw.Contains(a.Id))
                       && c.ReleasedAtUtc == null
                       && (ArrestCustodyAnswers.Holding.Contains(c.Answer!)
                           || (c.Answer == null
                               && ((a.ArrestedAtUtc != null && a.ArrestedAtUtc >= recentAt) || (a.ArrestedAtUtc == null && a.ArrestedAt >= recentLocal))
                               && (a.ArrestTypeId == null || !notHeld.Contains(a.ArrestTypeId.Value))))
                   select new HeldArrest
                   {
                       Id = a.Id, ArrestTypeId = a.ArrestTypeId, ArrestedAt = a.ArrestedAt, ArrestedAtUtc = a.ArrestedAtUtc,
                       Answer = c.Answer, MagistrateAtUtc = c.MagistrateAtUtc, ProbableCauseAtUtc = c.ProbableCauseAtUtc,
                       MedicalReleaseAtUtc = c.MedicalReleaseAtUtc,
                   };
        return (rows, settings, onWarrant);
    }

    /// <summary>
    /// The agency's arrest types made on a warrant, and those under which it holds nobody: a summons or citation, and an arrest another
    /// agency makes, by the agency's own map of its types (<see cref="ConfigurationKeys.NibrsArrestTypeMap"/>). The map says who reports an
    /// arrest, and an arrest on another agency's warrant may be theirs to report while the person is held here, so a type made on a
    /// warrant is never among the second.
    /// </summary>
    internal static async Task<(IReadOnlyList<Guid> OnWarrant, IReadOnlyList<Guid> NotHeld)> TypesAsync(
        IApplicationDbContext db, Guid agencyId, AgencySettings settings, CancellationToken cancellationToken)
    {
        var warrantTypes = ArrestWarrantTypes.FromSetting(settings.Effective(ConfigurationKeys.ArrestWarrantTypes));
        var map = NibrsArrestTypeMap.FromConfigValue(settings.Effective(ConfigurationKeys.NibrsArrestTypeMap));
        // A type taken off the list is still what the arrests that have it say.
        var types = await db.PicklistItems.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.ArrestType)
            .Select(p => new { p.Id, p.Value }).ToListAsync(cancellationToken);
        return (
            types.Where(t => warrantTypes.Contains(t.Value)).Select(t => t.Id).ToList(),
            types.Where(t => !warrantTypes.Contains(t.Value) && map.CodeFor(t.Value) is NibrsCodes.SummonedOrCited or NibrsArrestTypes.OtherAgency).Select(t => t.Id).ToList());
    }

    /// <summary>Arrests with a felony on them, by the charge's level, or by its old words where the level was not recorded.</summary>
    private static IQueryable<Guid> FelonyArrests(IApplicationDbContext db) =>
        db.ArrestChargeLinks.AsNoTracking()
            .Where(l => db.Charges.Any(c => c.Id == l.ChargeId
                && ((c.OffenseLevel != null && FelonyLevels.Contains(c.OffenseLevel.Value))
                    || (c.OffenseLevel == null && c.ChargeLevel.ToLower() == Felony))))
            .Select(l => l.ArrestId);

    internal static IQueryable<Guid> JuvenileArrests(IApplicationDbContext db) =>
        db.RestrictedRecords
            .Where(r => r.RecordType == RestrictableRecordTypes.Arrest && (r.Restrictions & (int)RecordRestrictions.Juvenile) != 0)
            .Select(r => r.RecordId);

    /// <summary>The instant, and the same time on the agency's clock for an arrest whose instant is not worked out yet (#134's backfill).</summary>
    private static (DateTime Utc, DateTime Local) Cutoff(DateTime utc, AgencySettings settings) =>
        (utc, AgencyLocalTime.FromUtc(utc, AgencyZone(settings)).Local);

    private sealed class HeldArrest
    {
        public Guid Id { get; init; }
        public Guid? ArrestTypeId { get; init; }
        public DateTime ArrestedAt { get; init; }
        public DateTime? ArrestedAtUtc { get; init; }
        public string? Answer { get; init; }
        public DateTime? MagistrateAtUtc { get; init; }
        public DateTime? ProbableCauseAtUtc { get; init; }
        public DateTime? MedicalReleaseAtUtc { get; init; }
    }
}
