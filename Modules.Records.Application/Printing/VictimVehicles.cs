using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Printing;

/// <summary>
/// The vehicles that lead back to a victim with a pseudonym in force (roadmap 1.27 and 1.17; the owner's ruling of 23 December
/// 2026): each one a record ties to them, and the plates, VINs and owner-applied numbers it has been recorded with. A vehicle's own page
/// names who owns it, so a report or a contact that shows its record or plate beside the pseudonym says who the pseudonym is.
/// </summary>
/// <remarks>
/// A vehicle is the victim's when they are linked to it in the vehicle index in any role (a link removed as entered in error
/// included: its agency still reads the name there), are its driver or owner on a report, the owner of it as property on one, were in it
/// on a field contact, or were cited in it; under any name record that stands for them, a duplicate nobody has merged included. So is one that
/// any report they are a victim on, or an arrest linked to it, lists in the role Victim Vehicle, whoever else it names with it. So one they
/// share with someone else, the suspect included, is theirs too. Read to decide, whatever the caller can
/// see, and never shown.
/// </remarks>
/// <param name="Ids">The vehicle records.</param>
/// <param name="Plates">Their plates in normal form (<see cref="VehicleNumbers.NormalizePlate"/>), with those seen on a contact or a citation and in no record.</param>
/// <param name="Vins">Their VINs in normal form.</param>
/// <param name="OwnerAppliedNumbers">Their owner-applied numbers, looked for in free text only: one is not unique enough to say which vehicle a row is.</param>
internal sealed record VictimVehicles(
    IReadOnlySet<Guid> Ids, IReadOnlySet<string> Plates, IReadOnlySet<string> Vins, IReadOnlySet<string> OwnerAppliedNumbers)
{
    public static readonly VictimVehicles None = new(new HashSet<Guid>(), new HashSet<string>(), new HashSet<string>(), new HashSet<string>());

    /// <summary>The vehicle is one of these, by its record or else by its plate or VIN, whatever state the plate is from.</summary>
    public bool Holds(Guid? vehicleId, string? plate, string? vin) =>
        (vehicleId is { } id && Ids.Contains(id))
        || (VehicleNumbers.NormalizePlate(plate) is { } number && Plates.Contains(number))
        || (VehicleNumbers.NormalizeVin(vin) is { } normal && Vins.Contains(normal));

    /// <summary>What is typed for a plate when there was none to read: the same on anybody's vehicle, so it leads back to nobody.</summary>
    private static readonly HashSet<string> NoPlate = new(StringComparer.Ordinal)
    {
        "NONE", "NOPLATE", "NOPLATES", "NOTAG", "NOTAGS", "UNK", "UNKN", "UNKNOWN", "UNREADABLE", "MISSING", "TEMP", "TEMPTAG", "TEMPORARY",
        "TEMPTAGS", "PAPER", "PAPERTAG", "PAPERTAGS", "PAPERPLATE", "DEALER", "DEALERTAG", "BUYERTAG", "BUYERSTAG", "STOLEN", "EXPIRED", "PARTIAL",
        "NOTVISIBLE", "OBSCURED", "COVERED", "ILLEGIBLE", "NOTAPPLICABLE",
    };

    /// <summary>A plate in normal form; null when what was typed says there was none, in a vehicle record as on a contact or a citation.</summary>
    public static string? SeenPlate(string? plate) =>
        VehicleNumbers.NormalizePlate(plate) is { Length: >= VehicleNumbers.MinimumPlateMatchLength } number && !NoPlate.Contains(number) ? number : null;

    /// <summary>A VIN in normal form; null when it has no digit, as every VIN does ("UNKNOWN" typed for one nobody could read).</summary>
    public static string? SeenVin(string? vin) => VehicleNumbers.NormalizeVin(vin) is { } number && number.Any(char.IsAsciiDigit) ? number : null;

    /// <summary>
    /// An owner-applied number no other number in a text is taken for: six characters, or four with a letter and a digit among them. A
    /// shorter one ("1234", "2003") is also a house number, the end of a phone or a year.
    /// </summary>
    private static bool IsDistinctive(string number)
    {
        var characters = number.Where(char.IsLetterOrDigit).ToList();
        return characters.Count >= 6 || (characters.Count >= 4 && characters.Any(char.IsDigit) && characters.Any(char.IsLetter));
    }

    /// <summary>The numbers to withhold from free text.</summary>
    public IEnumerable<ProtectedTerm> Terms => Plates.Concat(Vins).Concat(OwnerAppliedNumbers.Where(IsDistinctive))
        .Select(number => new ProtectedTerm(number, IsPhone: false, Replacement: null, IsVehicleNumber: true));

    /// <summary>What a victim's name record says they are called, and when they were born.</summary>
    internal sealed record KnownAs(Guid Person, IReadOnlyList<(string? Last, string? First)> Names, IReadOnlySet<DateTime> Births)
    {
        /// <summary>The dates of birth that show somebody else where no other is known: those a record had before, beside a name it had before.</summary>
        public IReadOnlySet<DateTime> OthersBirths { get; init; } = new HashSet<DateTime>();
    }

    /// <summary>
    /// The other name records that say the same full name as one of <paramref name="people"/>, with no date of birth that shows someone else,
    /// each with the person it matches: a duplicate nobody has merged names the victim as well as their own record does, and a report
    /// that prints one shows the pseudonym (<see cref="PseudonymSubstitution.VictimOf"/>).
    /// </summary>
    public static async Task<IReadOnlyList<(Guid NameId, Guid Person)>> DuplicatesAsync(
        IApplicationDbContext db, IReadOnlyList<KnownAs> people, CancellationToken cancellationToken)
    {
        var known = Keys(people);
        if (known.Count == 0)
            return [];
        var lasts = known.Select(n => n.Last).Distinct().ToList();
        var firsts = known.Select(n => n.First).Distinct().ToList();
        var records = await db.NameMatchKeyReadModels.AsNoTracking()
            .Where(k => k.NameType == NameTypes.Person && !k.IsUnidentified && lasts.Contains(k.LastNameKey) && k.FirstNameKey != null && firsts.Contains(k.FirstNameKey))
            .Select(k => new { k.NameId, k.LastNameKey, k.FirstNameKey, k.DateOfBirth }).ToListAsync(cancellationToken);
        return records.SelectMany(k => known
                .Where(n => n.Last == k.LastNameKey && n.First == k.FirstNameKey && IsBorn(n, k.DateOfBirth))
                .Select(n => (k.NameId, n.Person)))
            .Distinct().ToList();
    }

    /// <summary>As <see cref="DuplicatesAsync"/>, for the name records that reports made <paramref name="copies"/> of, by what each copy says.</summary>
    public static IReadOnlyList<(Guid NameId, Guid Person)> DuplicatesAmong(
        IReadOnlyList<KnownAs> people, IEnumerable<(Guid? NameId, string? Last, string? First, DateTime? Born)> copies)
    {
        var known = Keys(people).ToLookup(n => (n.Last, n.First));
        return copies.Where(c => c.NameId is not null && !string.IsNullOrWhiteSpace(c.First))
            .SelectMany(c => MatchNormalizer.NameForms(c.Last).SelectMany(last => known[(last, MatchNormalizer.Name(c.First))])
                .Where(n => IsBorn(n, c.Born)).Select(n => (c.NameId!.Value, n.Person)))
            .Distinct().ToList();
    }

    /// <summary>The names of <paramref name="people"/> as the name index matches them: those with a first name, since a surname alone names nobody.</summary>
    private static List<(Guid Person, KnownAs Known, string Last, string First)> Keys(IReadOnlyList<KnownAs> people) =>
        people.SelectMany(p => p.Names.Where(n => !string.IsNullOrWhiteSpace(n.First))
            .SelectMany(n => MatchNormalizer.NameForms(n.Last).Select(last => (p.Person, Known: p, Last: last, First: MatchNormalizer.Name(n.First)))))
            .Where(n => n.First.Length > 0).ToList();

    /// <summary>The date of birth does not show somebody else.</summary>
    private static bool IsBorn((Guid Person, KnownAs Known, string Last, string First) name, DateTime? born) => born is not { } day
        || (name.Known.Births.Count == 0 ? !name.Known.OthersBirths.Contains(day.Date) : name.Known.Births.Contains(day.Date));

    /// <summary>The vehicles of each victim in <paramref name="personOf"/>, which gives the person each name record stands for.</summary>
    public static async Task<IReadOnlyDictionary<Guid, VictimVehicles>> OfAsync(
        IApplicationDbContext db, IReadOnlyDictionary<Guid, Guid> personOf, CancellationToken cancellationToken)
    {
        if (personOf.Count == 0)
            return new Dictionary<Guid, VictimVehicles>();
        var access = db.Access;
        var names = personOf.Keys.ToList();
        var ties = new HashSet<(Guid Person, Guid VehicleId)>();
        var plates = new HashSet<(Guid Person, string Plate)>();
        void Tie(Guid? nameId, Guid? vehicleId)
        {
            if (nameId is { } name && vehicleId is { } vehicle && personOf.TryGetValue(name, out var person))
                ties.Add((person, vehicle));
        }
        void Plate(Guid? nameId, string? plate)
        {
            if (nameId is { } name && SeenPlate(plate) is { } number && personOf.TryGetValue(name, out var person))
                plates.Add((person, number));
        }

        foreach (var link in await db.VehiclePersonLinks.AsNoTracking()
                     .Where(l => names.Contains(l.NameId)).Select(l => new { l.NameId, l.VehicleId }).ToListAsync(cancellationToken))
            Tie(link.NameId, link.VehicleId);

        foreach (var seen in await db.VehicleInvolvements.AsNoTracking().ReadToDecide(access)
                     .Where(i => (i.DriverNameId != null && names.Contains(i.DriverNameId.Value))
                                 || (i.OwnerNameId != null && names.Contains(i.OwnerNameId.Value)))
                     .Select(i => new { i.VehicleId, i.DriverNameId, i.OwnerNameId }).ToListAsync(cancellationToken))
        {
            Tie(seen.DriverNameId, seen.VehicleId);
            Tie(seen.OwnerNameId, seen.VehicleId);
        }

        // Listed as a victim's on a report they are a victim on, which need not say who drove or owns it. Only as it is listed now: an entry
        // in the wrong role is put right by moving it, which whoever is not shown the vehicle may not do (EnsureMayTakeRoleAwayAsync).
        var victimOn = await VictimOnAsync(db, names, cancellationToken);
        var reports = victimOn.Select(r => r.OwnerId).Distinct().ToList();
        var victimVehicle = RolesOf(db, PicklistTypes.VehicleInvolvementRole, VehicleInvolvementRoles.VictimVehicle);
        foreach (var listed in await db.VehicleInvolvements.AsNoTracking().ReadToDecide(access)
                     .Where(i => !i.IsDeleted && reports.Contains(i.OwnerId) && victimVehicle.Contains(i.RoleId))
                     .Select(i => new { i.OwnerType, i.OwnerId, i.VehicleId }).ToListAsync(cancellationToken))
            foreach (var victim in victimOn.Where(r => r.OwnerType == listed.OwnerType && r.OwnerId == listed.OwnerId))
                Tie(victim.NameId, listed.VehicleId);

        // The vehicle as property on a report (stolen, recovered): its item names the record (1.9 D24).
        var owned = await db.PropertyInvolvements.AsNoTracking().ReadToDecide(access)
            .Where(i => i.OwnerNameId != null && names.Contains(i.OwnerNameId.Value))
            .Join(db.PropertyItems.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(p => p.VehicleId != null),
                i => i.PropertyItemId, p => p.Id, (i, p) => new { i.OwnerNameId, p.VehicleId }).ToListAsync(cancellationToken);
        foreach (var item in owned)
            Tie(item.OwnerNameId, item.VehicleId);

        foreach (var contact in await db.FieldContacts.AsNoTracking().ReadToDecide(access)
                     .Where(c => c.Persons.Any(p => p.InVehicleLineId != null && p.NameId != null && names.Contains(p.NameId.Value)))
                     .Select(c => new
                     {
                         People = c.Persons.Select(p => new { p.NameId, p.InVehicleLineId }).ToList(),
                         Vehicles = c.Vehicles.Select(v => new { v.Id, v.VehicleId, v.PlateNumber }).ToList(),
                     }).ToListAsync(cancellationToken))
            foreach (var person in contact.People)
                if (contact.Vehicles.FirstOrDefault(v => v.Id == person.InVehicleLineId) is { } vehicle)
                {
                    Tie(person.NameId, vehicle.VehicleId);
                    Plate(person.NameId, vehicle.PlateNumber);
                }

        var cited = await db.Citations.AsNoTracking().ReadToDecide(access)
            .Where(c => c.DefendantNameId != null && names.Contains(c.DefendantNameId.Value))
            .Select(c => new { c.Id, c.DefendantNameId }).ToListAsync(cancellationToken);
        if (cited.Count > 0)
        {
            var defendantOf = cited.ToDictionary(c => c.Id, c => c.DefendantNameId);
            var citations = defendantOf.Keys.ToList();
            foreach (var vehicle in await db.CitationVehicles.AsNoTracking()
                         .Where(v => v.AgencyId == access.AgencyId && citations.Contains(v.CitationId) && v.PlateNumber != null)
                         .Select(v => new { v.CitationId, v.PlateNumber }).ToListAsync(cancellationToken))
                Plate(defendantOf[vehicle.CitationId], vehicle.PlateNumber);
            foreach (var link in await db.CitationVehicleLinks.AsNoTracking()
                         .Where(l => citations.Contains(l.CitationId) && l.VehicleId != null)
                         .Select(l => new { l.CitationId, l.VehicleId }).ToListAsync(cancellationToken))
                Tie(defendantOf[link.CitationId], link.VehicleId);
        }

        var numbers = await NumbersOfAsync(db, ties.Select(t => t.VehicleId).Distinct().ToList(), cancellationToken);
        return personOf.Values.Distinct().ToDictionary(person => person, person =>
        {
            var ids = ties.Where(t => t.Person == person).Select(t => t.VehicleId).ToHashSet();
            HashSet<string> Of(NumberKind kind) =>
                numbers.Where(n => n.Kind == kind && ids.Contains(n.VehicleId)).Select(n => n.Number).ToHashSet(StringComparer.Ordinal);
            var own = Of(NumberKind.Plate);
            own.UnionWith(plates.Where(p => p.Person == person).Select(p => p.Plate));
            return new VictimVehicles(ids, own, Of(NumberKind.Vin), Of(NumberKind.OwnerApplied));
        });
    }

    /// <summary>The default role of a person a report says is its victim.</summary>
    private const string VictimRole = "Victim";

    /// <summary>
    /// Every report one of <paramref name="names"/> is a victim on, whichever report is being shown: in the role Victim, as a victim in the
    /// incident's NIBRS section, or in any role with a pseudonym in force, on it or on an incident the arrest is linked to.
    /// </summary>
    private static async Task<IReadOnlyList<(string OwnerType, Guid OwnerId, Guid NameId)>> VictimOnAsync(
        IApplicationDbContext db, IReadOnlyList<Guid> names, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var victim = RolesOf(db, PicklistTypes.NameInvolvementRole, VictimRole);
        var inForce = db.VictimPseudonyms.AsNoTracking().ReadToDecide(access).Where(p => p.WithdrawnAtUtc == null);
        var on = (await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
                .Where(i => names.Contains(i.NameId)
                    && ((!i.IsDeleted && i.UnlinkedAtUtc == null && victim.Contains(i.RoleId)) || inForce.Any(p => p.InvolvementId == i.Id)))
                .Select(i => new { i.OwnerType, i.OwnerId, i.NameId }).ToListAsync(cancellationToken))
            // Whatever role the report gives them: a complainant is often its victim in the NIBRS section.
            .Concat(await db.Incidents.AsNoTracking().ReadToDecide(access)
                .SelectMany(i => i.Victims, (i, v) => new { i.Id, v.NameId }).Where(v => v.NameId != null && names.Contains(v.NameId.Value))
                .Select(v => new { OwnerType = InvolvementOwnerTypes.Incident, OwnerId = v.Id, NameId = v.NameId!.Value }).ToListAsync(cancellationToken))
            // The name the pseudonym was recorded for, which its entry on the report may no longer name.
            .Concat(await inForce.Where(p => names.Contains(p.NameId)).Select(p => new { p.OwnerType, p.OwnerId, p.NameId }).ToListAsync(cancellationToken))
            .Select(r => (r.OwnerType, r.OwnerId, r.NameId)).Distinct().ToList();

        var incidents = on.Where(r => r.OwnerType == InvolvementOwnerTypes.Incident).Select(r => r.OwnerId).Distinct().ToList();
        if (incidents.Count == 0)
            return on;
        var arrests = (await db.IncidentArrestLinks.AsNoTracking().Where(l => incidents.Contains(l.IncidentId))
                .Select(l => new { l.IncidentId, l.ArrestId }).ToListAsync(cancellationToken))
            .Concat(await db.Arrests.AsNoTracking().ReadToDecide(access)
                .Where(a => a.PrimaryIncidentId != null && incidents.Contains(a.PrimaryIncidentId.Value))
                .Select(a => new { IncidentId = a.PrimaryIncidentId!.Value, ArrestId = a.Id }).ToListAsync(cancellationToken))
            .ToLookup(a => a.IncidentId, a => a.ArrestId);
        return [.. on.Concat(on.Where(r => r.OwnerType == InvolvementOwnerTypes.Incident)
            .SelectMany(r => arrests[r.OwnerId].Select(arrest => (OwnerType: InvolvementOwnerTypes.Arrest, OwnerId: arrest, r.NameId)))).Distinct()];
    }

    /// <summary>The agency's picklist items of a role, as a subquery.</summary>
    private static IQueryable<Guid> RolesOf(IApplicationDbContext db, string picklist, string role)
    {
        var agency = db.Access.AgencyId;
        return db.PicklistItems.AsNoTracking().Where(p => p.AgencyId == agency && p.PicklistType == picklist && p.Value == role).Select(p => p.Id);
    }

    /// <summary>
    /// The vehicle record each of the property items names (roadmap 1.9 D24), deleted ones included, by the item: what tells a copy of
    /// one, on a report or in evidence, from any other property.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, Guid?>> OfPropertyAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> propertyItemIds, CancellationToken cancellationToken) =>
        await db.PropertyItems.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(p => propertyItemIds.Contains(p.Id) && p.VehicleId != null)
            .ToDictionaryAsync(p => p.Id, p => p.VehicleId, cancellationToken);

    /// <summary>
    /// The plates and VINs that vehicles, a victim's or anybody's, are known by: to ask whether a report that has one shows it as a victim's,
    /// and for what a release copy withholds.
    /// </summary>
    /// <param name="shownTo">
    /// The agency somebody of which is shown where a number was found: a plate that another agency recorded and took off as an error is not
    /// among them, since the mark would confirm it (<see cref="VehiclePlate.IsVisibleTo"/>). Null counts every plate, to hide a vehicle by.
    /// </param>
    public static async Task<(IReadOnlySet<string> Plates, IReadOnlySet<string> Vins)> PlatesAndVinsOfAsync(
        IApplicationDbContext db, IReadOnlyList<Guid> vehicleIds, Guid? shownTo, CancellationToken cancellationToken)
    {
        var numbers = await NumbersOfAsync(db, vehicleIds, cancellationToken, shownTo);
        HashSet<string> Of(NumberKind kind) => numbers.Where(n => n.Kind == kind).Select(n => n.Number).ToHashSet(StringComparer.Ordinal);
        return (Of(NumberKind.Plate), Of(NumberKind.Vin));
    }

    private enum NumberKind { Plate, Vin, OwnerApplied }

    /// <summary>What the vehicles are recorded with now, and what the agency's reports and contacts copied or saw, which may differ.</summary>
    private static async Task<IReadOnlyList<(Guid VehicleId, NumberKind Kind, string Number)>> NumbersOfAsync(
        IApplicationDbContext db, IReadOnlyList<Guid> vehicleIds, CancellationToken cancellationToken, Guid? shownTo = null)
    {
        var numbers = new List<(Guid, NumberKind, string)>();
        if (vehicleIds.Count == 0)
            return numbers;
        void Add(Guid vehicleId, NumberKind kind, string? normal)
        {
            if (!string.IsNullOrEmpty(normal))
                numbers.Add((vehicleId, kind, normal));
        }

        var access = db.Access;
        foreach (var v in await db.Vehicles.AsNoTracking().ReadToDecide(access).Where(v => vehicleIds.Contains(v.Id))
                     .Select(v => new { v.Id, v.Vin, v.OwnerAppliedNumber }).ToListAsync(cancellationToken))
        {
            Add(v.Id, NumberKind.Vin, SeenVin(v.Vin));
            Add(v.Id, NumberKind.OwnerApplied, v.OwnerAppliedNumber);
        }
        var plates = db.VehiclePlates.AsNoTracking().Where(p => vehicleIds.Contains(p.VehicleId));
        if (shownTo is { } agencyId)
            plates = plates.Where(p => p.RemovedAtUtc == null || p.RecordedByAgencyId == agencyId);
        foreach (var p in await plates
                     .Select(p => new { p.VehicleId, p.Number }).ToListAsync(cancellationToken))
            Add(p.VehicleId, NumberKind.Plate, SeenPlate(p.Number));
        foreach (var i in await db.VehicleInvolvements.AsNoTracking().ReadToDecide(access)
                     .Where(i => vehicleIds.Contains(i.VehicleId) && i.Snapshot != null)
                     .Select(i => new { i.VehicleId, i.Snapshot!.PlateNumber, i.Snapshot.Vin, i.Snapshot.OwnerAppliedNumber })
                     .ToListAsync(cancellationToken))
        {
            Add(i.VehicleId, NumberKind.Plate, SeenPlate(i.PlateNumber));
            Add(i.VehicleId, NumberKind.Vin, SeenVin(i.Vin));
            Add(i.VehicleId, NumberKind.OwnerApplied, i.OwnerAppliedNumber);
        }
        foreach (var line in await db.FieldContacts.AsNoTracking().ReadToDecide(access)
                     .SelectMany(c => c.Vehicles)
                     .Where(v => v.VehicleId != null && vehicleIds.Contains(v.VehicleId.Value))
                     .Select(v => new { v.VehicleId, v.PlateNumber, Vin = v.Snapshot == null ? null : v.Snapshot.Vin })
                     .ToListAsync(cancellationToken))
        {
            Add(line.VehicleId!.Value, NumberKind.Plate, SeenPlate(line.PlateNumber));
            Add(line.VehicleId.Value, NumberKind.Vin, SeenVin(line.Vin));
        }
        return numbers;
    }
}
