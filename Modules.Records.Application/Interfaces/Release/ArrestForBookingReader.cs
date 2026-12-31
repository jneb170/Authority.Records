using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Release;

/// <summary>What starts an <c>arrest-for-booking</c> message (roadmap 1G.0, D26).</summary>
public enum ArrestForBookingTrigger
{
    /// <summary>The arrest is recorded with a charge and the person is being taken to the jail: the default, because the jail needs it then.</summary>
    Recorded = 0,

    /// <summary>The arrest is approved, or needed no approval.</summary>
    Approved,
}

/// <summary>Which arrests an <c>arrest-for-booking</c> message is for: the trigger, and the jail when the agency uses more than one.</summary>
/// <param name="FacilityId">The booking facility (the agency's own list) the person is taken to; null for any.</param>
public sealed record ArrestForBookingConditions(ArrestForBookingTrigger Trigger = ArrestForBookingTrigger.Recorded, Guid? FacilityId = null)
{
    /// <summary>What a rule says, as this message's conditions.</summary>
    public static ArrestForBookingConditions Of(InterfaceRule rule) => new(Enum.Parse<ArrestForBookingTrigger>(rule.Trigger), rule.FacilityId);
}

/// <summary>One arrest as the conditions and the release decision ask about it. Nothing of it is shown.</summary>
/// <param name="Marks">The restrictions it carried when it was read, which the facts were made from.</param>
internal sealed record ArrestForBookingState(
    InterfaceReleaseFacts Facts, RecordRestrictions Marks, long Version, bool HasPerson, int Charges, string? CustodyAnswer, Guid? FacilityId)
{
    /// <summary>
    /// Whether the arrest is one the message is for (D26): of a person, with a charge, who is being taken to that jail. A person
    /// cited and released, or released, is not, and an emergency detention is no arrest. Whether it may go is the decision's.
    /// </summary>
    public bool Meets(ArrestForBookingConditions conditions) =>
        HasPerson && Charges > 0 && CustodyAnswer == ArrestCustodyAnswers.Jail
        && (conditions.FacilityId is not { } facility || FacilityId == facility)
        && (conditions.Trigger == ArrestForBookingTrigger.Recorded || Facts.Approved);
}

/// <summary>
/// Reads arrests for the <c>arrest-for-booking</c> message (roadmap 1G.0 PR 12a): what the release decision asks about them, and,
/// for one that may go, what it says. In system mode, pinned to one agency by the caller (<see cref="InterfaceOutbound"/>): it reads
/// every arrest whatever a reader may see, because the decision must read a record to hold it back.
/// </summary>
internal static class ArrestForBookingReader
{
    /// <summary>
    /// The statuses of what orders nothing: a petition before there is an order, and one closed without an effect. Each list here names
    /// what does <em>not</em> hold a record back, so a status or a disposition that comes later holds it until somebody decides.
    /// </summary>
    private static readonly string[] OrdersNothing =
        [CourtOrders.Noticed, CourtOrders.NoRecords, CourtOrders.CannotIdentify, CourtOrders.Withdrawn];

    /// <summary>The marks that have a fact of their own; any other is a restriction, which goes nowhere (D19).</summary>
    private const RecordRestrictions MarksWithAFact =
        RecordRestrictions.Juvenile | RecordRestrictions.Sealed | RecordRestrictions.HeldForCourtOrder | RecordRestrictions.Nondisclosed;

    /// <summary>
    /// Whether an order's line takes the record away or closes it: such a record leaves no more, from the day the order names it until
    /// the order is finished, when the record is gone or carries its mark. One the order retains is closed (3.3, D16) unless the line says
    /// that it stays in ordinary use. An order that lets somebody see a sealed record does nothing to it (3.3, D19): the seal holds it, and once the seal is
    /// lifted the order must not, or whoever is told why would learn of it. Nor does one that a later order has lifted, whose seal is off, or a line that
    /// retained its record closed and has ended since (D16): that record is in ordinary use again.
    /// </summary>
    /// <param name="isLifted">The order was lifted, or the line that kept the record closed has ended.</param>
    internal static bool TakesAway(string status, string disposition, bool? retainClosed, bool isLifted) =>
        !OrdersNothing.Contains(status) && status != CourtOrders.Verified && !isLifted
        && disposition switch
        {
            CourtOrders.Restrict or CourtOrders.Exempt or CourtOrders.Inspect => false,
            CourtOrders.Retain => retainClosed != false,
            _ => true,
        };

    /// <summary>
    /// Whether an order's line puts the record under nondisclosure: in hand or finished, which changes nothing about what it says, until a later
    /// order has lifted it (3.3, D20). A lift that waits for its second person lifts nothing yet.
    /// </summary>
    internal static bool Restricts(string status, string disposition, bool isLifted) =>
        !OrdersNothing.Contains(status) && disposition == CourtOrders.Restrict && !isLifted;

    /// <summary>The agency's arrests among <paramref name="arrestIds"/>, deleted ones included.</summary>
    public static async Task<IReadOnlyList<ArrestForBookingState>> StatesAsync(
        IApplicationDbContext db, AgencySettings settings, Guid agencyId, IReadOnlyCollection<Guid> arrestIds, CancellationToken cancellationToken)
    {
        RequireSystemMode();
        var ids = arrestIds.ToList();
        // The age the Juvenile mark goes by: the agency's, never below the state's.
        var adultAge = settings.EffectiveInt(ConfigurationKeys.AdultCriminalAge);
        var arrests = await db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking()
            .Where(a => a.AgencyId == agencyId && ids.Contains(a.Id))
            .Select(a => new { a.Id, a.IsDeleted, a.ReviewStatus, a.Version, a.ArrestedAt, HasName = a.NameId != null })
            .ToListAsync(cancellationToken);
        var people = await db.ArrestNameSnapshots.AsNoTracking()
            .Where(s => ids.Contains(s.ArrestId))
            .Select(s => new { s.ArrestId, s.DateOfBirth })
            .ToDictionaryAsync(s => s.ArrestId, s => s.DateOfBirth, cancellationToken);
        var charges = await db.ArrestChargeLinks.AsNoTracking()
            .Where(c => ids.Contains(c.ArrestId))
            .GroupBy(c => c.ArrestId).Select(g => new { g.Key, Lines = g.Count() })
            .ToDictionaryAsync(c => c.Key, c => c.Lines, cancellationToken);
        var custody = await db.ArrestCustodies.AsNoTracking()
            .Where(c => ids.Contains(c.ArrestId))
            .Select(c => new { c.ArrestId, c.Answer, c.FacilityId })
            .ToDictionaryAsync(c => c.ArrestId, cancellationToken);
        var restrictions = await db.RestrictedRecords.AsNoTracking()
            .Where(r => ids.Contains(r.RecordId))
            .ToDictionaryAsync(r => r.RecordId, r => (RecordRestrictions)r.Restrictions, cancellationToken);
        var ordered = (await db.CourtOrders.AsNoTracking()
                .Where(o => !OrdersNothing.Contains(o.Status))
                .SelectMany(o => o.ScopeLines, (o, line) => new
                {
                    o.Status, line.RecordType, line.RecordId, line.Disposition, line.RetainClosed, IsLifted = (o.Lift != null && o.Lift.ConfirmedAtUtc != null) || line.EndedAtUtc != null,
                    OfRetainedLine = o.OfRetainedLineId != null,
                })
                .Where(l => l.RecordType == CourtOrders.ArrestRecord && ids.Contains(l.RecordId))
                .ToListAsync(cancellationToken))
            .ToLookup(l => l.RecordId);

        return arrests.Select(a =>
        {
            var marks = restrictions.GetValueOrDefault(a.Id);
            var place = custody.GetValueOrDefault(a.Id);
            // By the arrest's own copy, which is what goes, on the day of the arrest. Of somebody arrested later for what they did as a
            // child, the date does not tell it.
            var born = people.GetValueOrDefault(a.Id);
            var birthDateTellsAChild = PersonAge.On(born, a.ArrestedAt) is { } age && age < adultAge;
            return new ArrestForBookingState(
                new InterfaceReleaseFacts
                {
                    RecordType = RestrictableRecordTypes.Arrest,
                    RecordId = a.Id,
                    Deleted = a.IsDeleted,
                    // The mark follows the arrested person's age at the conduct, by the arrest's copy of them and by their name record.
                    AboutAChild = marks.HasFlag(RecordRestrictions.Juvenile) || birthDateTellsAChild,
                    AgeKnown = born is not null,
                    BirthDateTellsAChild = birthDateTellsAChild,
                    // An arrest names the arrested person and nobody else, and the message has no field for a victim.
                    NamesAnotherChild = false,
                    NamesVictimWithPseudonym = false,
                    NamesChildVictim = false,
                    RestrictedByAgency = (marks & ~MarksWithAFact) != 0,
                    Sealed = marks.HasFlag(RecordRestrictions.Sealed),
                    HeldForCourtOrder = marks.HasFlag(RecordRestrictions.HeldForCourtOrder),
                    OrderedAway = ordered[a.Id].Any(l => TakesAway(l.Status, l.Disposition, l.RetainClosed, l.IsLifted)),
                    OrderedAwayByCustodiansAlone = !ordered[a.Id].Any(l => !l.OfRetainedLine && TakesAway(l.Status, l.Disposition, l.RetainClosed, l.IsLifted)),
                    // By the mark, or from the day an order names it, before the order is carried out.
                    UnderNondisclosure = marks.HasFlag(RecordRestrictions.Nondisclosed) || ordered[a.Id].Any(l => Restricts(l.Status, l.Disposition, l.IsLifted)),
                    MarkedNondisclosed = marks.HasFlag(RecordRestrictions.Nondisclosed),
                    // By what an approved report is, not by what waits: a review status that comes later is not approved until somebody decides.
                    Approved = a.ReviewStatus is ReviewStatuses.Approved or ReviewStatuses.NotRequired,
                },
                marks, a.Version, a.HasName && people.ContainsKey(a.Id), charges.GetValueOrDefault(a.Id), place?.Answer, place?.FacilityId);
        }).ToList();
    }

    /// <summary>
    /// What each of <paramref name="arrestIds"/> says, by the message type's keys; one that is not the agency's, was voided or has no person is left out. Read
    /// before the facts the decision is made on, so nothing newer than the decision is ever sent. A send reads one and the sent-against-due report many, both
    /// here: what the report compares is made as what is sent is.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, ArrestForBookingSource>> ReadAsync(
        IApplicationDbContext db, ICaseAssigneeDirectory agencies, AgencySettings settings, Guid agencyId, IReadOnlyCollection<Guid> arrestIds, CancellationToken cancellationToken)
    {
        RequireSystemMode();
        var ids = arrestIds.ToList();
        var arrests = await db.Arrests.AsNoTracking().Where(a => a.AgencyId == agencyId && ids.Contains(a.Id)).ToListAsync(cancellationToken);
        var people = await db.ArrestNameSnapshots.AsNoTracking().Where(s => ids.Contains(s.ArrestId)).ToDictionaryAsync(s => s.ArrestId, cancellationToken);
        arrests.RemoveAll(a => !people.ContainsKey(a.Id));
        if (arrests.Count == 0)
            return new Dictionary<Guid, ArrestForBookingSource>();

        var facilities = await db.ArrestCustodies.AsNoTracking().Where(c => ids.Contains(c.ArrestId))
            .Select(c => new { c.ArrestId, c.FacilityId }).ToDictionaryAsync(c => c.ArrestId, c => c.FacilityId, cancellationToken);
        var lines = (await db.ArrestChargeLinks.AsNoTracking()
                .Where(l => ids.Contains(l.ArrestId))
                .OrderBy(l => l.Sequence ?? int.MaxValue).ThenBy(l => l.LinkedAtUtc).ThenBy(l => l.Id)
                .ToListAsync(cancellationToken))
            .ToLookup(l => l.ArrestId);
        var chargeIds = lines.SelectMany(l => l).Select(l => l.ChargeId).Distinct().ToList();
        // A charge taken out of the catalog since is still what the person was arrested for.
        var charges = await db.Charges.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking()
            .Where(c => chargeIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, cancellationToken);
        var officers = await OfficersOfRecordReader.ForArrestsAsync(db, ids, cancellationToken);

        var itemIds = people.Values
            .SelectMany(p => new[] { p.SuffixId, p.SexId, p.RaceId, p.EthnicityId, p.HairColorId, p.EyeColorId, p.DriversLicenseStateId })
            .Concat(facilities.Values).OfType<Guid>().Distinct().ToList();
        var items = await db.PicklistItems.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking()
            .Where(p => itemIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Value, p.Label })
            .ToDictionaryAsync(p => p.Id, cancellationToken);
        string? Code(Guid? id) => id is { } known ? items.GetValueOrDefault(known)?.Value : null;
        string? Words(Guid? id) => id is { } known ? items.GetValueOrDefault(known)?.Label : null;

        var zone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));
        var agency = await AgencyNameAsync(agencies, agencyId, cancellationToken);
        var ori = NibrsSettings.Ori(settings.Effective(ConfigurationKeys.AgencyOri));
        return arrests.ToDictionary(a => a.Id, SourceOf);

        ArrestForBookingSource SourceOf(Arrest arrest)
        {
            var person = people[arrest.Id];
            var officer = officers.GetValueOrDefault(arrest.Id)?.FirstOrDefault(o => o.Role == OfficerOfRecordRoles.Arresting);
            var at = RecordTimes.Read(arrest.ArrestedAtUtc, arrest.ArrestedAtOffsetMinutes, arrest.TimeZoneId, arrest.ArrestedAt, zone);
            var values = new Dictionary<string, object?>
            {
                [ArrestForBookingMessage.Agency] = agency,
                [ArrestForBookingMessage.AgencyOri] = ori,
                [ArrestForBookingMessage.ArrestNumber] = arrest.ArrestNum,
                [ArrestForBookingMessage.ArrestedOn] = DateOnly.FromDateTime(at.Local),
                [ArrestForBookingMessage.ArrestedAt] = arrest.ArrestedAtTimeUnknown ? null : at.ToDateTimeOffset(),
                [ArrestForBookingMessage.Facility] = Words(facilities.GetValueOrDefault(arrest.Id)),
                [ArrestForBookingMessage.Officer] = officer?.Name,
                [ArrestForBookingMessage.OfficerBadge] = officer?.BadgeNumber,
                [ArrestForBookingMessage.LastName] = person.LastOrBusinessName,
                [ArrestForBookingMessage.FirstName] = person.FirstName,
                [ArrestForBookingMessage.MiddleName] = person.MiddleName,
                [ArrestForBookingMessage.Suffix] = Words(person.SuffixId),
                [ArrestForBookingMessage.DateOfBirth] = person.DateOfBirth is { } born ? DateOnly.FromDateTime(born) : null,
                [ArrestForBookingMessage.Sex] = Code(person.SexId),
                [ArrestForBookingMessage.Race] = Code(person.RaceId),
                [ArrestForBookingMessage.Ethnicity] = Code(person.EthnicityId),
                [ArrestForBookingMessage.Height] = person.HeightInches,
                [ArrestForBookingMessage.Weight] = person.WeightLbs,
                [ArrestForBookingMessage.HairColor] = Code(person.HairColorId),
                [ArrestForBookingMessage.EyeColor] = Code(person.EyeColorId),
                [ArrestForBookingMessage.PlaceOfBirth] = person.PlaceOfBirth,
                [ArrestForBookingMessage.LicenseNumber] = person.DriversLicenseNumber,
                [ArrestForBookingMessage.LicenseState] = Code(person.DriversLicenseStateId),
            };
            var written = lines[arrest.Id].Select((line, i) => ChargeOf(line, charges[line.ChargeId], i + 1, settings.State)).ToList();
            var peopleIds = new[] { arrest.NameId, person.SourceNameId }.OfType<Guid>().Distinct().ToList();
            return new ArrestForBookingSource(arrest.Id, arrest.Version, values, written, peopleIds);
        }
    }

    /// <summary>
    /// What names a voided arrest to the system that was sent it, or null when it is not the agency's or is not voided (PR 13b). Read before the facts, as
    /// <see cref="ReadAsync"/> is.
    /// </summary>
    public static async Task<ArrestCancelledSource?> ReadVoidedAsync(
        IApplicationDbContext db, ICaseAssigneeDirectory agencies, AgencySettings settings, Guid agencyId, Guid arrestId, CancellationToken cancellationToken)
    {
        RequireSystemMode();
        var arrest = await db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking()
            .Where(a => a.Id == arrestId && a.AgencyId == agencyId && a.IsDeleted)
            .Select(a => new { a.Version, a.ArrestNum }).FirstOrDefaultAsync(cancellationToken);
        return arrest is null
            ? null
            : new ArrestCancelledSource(arrestId, arrest.Version, new Dictionary<string, string?>
            {
                [ArrestForBookingMessage.Agency] = await AgencyNameAsync(agencies, agencyId, cancellationToken),
                [ArrestForBookingMessage.AgencyOri] = NibrsSettings.Ori(settings.Effective(ConfigurationKeys.AgencyOri)),
                [ArrestForBookingMessage.ArrestNumber] = arrest.ArrestNum,
            });
    }

    private static async Task<string> AgencyNameAsync(ICaseAssigneeDirectory agencies, Guid agencyId, CancellationToken cancellationToken) =>
        await agencies.GetAgencyNameAsync(agencyId, cancellationToken) ?? "The arresting agency";

    private static IReadOnlyDictionary<string, object?> ChargeOf(ArrestChargeLink line, Charge charge, int place, StateProfile state) =>
        new Dictionary<string, object?>
        {
            [ArrestForBookingMessage.ChargeSequence] = place,
            [ArrestForBookingMessage.Offense] = charge.OffenseName,
            [ArrestForBookingMessage.OffenseLevel] = charge.OffenseLevel?.Label() ?? charge.ChargeLevel,
            [ArrestForBookingMessage.Statute] = charge.StatuteCitation ?? charge.StatuteCode,
            // The state's own list of codes, for an agency of a state that has one.
            [ArrestForBookingMessage.StateOffenseCode] = state.HasDpsOffenseCodeList ? charge.DpsOffenseCode : null,
            [ArrestForBookingMessage.Counts] = line.Counts,
            [ArrestForBookingMessage.OffenseDate] = line.OffenseDate,
        };

    /// <summary>Outside system mode a restricted arrest is not found, so the decision would never be asked about it: a fault of ours.</summary>
    private static void RequireSystemMode()
    {
        if (!SystemAccess.IsActive)
            throw new InvalidOperationException("Arrests are read for another system in system mode only.");
    }
}
