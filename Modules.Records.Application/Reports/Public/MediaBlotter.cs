using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Outputs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Reports.Public;

/// <summary>
/// The elements a media blotter row may print (roadmap 1.21, D38), as 1.19 D10 builds a release copy: nothing outside this
/// list reaches the blotter, because <see cref="BlotterPrintedRow"/> holds these and nothing else, and the PDF prints only
/// that row. A test pins the row's properties to this list, so adding one is a decision in this file.
/// </summary>
public static class BlotterElements
{
    /// <summary>"Incident" or "Arrest".</summary>
    public const string Kind = nameof(BlotterPrintedRow.Kind);

    /// <summary>The incident number, on a full incident row only: a reporter quotes it to ask for the basic information (1.19).</summary>
    public const string Number = nameof(BlotterPrintedRow.Number);

    /// <summary>When it occurred (an arrest: when it was made), at <c>BlotterTimePrecision</c>; a reduced row, the date alone.</summary>
    public const string When = nameof(BlotterPrintedRow.When);

    /// <summary>
    /// Each Group A offense as its FBI offense name, with "attempted"; an arrest's most serious charge and level (D8): the charge
    /// by its NIBRS offense name (or, by the agency's choice, its catalog description), and by the agency's neutral label where
    /// its category can reveal family violence or a child, or its NIBRS offense is not settled (<see cref="BlotterChargeNames"/>).
    /// </summary>
    public const string What = nameof(BlotterPrintedRow.What);

    /// <summary>
    /// The location masked (D42); the area alone for a crime against a person; none for an arrest unless every charge is
    /// against property or society and its charge is not given by the neutral label.
    /// </summary>
    public const string Where = nameof(BlotterPrintedRow.Where);

    /// <summary>An incident's status, Open or Closed only: clearance is never printed (D38).</summary>
    public const string Status = nameof(BlotterPrintedRow.Status);

    /// <summary>An arrest's linked incident number, where that incident has a full row on the same blotter.</summary>
    public const string LinkedIncident = nameof(BlotterPrintedRow.LinkedIncident);

    public static readonly IReadOnlyList<string> All = [Kind, Number, When, What, Where, Status, LinkedIncident];

    /// <summary>Never on a blotter (D38): a name, an age, a sex, a race, a date of birth, an identifier, free text, a description or a narrative.</summary>
    public const string NeverPrinted = "A name, age, sex, race, date of birth, identifier, free text, description or narrative.";
}

/// <summary>
/// How the media blotter names an arrest's charge: by its NIBRS offense name by default (the owner's ruling of 6 December,
/// <see cref="NibrsName"/>), and by the agency's neutral label (<c>BlotterNeutralChargeLabel</c>) instead of any name
/// (the owner's ruling of 4 December; spec 1.21, D38) for the offense categories that can reveal family
/// violence or a child (those D39 reduces a row for family violence in, D5, and those named for a family or a child). So a
/// description such as "ASSAULT CAUSES BODILY INJURY FAMILY
/// MEMBER" or "INJ CHILD/ELDERLY/DISABLED" never says what the records' own data does not (an arrest linked to no incident, or
/// to one whose victim segment or relationships were never filled in). The rule is by category, never by the wording of a
/// description: every charge of a category prints the same label, so the label says nothing about one arrest that the
/// category does not.
/// </summary>
internal static class BlotterChargeNames
{
    /// <summary>
    /// The categories named for a family or a child besides the crimes against a person and robbery: nonviolent family offenses
    /// (90F: neglect, abandonment, endangerment and nonsupport of a family member or a child, and in Texas a protective order's
    /// violation) and pornography (370, which holds child pornography).
    /// </summary>
    public static readonly IReadOnlySet<string> FamilyOrChildCategories = new HashSet<string>(StringComparer.Ordinal) { "90F", "370" };

    /// <summary>
    /// Whether a charge prints the neutral label: its own crime-against value is a person; or any NIBRS code it maps to (the
    /// code on its fact, its catalog code, or any candidate the catalog lists, as D39(b) reads a charge mapped to several) is
    /// a crime against a person or a robbery (the categories family violence is decided for, D5, which hold every fixed
    /// sensitive code), or one of <see cref="FamilyOrChildCategories"/>; or none of its own codes is a NIBRS offense, so its
    /// category is not known (failing closed). The arrest's NIBRS arrest offense (DE 45) can only add a labelled category:
    /// it never supplies the category of a charge that has none.
    /// </summary>
    public static bool UsesNeutralLabel(IEnumerable<string?> codes, string? crimeAgainst, string? arrestOffense = null)
    {
        if (string.Equals(crimeAgainst?.Trim(), "Person", StringComparison.OrdinalIgnoreCase))
            return true;
        var known = Known(codes);
        return known.Count == 0 || known.Any(Labelled) || Known([arrestOffense]).Any(Labelled);
    }

    /// <summary>
    /// The FBI's name for a charge's NIBRS offense (the owner's ruling of 6 December, ruling 2), as the blotter names an
    /// incident's offenses: its own code; else the arrest's NIBRS arrest offense (DE 45) when the catalog lists it among the
    /// charge's codes; else the one offense its listed codes name. Null when none of these settles one offense (a charge the
    /// catalog maps to several, none of them the arrest's): the row then prints the neutral label, failing closed, since the
    /// catalog's description is what the ruling replaces.
    /// </summary>
    public static string? NibrsName(string? ownCode, IEnumerable<string?> listedCodes, string? arrestOffense)
    {
        if (Known([ownCode]) is [var own])
            return NibrsOffenses.Find(own)!.Name;
        var listed = Known(listedCodes).Distinct(StringComparer.Ordinal).ToList();
        if (Known([arrestOffense]) is [var offense] && listed.Contains(offense, StringComparer.Ordinal))
            return NibrsOffenses.Find(offense)!.Name;
        return listed is [var only] ? NibrsOffenses.Find(only)!.Name : null;
    }

    private static List<string> Known(IEnumerable<string?> codes) =>
        codes.OfType<string>().Select(c => c.Trim().ToUpperInvariant()).Where(c => NibrsOffenses.Find(c) is not null).ToList();

    private static bool Labelled(string code) => NibrsOffenseGroups.IsPersonCrimeOrRobbery(code) || FamilyOrChildCategories.Contains(code);
}

/// <summary>A blotter built for one date: the rows, what was left out under D39(a), and the records on it.</summary>
/// <param name="LeftOut">Records left out under D39(a) (a juvenile, a Sensitive record): counted for the preparer only.</param>
/// <param name="UndecidedHeld">Held rows neither confirmed nor left out (D39(c)).</param>
internal sealed record BlotterBuild(BlotterContent Content, int LeftOut, int UndecidedHeld)
{
    /// <summary>Every record on the blotter as its preparer or issuer sees it, held rows included (D40's List).</summary>
    public IReadOnlyList<AuditSubject> Shown => Content.Rows.Select(r => AuditSubject.ById(r.RecordType, r.RecordId)).Distinct().ToList();

    /// <summary>The records the blotter prints, which an issue stores and names (D40).</summary>
    public IReadOnlyList<(string RecordType, Guid RecordId)> Printed =>
        Content.Rows.Where(r => r.Prints).Select(r => (r.RecordType, r.RecordId)).Distinct().ToList();

    /// <summary>The persons and rows a decision may name: every person held on a row, and every held row.</summary>
    public IReadOnlySet<string> AgeKeys => Content.Rows.SelectMany(r => r.HeldPeople).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);

    public IReadOnlySet<string> HeldRowKeys => Content.Rows
        .Where(r => r.Treatment is BlotterTreatment.Held or BlotterTreatment.LeftOut).Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
}

/// <summary>
/// Builds the media blotter for one agency-local date (roadmap 1.21, D37 to D39, D42): incidents approved that date with a
/// Group A offense that is not unfounded, and custodial arrests made that date, read through the preparer's own visibility.
/// <list type="bullet">
/// <item>A record whose restriction the public rules drop (Sealed, Internal, any not yet classified), or an arrest linked to
/// such an incident, never enters, and is not counted.</item>
/// <item>(a) A record concerning a juvenile offender, arrestee or cited person, or restricted Juvenile or Sensitive, is left
/// out and counted for the preparer.</item>
/// <item>(b) A row is reduced to its crime-against groups and its date when it, or for an arrest any incident it is linked to
/// whatever that incident's state, has a sensitive offense or charge (unfounded ones included), family violence, a bias
/// motivation, or a protected person (a child in a role other than an offender's, or a victim pseudonym).</item>
/// <item>(c) A row concerning a person whose age is unknown is held until its preparer confirms that person was not under
/// the age at the time, or leaves the row out; a row whose protections cannot be read is held until it is left out.</item>
/// </list>
/// Each protection is decided by 1.19's rules (<see cref="ReleaseProtections"/>), read to decide whatever the preparer can
/// read. The rows print only the elements of <see cref="BlotterElements"/>.
/// </summary>
internal static class MediaBlotter
{
    /// <summary>The reads a blotter needs (D37): incidents, arrests and locations.</summary>
    public static readonly IReadOnlyList<string> Reads = [Permissions.IncidentRead, Permissions.ArrestRead, Permissions.LocationRead];

    private const string IncidentType = AuditSubjects.Incident;
    private const string ArrestType = AuditSubjects.Arrest;

    public static async Task<BlotterBuild> BuildAsync(
        IApplicationDbContext db, ReportPrinter printer, ReportSettings settings, IReadOnlySet<string> reads, DateOnly date,
        IReadOnlySet<string> confirmedAges, IReadOnlySet<string> leftOutRows, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var agencyId = access.AgencyId;
        var day = date.DayNumber;
        var sensitive = settings.SensitiveOffenses;
        var areas = await PublicAreas.ReadAsync(db, settings, cancellationToken);

        // ---- Candidates, through the preparer's own visibility (D37) ----
        var incidents = await IncidentCandidatesAsync(
            db, areas, db.IncidentFacts.AsNoTracking().WhereVisibleTo(db, access).Where(f => f.AgencyId == agencyId && f.ApprovedDay == day),
            cancellationToken);
        var incidentIds = incidents.Select(i => i.IncidentId).ToList();
        var offenses = await OffensesAsync(db, incidentIds, cancellationToken);

        var withArrests = reads.Contains(Permissions.ArrestRead);
        var arrests = withArrests
            ? await db.ArrestFacts.AsNoTracking().WhereArrestVisibleTo(db, access)
                .Where(f => f.AgencyId == agencyId && f.ArrestDay == day
                            // Custodial arrests (D38): not a summons or citation, and not one another agency reports (DE 43).
                            && (f.ArrestType == null || (f.ArrestType != NibrsCodes.SummonedOrCited && f.ArrestType != NibrsArrestTypes.OtherAgency)))
                .Select(f => new { f.ArrestId, f.ArrestDate, f.ArrestHour, f.MostSeriousChargeId, f.MostSeriousLevel, f.AreaZip, f.HundredBlock })
                .ToListAsync(cancellationToken)
            : [];
        var arrestIds = arrests.Select(a => a.ArrestId).ToList();
        var arrestArea = await areas.OfAsync(db, arrestIds, cancellationToken);
        var charges = (await db.ArrestChargeFacts.AsNoTracking()
                .Where(f => arrestIds.Contains(f.ArrestId))
                .Select(f => new { f.ArrestId, f.ChargeId, f.NibrsCode, f.CrimeAgainst })
                .ToListAsync(cancellationToken))
            .ToLookup(f => f.ArrestId);
        // Every NIBRS code a charge may map to: a Texas DPS row mapped to several ("11A, 11B, 11C" for a sexual assault) has
        // none of its own on the fact, and is sensitive when any of them is (D39(b)). Its own code is kept apart, for its name.
        var chargeMappings = charges.SelectMany(g => g).Select(c => c.ChargeId).Distinct().ToList() is { Count: > 0 } everyCharge
            ? (await db.Charges.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
                    .Where(c => everyCharge.Contains(c.Id))
                    .Select(c => new { c.Id, c.UcrCode, c.NibrsCandidateCodes })
                    .ToListAsync(cancellationToken))
                .ToDictionary(c => c.Id, c => (Own: c.UcrCode, Listed: (IReadOnlyList<string>)(c.NibrsCandidateCodes ?? "")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
            : new Dictionary<Guid, (string Own, IReadOnlyList<string> Listed)>();
        var chargeCodes = chargeMappings.ToDictionary(m => m.Key,
            m => (IReadOnlyList<string>)m.Value.Listed.Prepend(m.Value.Own).Where(code => code.Length > 0).ToList());
        var chargeIds = arrests.Select(a => a.MostSeriousChargeId).OfType<Guid>().Distinct().ToList();
        var chargeNames = chargeIds.Count == 0
            ? new Dictionary<Guid, (string Name, OffenseLevel? Level)>()
            : (await db.Charges.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
                    .Where(c => chargeIds.Contains(c.Id))
                    .Select(c => new { c.Id, c.OffenseName, c.OffenseLevel })
                    .ToListAsync(cancellationToken))
                .ToDictionary(c => c.Id, c => (Name: c.OffenseName, Level: c.OffenseLevel));

        // The incidents each arrest is linked to, read to decide whatever their state (D39): a draft included.
        var links = arrestIds.Count == 0
            ? []
            : await db.IncidentArrestLinks.AsNoTracking().Where(l => arrestIds.Contains(l.ArrestId))
                .Select(l => new { l.ArrestId, l.IncidentId })
                .ToListAsync(cancellationToken);
        var primaries = arrestIds.Count == 0
            ? []
            : await db.Arrests.AsNoTracking().ReadToDecide(access)
                .Where(a => arrestIds.Contains(a.Id) && a.PrimaryIncidentId != null)
                .Select(a => new { ArrestId = a.Id, IncidentId = a.PrimaryIncidentId!.Value })
                .ToListAsync(cancellationToken);
        var linkedOf = links.Concat(primaries).GroupBy(l => l.ArrestId)
            .ToDictionary(g => g.Key, g => g.Select(l => l.IncidentId).Distinct().ToList());

        // ---- Restrictions (D37's allow-list), the incidents' own facts, and the protections, all read to decide ----
        var everyIncident = incidentIds.Concat(linkedOf.Values.SelectMany(v => v)).Distinct().ToList();
        var decide = await IncidentRules.LoadAsync(db, printer, settings, everyIncident, arrestIds, cancellationToken);
        var restricted = decide.Restricted;
        var incidentFacts = decide.Facts;
        var juvenileBySegment = decide.JuvenileBySegment;

        var rows = new List<(BlotterRowContent Row, (int Order, DateOnly Date, int Hour, string Tie) Sort)>();
        var leftOut = 0;
        var fullIncidentNumbers = new Dictionary<Guid, string>();

        foreach (var i in incidents)
        {
            var decided = await DecideIncidentAsync(i, offenses[i.IncidentId].ToList(), decide, settings, confirmedAges, leftOutRows);
            if (decided is not { } row)
                continue; // never shown, counted, or counted as left out (D37)
            if (row.Row is null)
            {
                leftOut++;
                continue;
            }
            if (row.Row.Treatment == BlotterTreatment.Full)
                fullIncidentNumbers[i.IncidentId] = row.Row.Printed.Number!;
            rows.Add((row.Row, row.Sort));
        }

        // Each arrest's number, and what its NIBRS arrestee segment says: the offense (DE 45) and the age (DE 47).
        var arrestDetails = arrestIds.Count == 0
            ? new Dictionary<Guid, (string Number, string? Offense, string? Age)>()
            : (await db.Arrests.AsNoTracking().ReadToDecide(access).Where(a => arrestIds.Contains(a.Id))
                    .Select(a => new { a.Id, a.ArrestNum, a.NibrsArrestOffenseCode, a.NibrsAge })
                    .ToListAsync(cancellationToken))
                .ToDictionary(a => a.Id, a => (Number: a.ArrestNum, Offense: a.NibrsArrestOffenseCode, Age: a.NibrsAge));
        var arrestNumbers = arrestDetails.ToDictionary(a => a.Key, a => a.Value.Number);

        foreach (var a in arrests)
        {
            var linked = linkedOf.GetValueOrDefault(a.ArrestId) ?? [];
            var rules = linked.Select(id => restricted.GetValueOrDefault(id)).Prepend(restricted.GetValueOrDefault(a.ArrestId))
                .Select(PublicOutputRestrictions.ForBlotter).ToList();
            // A record the public rules drop, or an arrest of an incident they drop, never enters (D37).
            if (rules.Contains(BlotterRestrictionRule.Drop))
                continue;
            if (rules.Contains(BlotterRestrictionRule.LeaveOut))
            {
                leftOut++;
                continue;
            }

            // The protections of every incident it is linked to (which cover the arrest's own people as a linked arrest's),
            // or, linked to none, of the arrest itself.
            var ps = new List<ReleaseProtections?>();
            if (linked.Count == 0)
                ps.Add(await TryAsync(() => ReleaseProtections.LoadForArrestAsync(db, a.ArrestId, printer, cancellationToken)));
            foreach (var incidentId in linked)
                ps.Add(await decide.ProtectionsAsync(incidentId));
            var segment = arrestDetails.GetValueOrDefault(a.ArrestId);
            // A juvenile arrestee (D39(a)), by the people on the record or by the age its NIBRS arrestee segment gives.
            if (ps.Any(p => p?.Refusal == ReleaseRefusals.Juvenile) || ExportJuveniles.ReportedAgeUnder(segment.Age, printer.AdultCriminalAge)
                || linked.Any(juvenileBySegment.Contains))
            {
                leftOut++;
                continue;
            }

            var arrestCharges = charges[a.ArrestId].ToList();
            var reduced = arrestCharges.Any(c => (c.NibrsCode is { } code && sensitive.Contains(code))
                                                 || chargeCodes.GetValueOrDefault(c.ChargeId)?.Any(sensitive.Contains) == true)
                          || (segment.Offense is { } offense && sensitive.Contains(offense))
                          || linked.Any(id => incidentFacts.GetValueOrDefault(id) is not { } f || f.Reduces)
                          || ps.Any(p => p is null || p.HasChildOrPseudonym);
            var key = $"arrest.{a.ArrestId}";
            string name = "Charge not recorded";
            string? level = a.MostSeriousLevel;
            var labelled = false;
            if (a.MostSeriousChargeId is { } chargeId && chargeNames.TryGetValue(chargeId, out var charge))
            {
                // The owner's ruling of 4 December: a charge whose category can reveal family violence or a child is named by
                // the agency's neutral label, never its catalog description; its level still prints. The arrest's own NIBRS
                // arrest offense (DE 45) can add such a category, as D39(b) reads it for this arrest.
                var fact = arrestCharges.FirstOrDefault(c => c.ChargeId == chargeId);
                var codes = (chargeCodes.GetValueOrDefault(chargeId) ?? []).Append(fact?.NibrsCode);
                labelled = BlotterChargeNames.UsesNeutralLabel(codes, fact?.CrimeAgainst, segment.Offense);
                // The owner's ruling of 6 December: by default, outside the labelled categories, the charge is named as the FBI
                // names its NIBRS offense, never by the catalog's description; a charge whose offense is not settled is labelled.
                string? described = charge.Name;
                if (!labelled && settings.BlotterChargeWording != ReportSettingValues.CatalogDescription)
                {
                    var mapping = chargeMappings.GetValueOrDefault(chargeId);
                    described = BlotterChargeNames.NibrsName(fact?.NibrsCode ?? mapping.Own, mapping.Listed ?? [], segment.Offense);
                    labelled = described is null;
                }
                name = labelled ? settings.BlotterNeutralChargeLabel : described!;
                level = charge.Level is { } l ? l.Label() : a.MostSeriousLevel;
            }
            // D38: the arrest location only when every charge is against property or society (an assault's is often the
            // victim's home), and never for an arrest with no charge whose kind is known; nor for an arrest linked to an
            // incident with an offense against a person, whose place the incident's row gives only by area. Never for a
            // charge given by the neutral label either: the few labelled categories that are not against a person
            // (pornography, robbery, a family offense) would otherwise be told apart from the rest by their place.
            var placeShown = !labelled && arrestCharges.Count > 0 && arrestCharges.All(c => c.CrimeAgainst is "Property" or "Society")
                             && linked.All(id => incidentFacts.GetValueOrDefault(id) is { PersonCrime: false });
            var printed = reduced
                ? new BlotterPrintedRow(ArrestType, null, DateText(a.ArrestDate, false), Groups(arrestCharges.Select(c => c.CrimeAgainst)), null, null, null)
                : new BlotterPrintedRow(ArrestType, null, WhenText(a.ArrestDate, a.ArrestHour, false, settings.BlotterTimePrecision),
                    level is { Length: > 0 } ? $"{name}, {level}" : name,
                    placeShown ? Masked(a.HundredBlock, arrestArea(a.ArrestId, a.AreaZip) is { } area ? areas.Label(area) : null, settings.PublicLocationPrecision) : null,
                    null,
                    linked.Select(id => fullIncidentNumbers.GetValueOrDefault(id)).OfType<string>().Order(StringComparer.Ordinal).FirstOrDefault());
            var (treatment, held) = Treat(key, ps, reduced, confirmedAges, leftOutRows);
            rows.Add((new BlotterRowContent(key, ArrestType, a.ArrestId, arrestNumbers.GetValueOrDefault(a.ArrestId) ?? "", treatment, held,
                    ps.Any(CannotBeRead), printed),
                (1, a.ArrestDate, reduced ? 99 : a.ArrestHour ?? 24, reduced ? a.ArrestId.ToString("N") : arrestNumbers.GetValueOrDefault(a.ArrestId) ?? "")));
        }

        // Incidents, then arrests; each by time, a reduced row after the others of its date and in no order that tells its
        // time (D39(b): no time).
        var ordered = rows.OrderBy(r => r.Sort.Order).ThenBy(r => r.Sort.Date).ThenBy(r => r.Sort.Hour)
            .ThenBy(r => r.Sort.Tie, StringComparer.Ordinal).Select(r => r.Row).ToList();
        var content = new BlotterContent(date, ordered, settings.BlotterMarking?.Trim() ?? "", Notes(date, settings, areas));
        return new BlotterBuild(content, leftOut, ordered.Count(r => r.Treatment == BlotterTreatment.Held));
    }

    /// <summary>An incident the blotter may carry, from its facts: what its row prints when it prints in full.</summary>
    /// <param name="Area">Its area as the row prints it (<see cref="PublicAreas"/>); null for one in none.</param>
    private sealed record IncidentCandidate(
        Guid IncidentId, string Status, DateOnly OccurredDate, int? OccurredHour, bool OccurredEstimated, string? Area, string? HundredBlock,
        int ApprovedDay);

    /// <summary>One offense of an incident, from its facts.</summary>
    private sealed record OffenseRow(Guid IncidentId, string OffenseCode, bool Attempted, bool Unfounded, string? CrimeAgainst);

    /// <summary>The incidents of <paramref name="facts"/> with a Group A offense that is not unfounded: none other is on a blotter (D38).</summary>
    private static async Task<List<IncidentCandidate>> IncidentCandidatesAsync(
        IApplicationDbContext db, PublicAreas areas, IQueryable<IncidentFact> facts, CancellationToken cancellationToken)
    {
        var candidates = await facts.Where(f => f.HasGroupAOffense)
            .Select(f => new IncidentCandidate(f.IncidentId, f.Status, f.OccurredDate, f.OccurredHour, f.OccurredEstimated, f.AreaZip, f.HundredBlock,
                f.ApprovedDay))
            .ToListAsync(cancellationToken);
        var areaOf = await areas.OfAsync(db, candidates.ConvertAll(c => c.IncidentId), cancellationToken);
        return candidates.ConvertAll(c => c with { Area = areaOf(c.IncidentId, c.Area) is { } area ? areas.Label(area) : null });
    }

    private static async Task<ILookup<Guid, OffenseRow>> OffensesAsync(IApplicationDbContext db, IReadOnlyList<Guid> incidentIds, CancellationToken cancellationToken) =>
        incidentIds.Count == 0
            ? Array.Empty<OffenseRow>().ToLookup(o => o.IncidentId)
            : (await db.OffenseFacts.AsNoTracking()
                    .Where(f => incidentIds.Contains(f.IncidentId))
                    .Select(f => new OffenseRow(f.IncidentId, f.OffenseCode, f.Attempted, f.Unfounded, f.CrimeAgainst))
                    .ToListAsync(cancellationToken))
                .ToLookup(f => f.IncidentId);

    /// <summary>
    /// What the blotter decides an incident's row by (D37, D39), read to decide whatever the preparer can open: each record's
    /// restriction flags, the incident's own facts, the juvenile ages its linked arrests and citations report, and its
    /// protections (1.19's rules), loaded once per incident.
    /// </summary>
    private sealed class IncidentRules
    {
        private readonly IApplicationDbContext _db;
        private readonly ReportPrinter _printer;
        private readonly CancellationToken _cancellationToken;
        private readonly Dictionary<Guid, ReleaseProtections?> _protections = [];

        private IncidentRules(IApplicationDbContext db, ReportPrinter printer, CancellationToken cancellationToken)
        {
            _db = db;
            _printer = printer;
            _cancellationToken = cancellationToken;
        }

        /// <summary>Each record's restriction flags (incidents and the other records asked for), never shown.</summary>
        public IReadOnlyDictionary<Guid, int> Restricted { get; private set; } = new Dictionary<Guid, int>();

        public IReadOnlyDictionary<Guid, IncidentPublicFacts> Facts { get; private set; } = new Dictionary<Guid, IncidentPublicFacts>();

        /// <summary>The incidents a linked arrest's or citation's NIBRS segment gives a juvenile's age (D39(a)).</summary>
        public IReadOnlySet<Guid> JuvenileBySegment { get; private set; } = new HashSet<Guid>();

        public static async Task<IncidentRules> LoadAsync(
            IApplicationDbContext db, ReportPrinter printer, ReportSettings settings, IReadOnlyList<Guid> incidentIds,
            IReadOnlyList<Guid> otherRecordIds, CancellationToken cancellationToken)
        {
            var access = db.Access;
            var childAge = Math.Max(printer.State.ChildVictimAge, printer.AdultCriminalAge);
            return new IncidentRules(db, printer, cancellationToken)
            {
                Restricted = await RestrictionsAsync(db, incidentIds.Concat(otherRecordIds).ToList(), cancellationToken),
                Facts = await IncidentFactsAsync(db, access, incidentIds, settings.SensitiveOffenses, printer.State, childAge, cancellationToken),
                JuvenileBySegment = await JuvenileBySegmentAsync(db, access, incidentIds, printer.AdultCriminalAge, cancellationToken),
            };
        }

        /// <summary>The incident's protections, or null when they cannot be read (fails closed: held until left out).</summary>
        public async Task<ReleaseProtections?> ProtectionsAsync(Guid incidentId)
        {
            if (!_protections.TryGetValue(incidentId, out var p))
                // The blotter prints no text that somebody typed, so it needs no plate, VIN or officer's name to look for.
                _protections[incidentId] = p = await TryAsync(() => ReleaseProtections.LoadAsync(_db, incidentId, _printer, writers: null, _cancellationToken));
            return p;
        }
    }

    /// <summary>
    /// Where a full incident row prints its place (D38, D42): only the area when any offense is a crime against a person
    /// (an unfounded one counts too, failing closed, as D39(b) counts an unfounded sensitive offense); else the hundred block,
    /// or the area at the agency's precision or where there is no street. Null when neither is known: the row prints no place.
    /// </summary>
    private static string? IncidentPlace(IncidentCandidate i, IReadOnlyList<OffenseRow> offenses, ReportSettings settings) =>
        offenses.Any(o => o.CrimeAgainst == "Person") ? i.Area : Masked(i.HundredBlock, i.Area, settings.PublicLocationPrecision);

    /// <summary>
    /// The blotter's decision for one incident: null when the public rules drop it (never shown, counted, or counted as left
    /// out, D37); a null row when it is left out under D39(a), counted for the preparer; else its row, with the order it sorts in.
    /// </summary>
    private static async Task<(BlotterRowContent? Row, (int Order, DateOnly Date, int Hour, string Tie) Sort)?> DecideIncidentAsync(
        IncidentCandidate i, IReadOnlyList<OffenseRow> offenses, IncidentRules rules, ReportSettings settings,
        IReadOnlySet<string> confirmedAges, IReadOnlySet<string> leftOutRows)
    {
        switch (PublicOutputRestrictions.ForBlotter(rules.Restricted.GetValueOrDefault(i.IncidentId)))
        {
            case BlotterRestrictionRule.Drop:
                return null;
            case BlotterRestrictionRule.LeaveOut:
                return (null, default);
        }
        var facts = rules.Facts.GetValueOrDefault(i.IncidentId);
        var p = await rules.ProtectionsAsync(i.IncidentId);
        // A juvenile offender, arrestee or cited person (D39(a)): by the people on the record, or by the age the NIBRS
        // segment of an arrest or citation linked to it gives.
        if (p?.Refusal == ReleaseRefusals.Juvenile || rules.JuvenileBySegment.Contains(i.IncidentId))
            return (null, default);

        var counted = offenses.Where(o => !o.Unfounded && IsGroupA(o.OffenseCode)).OrderBy(o => o.OffenseCode, StringComparer.Ordinal).ToList();
        var reduced = facts is null || facts.Reduces || p is null || p.HasChildOrPseudonym;
        var key = $"incident.{i.IncidentId}";
        var printed = reduced
            ? new BlotterPrintedRow(IncidentType, null, DateText(i.OccurredDate, i.OccurredEstimated),
                Groups(counted.Select(o => o.CrimeAgainst)), null, null, null)
            : new BlotterPrintedRow(IncidentType, facts!.Number,
                WhenText(i.OccurredDate, i.OccurredEstimated ? null : i.OccurredHour, i.OccurredEstimated, settings.BlotterTimePrecision),
                string.Join("; ", counted.Select(o => OffenseName(o.OffenseCode) + (o.Attempted ? " (attempted)" : ""))),
                IncidentPlace(i, offenses, settings),
                StatusText(i.Status), null);
        var (treatment, held) = Treat(key, [p], reduced, confirmedAges, leftOutRows);
        return (new BlotterRowContent(key, IncidentType, i.IncidentId, facts?.Number ?? "", treatment, held, CannotBeRead(p), printed),
            (0, i.OccurredDate, reduced ? 99 : i.OccurredHour ?? 24, reduced ? i.IncidentId.ToString("N") : facts!.Number));
    }

    /// <summary>
    /// The incidents of <paramref name="incidentIds"/> the media blotter places (the owner's ruling of 6 December, ruling 1),
    /// so the area table of public statistics counts no incident the blotters leave out, drop, reduce or print without a place:
    /// <list type="bullet">
    /// <item>where a blotter was issued for the day the incident first left Draft, as the blotter in force for that day (the
    /// last issued, a correction included) printed it: placed when it printed its row in full with a place, and not
    /// otherwise, whatever the rules say of it today. So a
    /// protection the incident gains later (a sealing, a linked juvenile arrest) never moves it out of a later table, which
    /// would tie the issued row to that protection; nor does one it loses move it in;</item>
    /// <item>for a day no blotter was issued for, as <see cref="BuildAsync"/> would print the row today. A row held for a person
    /// whose age is unknown counts as not placed, and so does one whose protections cannot be read (fails closed).</item>
    /// </list>
    /// Read to decide, whatever the preparer can open, as public statistics read (D37): the restrictions decide what the
    /// blotter's visibility would. Nothing here is shown.
    /// </summary>
    internal static async Task<IReadOnlySet<Guid>> PlacedIncidentsAsync(
        IApplicationDbContext db, ReportPrinter printer, ReportSettings settings, PublicAreas areas, IReadOnlyCollection<Guid> incidentIds,
        CancellationToken cancellationToken)
    {
        if (incidentIds.Count == 0)
            return new HashSet<Guid>();
        var agencyId = db.Access.AgencyId;
        var ids = incidentIds.Distinct().ToList();
        var incidents = await IncidentCandidatesAsync(
            db, areas, db.IncidentFacts.AsNoTracking().Where(f => f.AgencyId == agencyId && ids.Contains(f.IncidentId)), cancellationToken);
        var (issuedDays, placedWhenIssued) = await IssuedPlacementsAsync(db, incidents.Select(i => i.ApprovedDay).Distinct().ToList(), cancellationToken);
        var placed = incidents.Where(i => issuedDays.Contains(i.ApprovedDay) && placedWhenIssued.Contains(i.IncidentId)).Select(i => i.IncidentId).ToHashSet();
        incidents = incidents.Where(i => !issuedDays.Contains(i.ApprovedDay)).ToList();

        var candidateIds = incidents.Select(i => i.IncidentId).ToList();
        var offenses = await OffensesAsync(db, candidateIds, cancellationToken);
        var rules = await IncidentRules.LoadAsync(db, printer, settings, candidateIds, [], cancellationToken);
        var none = new HashSet<string>(StringComparer.Ordinal);

        foreach (var i in incidents)
        {
            var own = offenses[i.IncidentId].ToList();
            // Rows that cannot print in full with a place whatever their protections say, decided before those are loaded
            // (they are the costly read): dropped or left out by a restriction, a juvenile by a linked segment, reduced by the
            // incident's own facts, or with no place to print.
            if (PublicOutputRestrictions.ForBlotter(rules.Restricted.GetValueOrDefault(i.IncidentId)) is not null
                || rules.JuvenileBySegment.Contains(i.IncidentId)
                || rules.Facts.GetValueOrDefault(i.IncidentId) is not { Reduces: false }
                || IncidentPlace(i, own, settings) is null)
                continue;
            var decided = await DecideIncidentAsync(i, own, rules, settings, none, none);
            if (decided is { Row: { Treatment: BlotterTreatment.Full, Printed.Where: not null } })
                placed.Add(i.IncidentId);
        }
        return placed;
    }

    /// <summary>
    /// The days among <paramref name="approvedDays"/> a blotter was issued for, and the incidents the blotter in force for each
    /// of those days printed in full with a place: the last one issued, which a correction replaces (D40), by its stored
    /// content, which the issue checked against what it printed. So a correction that leaves an incident out takes it out of
    /// the area table too. Only this agency's, whatever the context's agency filter.
    /// </summary>
    private static async Task<(IReadOnlySet<int> Days, IReadOnlySet<Guid> Placed)> IssuedPlacementsAsync(
        IApplicationDbContext db, IReadOnlyList<int> approvedDays, CancellationToken cancellationToken)
    {
        var agencyId = db.Access.AgencyId;
        var dates = approvedDays.Select(DateOnly.FromDayNumber).ToList();
        var issued = dates.Count == 0
            ? []
            : await db.IssuedPublicOutputs.AsNoTracking()
                .Where(o => o.AgencyId == agencyId && o.Kind == PublicOutputs.MediaBlotter && o.BlotterDate != null && dates.Contains(o.BlotterDate.Value))
                .Select(o => new { Date = o.BlotterDate!.Value, o.PreparedOutputId, o.IssuedAtUtc })
                .ToListAsync(cancellationToken);
        var inForce = issued.GroupBy(o => o.Date)
            .Select(g => g.OrderByDescending(o => o.IssuedAtUtc).ThenByDescending(o => o.PreparedOutputId).First().PreparedOutputId)
            .ToList();
        var contents = inForce.Count == 0
            ? []
            : await db.PreparedPublicOutputs.AsNoTracking().Where(p => p.AgencyId == agencyId && inForce.Contains(p.Id))
                .Select(p => p.ContentJson).ToListAsync(cancellationToken);
        var placed = contents.Select(PublicOutputContent.Deserialize<BlotterContent>)
            .SelectMany(c => c.Rows)
            .Where(r => r.RecordType == IncidentType && r.Treatment == BlotterTreatment.Full && r.Printed.Where is not null)
            .Select(r => r.RecordId)
            .ToHashSet();
        return (issued.Select(o => o.Date.DayNumber).ToHashSet(), placed);
    }

    /// <summary>What a blotter says about itself: what it holds and how it is masked.</summary>
    internal static IReadOnlyList<string> Notes(DateOnly date, ReportSettings settings, PublicAreas areas)
    {
        var notes = new List<string>();
        var byNibrs = settings.BlotterChargeWording != ReportSettingValues.CatalogDescription;
        notes.Add($"Incidents whose reports were approved on {date.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture)} with at least one " +
                  "NIBRS Group A offense, and custodial arrests made that day. " +
                  (byNibrs ? "Offenses, and an arrest's charge, are named as the FBI names them." : "Offenses are named as the FBI names them."));
        notes.Add(settings.PublicLocationPrecision == ReportSettingValues.Area
            ? "Locations are given by area only."
            : "Locations are given to the hundred block, and only by area for a crime against a person.");
        // A ZIP code says itself what it is.
        if (areas.IsLayer)
            notes.Add(areas.Explained);
        notes.Add("Some entries give only the kind of crime and the date, to protect the people involved. No entry names a person.");
        // Which categories is the spec's, not the blotter's: naming them would narrow each labelled row to a rarer few.
        notes.Add(byNibrs
            ? $"An arrest may give its charge as \"{settings.BlotterNeutralChargeLabel}\", with its level, since a charge's name can " +
              "say who was involved, or where its offense is not settled."
            : $"An arrest may give its charge as \"{settings.BlotterNeutralChargeLabel}\", with its level, since a charge's name can " +
              "say who was involved.");
        return notes;
    }

    /// <summary>
    /// How a row is treated under D39(c), given the protections it was decided by (an arrest's: those of every incident it is
    /// linked to): held while a person's age is unknown and not confirmed, or while any protections could not be read.
    /// </summary>
    private static (BlotterTreatment, IReadOnlyList<BlotterHeldPerson>) Treat(
        string key, IReadOnlyList<ReleaseProtections?> protections, bool reduced, IReadOnlySet<string> confirmedAges, IReadOnlySet<string> leftOutRows)
    {
        var shown = reduced ? BlotterTreatment.Reduced : BlotterTreatment.Full;
        // Fails closed: a row whose protections could not be read is held until it is left out.
        if (protections.Any(CannotBeRead))
            return (leftOutRows.Contains(key) ? BlotterTreatment.LeftOut : BlotterTreatment.Held, []);
        var held = protections.SelectMany(p => p!.UnknownAges).DistinctBy(u => u.Key)
            .Select(u => new BlotterHeldPerson(u.Key, u.Label, confirmedAges.Contains(u.Key))).ToList();
        if (held.Count == 0)
            return (shown, held);
        if (leftOutRows.Contains(key))
            return (BlotterTreatment.LeftOut, held);
        return (held.All(h => h.Confirmed) ? shown : BlotterTreatment.Held, held);
    }

    /// <summary>
    /// True when the caller could not settle what protects the people: the protections could not be read, or an age waits on a record
    /// under an order of nondisclosure, or on a sealed one, that the caller may not see, and so is not told of (roadmap 1.20; 3.3 D25).
    /// </summary>
    private static bool CannotBeRead(ReleaseProtections? protections) => protections is null || protections.UnknownAges.Any(u => u.IsHidden);

    private static async Task<ReleaseProtections?> TryAsync(Func<Task<ReleaseProtections>> load)
    {
        try
        {
            return await load();
        }
        catch (InvalidOperationException)
        {
            return null; // fails closed: held until left out
        }
    }

    /// <summary>Each record's restriction flags, read to decide (never shown).</summary>
    private static async Task<IReadOnlyDictionary<Guid, int>> RestrictionsAsync(IApplicationDbContext db, IReadOnlyList<Guid> ids, CancellationToken cancellationToken) =>
        ids.Count == 0
            ? new Dictionary<Guid, int>()
            : await db.RestrictedRecords.AsNoTracking().Where(r => ids.Contains(r.RecordId))
                .ToDictionaryAsync(r => r.RecordId, r => r.Restrictions, cancellationToken);

    /// <summary>What reduces an incident's rows (D39(b)), from the incident itself, read to decide whatever its state.</summary>
    /// <param name="PersonCrime">Any offense against a person, unfounded ones included: its place is given only by area (D38).</param>
    /// <param name="ChildVictim">A victim whose NIBRS segment gives an age under the child age (a range by its youngest age),
    /// named or not: protected as 1.19 protects a child (D39(b)).</param>
    /// <param name="UnknownVictimAge">An individual victim with no name record whose segment gives no age: nobody can be
    /// confirmed "not under the age" (D39(c)), so the row is reduced, failing closed.</param>
    internal sealed record IncidentPublicFacts(
        string Number, bool Sensitive, bool FamilyViolence, bool Bias, bool PersonCrime, bool ChildVictim, bool UnknownVictimAge)
    {
        /// <summary>Whether the incident's rows, and those of every arrest linked to it, are reduced (D39(b)).</summary>
        public bool Reduces => Sensitive || FamilyViolence || Bias || ChildVictim || UnknownVictimAge;
    }

    private static async Task<IReadOnlyDictionary<Guid, IncidentPublicFacts>> IncidentFactsAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<Guid> ids, IReadOnlySet<string> sensitive, StateProfile state,
        int childAge, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
            return new Dictionary<Guid, IncidentPublicFacts>();
        var incidents = await db.Incidents.AsNoTracking().ReadToDecide(access).Where(i => ids.Contains(i.Id)).ToListAsync(cancellationToken);
        return incidents.ToDictionary(i => i.Id, i =>
        {
            var codes = i.Offenses.Select(o => o.OffenseCode).ToList();
            // D5: the Texas addendum's flag where the state has it, else the relationship rule; and, in every state, what the
            // incident's family violence section says or leaves open (post-MVP item 7).
            var familyViolence = ReducesBySection(i, state) || (state.HasTexasNibrsAddendum
                ? ReducesAsFamilyViolence(TexasFamilyViolence.Evaluate(i))
                : NibrsOffenseGroups.IsFamilyViolence(codes, i.Victims.SelectMany(v => v.RelationshipList).Select(r => r.Code)));
            return new IncidentPublicFacts(
                i.IncidentNum,
                codes.Any(sensitive.Contains), // unfounded ones included (D39(b))
                familyViolence,
                i.Offenses.Any(o => o.BiasMotivationCodes.Any(c => c is not "88" and not "99")),
                codes.Any(c => NibrsOffenseGroups.CrimeAgainstOf(c) == "Person"),
                i.Victims.Any(v => v.IsPerson && ExportJuveniles.ReportedAgeUnder(v.Age, childAge)),
                i.Victims.Any(v => v.VictimType == NibrsCodes.VictimIndividual && v.NameId is null && !HasAge(v.Age)));
        });
    }

    /// <summary>
    /// Whether the Texas family violence flag reduces a row (D39(b)): when it says yes, and, failing closed, while a victim's
    /// relationship (OK or CO) still waits for the officer to say whether it is family violence. The facts count only a yes (D5).
    /// </summary>
    internal static bool ReducesAsFamilyViolence(TexasFamilyViolenceIndicator indicator) => indicator.Effective == true || indicator.NeedsChoice;

    /// <summary>
    /// Whether the incident's family violence section reduces a row whatever the offense is: it says yes, or that it may be. A "no" that a
    /// relationship on the same report contradicts reduces too, in Texas, where that answer would otherwise turn the flag off: one of the two
    /// is wrong, and which is not for a public list to guess. The officer's own answer in the NIBRS section still settles it.
    /// </summary>
    internal static bool ReducesBySection(Incident incident, StateProfile state) =>
        FamilyViolenceAnswers.Concerns(incident.FamilyViolenceAnswer)
        || (state.HasTexasNibrsAddendum && incident is { FamilyViolenceAnswer: FamilyViolenceAnswers.No, TexasFamilyViolenceOverride: null }
            && TexasFamilyViolence.RelationshipMayBeFamily(incident));

    /// <summary>
    /// The incidents an arrest or citation linked to them (any day, read to decide) concerns a juvenile by its NIBRS segment's
    /// age (DE 47): an age, or a range whose youngest age, under the adult age. The people on the records are the protections'.
    /// </summary>
    private static async Task<HashSet<Guid>> JuvenileBySegmentAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<Guid> incidentIds, int adultAge, CancellationToken cancellationToken)
    {
        if (incidentIds.Count == 0)
            return [];
        var arrestLinks = await db.IncidentArrestLinks.AsNoTracking().Where(l => incidentIds.Contains(l.IncidentId))
            .Select(l => new { l.IncidentId, l.ArrestId }).ToListAsync(cancellationToken);
        var linkedArrests = arrestLinks.Select(l => l.ArrestId).Distinct().ToList();
        var arrests = await db.Arrests.AsNoTracking().ReadToDecide(access)
            .Where(a => linkedArrests.Contains(a.Id) || (a.PrimaryIncidentId != null && incidentIds.Contains(a.PrimaryIncidentId.Value)))
            .Select(a => new { a.Id, a.PrimaryIncidentId, a.NibrsAge })
            .ToListAsync(cancellationToken);
        var citationLinks = await db.IncidentCitationLinks.AsNoTracking().Where(l => incidentIds.Contains(l.IncidentId))
            .Select(l => new { l.IncidentId, l.CitationId }).ToListAsync(cancellationToken);
        var linkedCitations = citationLinks.Select(l => l.CitationId).Distinct().ToList();
        var citations = linkedCitations.Count == 0
            ? []
            : await db.Citations.AsNoTracking().ReadToDecide(access).Where(c => linkedCitations.Contains(c.Id))
                .Select(c => new { c.Id, c.NibrsAge }).ToListAsync(cancellationToken);

        // One held for a court order (roadmap 1.20, D29) decides nothing about the incident's row, as if it were not there.
        var standing = await db.NotHeldForCourtOrderAsync([.. arrests.Select(a => a.Id), .. citations.Select(c => c.Id)], cancellationToken);
        var juvenileArrests = arrests.Where(a => standing.Contains(a.Id) && ExportJuveniles.ReportedAgeUnder(a.NibrsAge, adultAge)).ToList();
        var juvenileCitations = citations.Where(c => standing.Contains(c.Id) && ExportJuveniles.ReportedAgeUnder(c.NibrsAge, adultAge)).Select(c => c.Id).ToHashSet();
        var juvenile = juvenileArrests.Select(a => a.PrimaryIncidentId).OfType<Guid>().ToHashSet();
        var arrestIds = juvenileArrests.Select(a => a.Id).ToHashSet();
        juvenile.UnionWith(arrestLinks.Where(l => arrestIds.Contains(l.ArrestId)).Select(l => l.IncidentId));
        juvenile.UnionWith(citationLinks.Where(l => juvenileCitations.Contains(l.CitationId)).Select(l => l.IncidentId));
        return juvenile;
    }

    /// <summary>Whether a NIBRS segment's age gives any age: not blank, not unknown ("00"), and readable.</summary>
    private static bool HasAge(string? reported) =>
        NibrsAge.TryParse(reported, allowInfantCodes: true, out var parsed, out _) && parsed is { IsUnknown: false };

    private static bool IsGroupA(string code) => NibrsOffenses.Find(code)?.Group == NibrsOffenseGroup.GroupA;

    private static string OffenseName(string code) => NibrsOffenses.Find(code)?.Name ?? code;

    /// <summary>"Crime against a person; crime against property", in that order; a charge of no known kind as "other offense".</summary>
    private static string Groups(IEnumerable<string?> crimeAgainst)
    {
        var groups = crimeAgainst.Select(c => c switch
        {
            "Person" => (0, "Crime against a person"),
            "Property" => (1, "Crime against property"),
            "Society" => (2, "Crime against society"),
            _ => (3, "Other offense"),
        }).Distinct().OrderBy(g => g.Item1).Select(g => g.Item2).ToList();
        return groups.Count == 0 ? "Other offense" : string.Join("; ", groups);
    }

    private static string DateText(DateOnly date, bool estimated) =>
        estimated ? "Date not known" : date.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);

    /// <summary>The date and the time at the agency's precision (D38): to the hour, a four-hour block, or the date alone.</summary>
    internal static string WhenText(DateOnly date, int? hour, bool estimated, string precision)
    {
        if (estimated)
            return "Date not known";
        var day = date.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);
        if (hour is not { } h || precision == ReportSettingValues.DateWithoutTime)
            return day;
        var (from, to) = precision == ReportSettingValues.ToFourHours ? (h / 4 * 4, h / 4 * 4 + 4) : (h, h + 1);
        return $"{day}, between {from:00}:00 and {to % 24:00}:00";
    }

    private static string? StatusText(string status) => status switch
    {
        nameof(RecordStatus.Open) => "Open",
        nameof(RecordStatus.Closed) or nameof(RecordStatus.Archived) => "Closed",
        _ => null,
    };

    /// <summary>The hundred block (D42), or the area where the agency gives only areas or there is no street.</summary>
    internal static string? Masked(string? hundredBlock, string? area, string precision) =>
        precision == ReportSettingValues.HundredBlock && !string.IsNullOrWhiteSpace(hundredBlock) ? hundredBlock : area;
}
