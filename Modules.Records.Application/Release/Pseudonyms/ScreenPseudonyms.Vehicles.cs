using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Printing;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Application.Release.Pseudonyms;

/// <summary>
/// A protected victim's vehicle (the owner's ruling of 23 December 2026; <see cref="VictimVehicles"/>): what a save keeps of one the
/// caller was not shown, and which reports the vehicle's own page may not tie it to.
/// </summary>
internal sealed partial class ScreenPseudonyms
{
    /// <summary>
    /// The vehicle leads back to a victim with a pseudonym in force on <paramref name="incidentIds"/> whom the screens hide from this
    /// caller, so its row came to them with no record and no plate, as <see cref="HidesPersonAsync"/> says of a person.
    /// </summary>
    public static async Task<bool> HidesVehicleAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyList<Guid?> incidentIds, Guid vehicleId, string? plate, string? vin,
        CancellationToken cancellationToken)
    {
        var screen = (await LoadAsync(db, user, incidentIds, cancellationToken)).For(incidentIds);
        return !screen.SeesTrueName && screen.MatchesVehicle(vehicleId, plate, vin);
    }

    /// <summary>
    /// Those of <paramref name="reports"/> that show the vehicle to this caller only as one withheld, so that the vehicle's page, or
    /// the page of a property item that names it, leaves them out and says nothing: a report shown there would say whose
    /// pseudonym it carries. Nothing is recorded for a caller who may see the victim's name: the page names no victim, and a pseudonym
    /// in the trail of a vehicle would itself tie the two. Opening the report records it.
    /// </summary>
    /// <param name="vin">The VIN of a copy that names no vehicle record, or another than the record has now.</param>
    public static async Task<IReadOnlySet<(string OwnerType, Guid OwnerId)>> ReportsHidingVehicleAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid? vehicleId, IEnumerable<(string OwnerType, Guid OwnerId)> reports,
        CancellationToken cancellationToken, string? vin = null)
    {
        var screens = await HidingScreensAsync(db, user, reports, cancellationToken);
        if (screens.Count == 0)
            return new HashSet<(string, Guid)>();
        var (plates, vins) = vehicleId is { } id ? await VictimVehicles.PlatesAndVinsOfAsync(db, [id], shownTo: null, cancellationToken) : (new HashSet<string>(), new HashSet<string>());
        return screens.Where(s => s.Screen.MatchesVehicle(vehicleId, vin: vin)
                || plates.Any(p => s.Screen.MatchesVehicle(null, plate: p)) || vins.Any(v => s.Screen.MatchesVehicle(null, vin: v)))
            .Select(s => s.Report).ToHashSet();
    }

    /// <summary>
    /// Those of <paramref name="reports"/> on which the person <paramref name="nameId"/> names is a victim shown to this caller by a pseudonym,
    /// so that a list of what those reports say of the person leaves them out and says nothing. Nothing is recorded, as for
    /// <see cref="ReportsHidingVehicleAsync"/>.
    /// </summary>
    public static async Task<IReadOnlySet<(string OwnerType, Guid OwnerId)>> ReportsHidingPersonAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid nameId, IEnumerable<(string OwnerType, Guid OwnerId)> reports,
        CancellationToken cancellationToken) =>
        (await HidingScreensAsync(db, user, reports, cancellationToken)).Where(s => s.Screen.Matches(nameId)).Select(s => s.Report).ToHashSet();

    /// <summary>
    /// The reports among <paramref name="reports"/> that are, or are linked to, an incident on which a victim has a pseudonym and this caller may
    /// not see who it is. A record that says something of a place names none of them as its source: the place can be that victim's home (roadmap
    /// 1.12, D17). A citation counts, as a field contact's link to one does, though its own screens keep the true name: it leads to its incident. It does
    /// not lead to one whose seal is closed to the caller: nothing on the citation tells of that one, and a source kept back would (3.3 D25).
    /// </summary>
    public static async Task<IReadOnlySet<(string OwnerType, Guid OwnerId)>> ReportsHidingAVictimAsync(
        IApplicationDbContext db, ICurrentUserContext user, IEnumerable<(string OwnerType, Guid OwnerId)> reports, CancellationToken cancellationToken)
    {
        var asked = reports.Distinct().ToList();
        if (asked.Count == 0)
            return new HashSet<(string, Guid)>();
        var incidentsOf = await IncidentsLedToAsync(db, asked, cancellationToken);
        var screens = await LoadAsync(db, user, asked.SelectMany(r => incidentsOf(r.OwnerType, r.OwnerId)), cancellationToken);
        return asked.Where(r => screens.For(incidentsOf(r.OwnerType, r.OwnerId)) is { IsNothing: false, SeesTrueName: false }).ToHashSet();
    }

    /// <summary>
    /// The incidents each of <paramref name="reports"/> leads this caller to: an incident itself, and those an arrest or a citation is linked to,
    /// whatever the caller can see (<see cref="PrintPseudonyms.IncidentsOfLinksAsync"/>), but for a citation's whose seal is closed to them: nothing
    /// on the citation tells of that one, so keeping the citation back would (3.3 D25). An arrest's own screens show its people under it.
    /// </summary>
    internal static async Task<Func<string, Guid, IReadOnlyList<Guid?>>> IncidentsLedToAsync(
        IApplicationDbContext db, IReadOnlyCollection<(string OwnerType, Guid OwnerId)> reports, CancellationToken cancellationToken)
    {
        var linked = await PrintPseudonyms.IncidentsOfLinksAsync(db, reports, cancellationToken);
        var cited = reports.Where(r => r.OwnerType == InvolvementOwnerTypes.Citation).SelectMany(r => linked(r.OwnerType, r.OwnerId)).Distinct().ToList();
        var closed = cited.Count == 0
            ? []
            : await db.RestrictedRecords.SealsClosedTo(db.Access).Where(id => cited.Contains(id)).ToHashSetAsync(cancellationToken);
        return (type, id) => linked(type, id).Where(i => type != InvolvementOwnerTypes.Citation || !closed.Contains(i)).Cast<Guid?>().ToList();
    }

    /// <summary>Each of <paramref name="reports"/> that hides a victim's name from this caller, with what it is shown under.</summary>
    private static async Task<IReadOnlyList<((string OwnerType, Guid OwnerId) Report, ScreenSubstitution Screen)>> HidingScreensAsync(
        IApplicationDbContext db, ICurrentUserContext user, IEnumerable<(string OwnerType, Guid OwnerId)> reports, CancellationToken cancellationToken)
    {
        var asked = reports.Distinct().ToList();
        if (asked.Count == 0)
            return [];
        var arrests = await PrintPseudonyms.IncidentsOfArrestsAsync(
            db, asked.Where(r => r.OwnerType == InvolvementOwnerTypes.Arrest).Select(r => r.OwnerId), cancellationToken);
        var incidentsOf = new Dictionary<(string, Guid), IReadOnlyList<Guid?>>();
        foreach (var report in asked)
            incidentsOf[report] = report.OwnerType == InvolvementOwnerTypes.Arrest
                ? arrests[report.OwnerId].Cast<Guid?>().ToList()
                : await IncidentsOfAsync(db, report.OwnerType, report.OwnerId, cancellationToken);
        var screens = await LoadAsync(db, user, incidentsOf.Values.SelectMany(i => i), cancellationToken);
        return screens.IsEmpty ? [] : incidentsOf.Select(r => (Report: r.Key, Screen: screens.For(r.Value))).Where(r => !r.Screen.SeesTrueName).ToList();
    }

    /// <summary>
    /// Refuses to move a vehicle out of the role Victim Vehicle, or to take it off the report in that role, for a caller who was shown it
    /// withheld: the role may be all that hides it, and its plate would then stand in the report's text for them to read.
    /// </summary>
    public static async Task EnsureMayTakeRoleAwayAsync(
        IApplicationDbContext db, ICurrentUserContext user, VehicleInvolvement entry, CancellationToken cancellationToken)
    {
        if (!await db.PicklistItems.AsNoTracking().AnyAsync(p => p.Id == entry.RoleId && p.Value == VehicleInvolvementRoles.VictimVehicle, cancellationToken))
            return;
        var incidents = await IncidentsOfAsync(db, entry.OwnerType, entry.OwnerId, cancellationToken);
        if (await HidesVehicleAsync(db, user, incidents, entry.VehicleId, entry.Snapshot?.PlateNumber, entry.Snapshot?.Vin, cancellationToken))
            throw new DomainException(PseudonymScreens.VehicleRoleHeldCode, PseudonymScreens.VehicleRoleHeldMessage);
    }

    /// <summary>
    /// Those of <paramref name="reports"/> that the page of a piece of evidence may not name to this caller, because the item is a vehicle
    /// that its own report hides from them and the other shows, or the other way round: whoever could read both would know whose it is.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> ReportsTellingOfVehicleAsync(
        IApplicationDbContext db, ICurrentUserContext user, EvidenceItem item, IEnumerable<(string OwnerType, Guid OwnerId)> reports,
        CancellationToken cancellationToken)
    {
        // A case has no vehicles of its own: it is named through a report that lists the item, which is asked here.
        var others = reports.Where(r => r.OwnerType is InvolvementOwnerTypes.Incident or InvolvementOwnerTypes.Arrest or InvolvementOwnerTypes.Citation
            && r.OwnerId != item.OwnerId).Distinct().ToList();
        if (others.Count == 0)
            return new HashSet<Guid>();
        var vehicle = (await VictimVehicles.OfPropertyAsync(db, [item.PropertyItemId], cancellationToken)).GetValueOrDefault(item.PropertyItemId);
        var own = (item.OwnerType, item.OwnerId);
        var hiding = await ReportsHidingVehicleAsync(db, user, vehicle, others.Append(own), cancellationToken, vin: item.IntakeCopy.SerialNumberAsMarked);
        return others.Where(r => hiding.Contains(r) != hiding.Contains(own)).Select(r => r.OwnerId).ToHashSet();
    }
}
