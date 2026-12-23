using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Printing;
using Modules.Records.Domain.Common;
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
        var hiding = new HashSet<(string, Guid)>();
        var asked = reports.Distinct().ToList();
        if (asked.Count == 0)
            return hiding;
        var arrests = await PrintPseudonyms.IncidentsOfArrestsAsync(
            db, asked.Where(r => r.OwnerType == InvolvementOwnerTypes.Arrest).Select(r => r.OwnerId), cancellationToken);
        var incidentsOf = new Dictionary<(string, Guid), IReadOnlyList<Guid?>>();
        foreach (var report in asked)
            incidentsOf[report] = report.OwnerType == InvolvementOwnerTypes.Arrest
                ? arrests[report.OwnerId].Cast<Guid?>().ToList()
                : await IncidentsOfAsync(db, report.OwnerType, report.OwnerId, cancellationToken);
        var screens = await LoadAsync(db, user, incidentsOf.Values.SelectMany(i => i), cancellationToken);
        if (screens.IsEmpty)
            return hiding;
        var (plates, vins) = vehicleId is { } id ? await VictimVehicles.NumbersOfAsync(db, id, cancellationToken) : (new HashSet<string>(), new HashSet<string>());
        foreach (var (report, incidents) in incidentsOf)
        {
            var screen = screens.For(incidents);
            if (screen.SeesTrueName)
                continue;
            if (screen.MatchesVehicle(vehicleId, vin: vin) || plates.Any(p => screen.MatchesVehicle(null, plate: p)) || vins.Any(v => screen.MatchesVehicle(null, vin: v)))
                hiding.Add(report);
        }
        return hiding;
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
