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
    /// Each Group A offense as its FBI offense name, with "attempted"; an arrest's most serious charge and level (D8), the charge
    /// named by the agency's neutral label where its category can reveal family violence or a child (<see cref="BlotterChargeNames"/>).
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
/// Which arrest charges the media blotter names by the agency's neutral label (<c>BlotterNeutralChargeLabel</c>) instead of
/// their catalog description (the owner's ruling of 4 December; spec 1.21, D38): the offense categories that can reveal family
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

        // ---- Candidates, through the preparer's own visibility (D37) ----
        var incidents = await db.IncidentFacts.AsNoTracking().WhereVisibleTo(db, access)
            .Where(f => f.AgencyId == agencyId && f.ApprovedDay == day && f.HasGroupAOffense)
            .Select(f => new
            {
                f.IncidentId, f.Status, f.OccurredDate, f.OccurredHour, f.OccurredEstimated, f.AreaZip, f.HundredBlock,
            })
            .ToListAsync(cancellationToken);
        var incidentIds = incidents.Select(i => i.IncidentId).ToList();
        var offenses = (await db.OffenseFacts.AsNoTracking()
                .Where(f => incidentIds.Contains(f.IncidentId))
                .Select(f => new { f.IncidentId, f.OffenseCode, f.Attempted, f.Unfounded, f.CrimeAgainst })
                .ToListAsync(cancellationToken))
            .ToLookup(f => f.IncidentId);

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
        var charges = (await db.ArrestChargeFacts.AsNoTracking()
                .Where(f => arrestIds.Contains(f.ArrestId))
                .Select(f => new { f.ArrestId, f.ChargeId, f.NibrsCode, f.CrimeAgainst })
                .ToListAsync(cancellationToken))
            .ToLookup(f => f.ArrestId);
        // Every NIBRS code a charge may map to: a Texas DPS row mapped to several ("11A, 11B, 11C" for a sexual assault) has
        // none of its own on the fact, and is sensitive when any of them is (D39(b)).
        var chargeCodes = charges.SelectMany(g => g).Select(c => c.ChargeId).Distinct().ToList() is { Count: > 0 } everyCharge
            ? (await db.Charges.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
                    .Where(c => everyCharge.Contains(c.Id))
                    .Select(c => new { c.Id, c.UcrCode, c.NibrsCandidateCodes })
                    .ToListAsync(cancellationToken))
                .ToDictionary(c => c.Id, c => (IReadOnlyList<string>)new[] { c.UcrCode }
                    .Concat((c.NibrsCandidateCodes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    .Where(code => code.Length > 0).ToList())
            : new Dictionary<Guid, IReadOnlyList<string>>();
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
        var restricted = await RestrictionsAsync(db, everyIncident.Concat(arrestIds).ToList(), cancellationToken);
        var childAge = Math.Max(printer.State.ChildVictimAge, printer.AdultCriminalAge);
        var incidentFacts = await IncidentFactsAsync(db, access, everyIncident, sensitive, printer.State, childAge, cancellationToken);
        var juvenileBySegment = await JuvenileBySegmentAsync(db, access, everyIncident, printer.AdultCriminalAge, cancellationToken);

        var protections = new Dictionary<Guid, ReleaseProtections?>();
        async Task<ReleaseProtections?> IncidentProtectionsAsync(Guid incidentId)
        {
            if (!protections.TryGetValue(incidentId, out var p))
                protections[incidentId] = p = await TryAsync(() => ReleaseProtections.LoadAsync(db, incidentId, printer, cancellationToken));
            return p;
        }

        var rows = new List<(BlotterRowContent Row, (int Order, DateOnly Date, int Hour, string Tie) Sort)>();
        var leftOut = 0;
        var fullIncidentNumbers = new Dictionary<Guid, string>();

        foreach (var i in incidents)
        {
            var flags = restricted.GetValueOrDefault(i.IncidentId);
            switch (PublicOutputRestrictions.ForBlotter(flags))
            {
                case BlotterRestrictionRule.Drop:
                    continue; // never shown, counted, or counted as left out (D37)
                case BlotterRestrictionRule.LeaveOut:
                    leftOut++;
                    continue;
            }
            var facts = incidentFacts.GetValueOrDefault(i.IncidentId);
            var p = await IncidentProtectionsAsync(i.IncidentId);
            // A juvenile offender, arrestee or cited person (D39(a)): by the people on the record, or by the age the NIBRS
            // segment of an arrest or citation linked to it gives.
            if (p?.Refusal == "release.juvenile" || juvenileBySegment.Contains(i.IncidentId))
            {
                leftOut++;
                continue;
            }

            var counted = offenses[i.IncidentId].Where(o => !o.Unfounded && IsGroupA(o.OffenseCode)).OrderBy(o => o.OffenseCode, StringComparer.Ordinal).ToList();
            var reduced = facts is null || facts.Reduces || p is null || p.HasChildOrPseudonym;
            // D38: only the area for a crime against a person; an unfounded one counts too, failing closed, as D39(b) counts
            // an unfounded sensitive offense.
            var personCrime = offenses[i.IncidentId].Any(o => o.CrimeAgainst == "Person");
            var key = $"incident.{i.IncidentId}";
            var printed = reduced
                ? new BlotterPrintedRow(IncidentType, null, DateText(i.OccurredDate, i.OccurredEstimated),
                    Groups(counted.Select(o => o.CrimeAgainst)), null, null, null)
                : new BlotterPrintedRow(IncidentType, facts!.Number,
                    WhenText(i.OccurredDate, i.OccurredEstimated ? null : i.OccurredHour, i.OccurredEstimated, settings.BlotterTimePrecision),
                    string.Join("; ", counted.Select(o => OffenseName(o.OffenseCode) + (o.Attempted ? " (attempted)" : ""))),
                    personCrime ? Area(i.AreaZip) : Masked(i.HundredBlock, i.AreaZip, settings.PublicLocationPrecision),
                    StatusText(i.Status), null);
            var (treatment, held) = Treat(key, [p], reduced, confirmedAges, leftOutRows);
            if (treatment == BlotterTreatment.Full)
                fullIncidentNumbers[i.IncidentId] = printed.Number!;
            rows.Add((new BlotterRowContent(key, IncidentType, i.IncidentId, facts?.Number ?? "", treatment, held, p is null, printed),
                (0, i.OccurredDate, reduced ? 99 : i.OccurredHour ?? 24, reduced ? i.IncidentId.ToString("N") : facts!.Number)));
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
                ps.Add(await IncidentProtectionsAsync(incidentId));
            var segment = arrestDetails.GetValueOrDefault(a.ArrestId);
            // A juvenile arrestee (D39(a)), by the people on the record or by the age its NIBRS arrestee segment gives.
            if (ps.Any(p => p?.Refusal == "release.juvenile") || ExportJuveniles.ReportedAgeUnder(segment.Age, printer.AdultCriminalAge)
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
                name = labelled ? settings.BlotterNeutralChargeLabel : charge.Name;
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
                    placeShown ? Masked(a.HundredBlock, a.AreaZip, settings.PublicLocationPrecision) : null,
                    null,
                    linked.Select(id => fullIncidentNumbers.GetValueOrDefault(id)).OfType<string>().Order(StringComparer.Ordinal).FirstOrDefault());
            var (treatment, held) = Treat(key, ps, reduced, confirmedAges, leftOutRows);
            rows.Add((new BlotterRowContent(key, ArrestType, a.ArrestId, arrestNumbers.GetValueOrDefault(a.ArrestId) ?? "", treatment, held,
                    ps.Any(p => p is null), printed),
                (1, a.ArrestDate, reduced ? 99 : a.ArrestHour ?? 24, reduced ? a.ArrestId.ToString("N") : arrestNumbers.GetValueOrDefault(a.ArrestId) ?? "")));
        }

        // Incidents, then arrests; each by time, a reduced row after the others of its date and in no order that tells its
        // time (D39(b): no time).
        var ordered = rows.OrderBy(r => r.Sort.Order).ThenBy(r => r.Sort.Date).ThenBy(r => r.Sort.Hour)
            .ThenBy(r => r.Sort.Tie, StringComparer.Ordinal).Select(r => r.Row).ToList();
        var content = new BlotterContent(date, ordered, settings.BlotterMarking?.Trim() ?? "", Notes(date, settings));
        return new BlotterBuild(content, leftOut, ordered.Count(r => r.Treatment == BlotterTreatment.Held));
    }

    /// <summary>What a blotter says about itself: what it holds and how it is masked.</summary>
    internal static IReadOnlyList<string> Notes(DateOnly date, ReportSettings settings)
    {
        var notes = new List<string>();
        notes.Add($"Incidents whose reports were approved on {date.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture)} with at least one " +
                  "NIBRS Group A offense, and custodial arrests made that day. Offenses are named as the FBI names them.");
        notes.Add(settings.PublicLocationPrecision == ReportSettingValues.Area
            ? "Locations are given by area only."
            : "Locations are given to the hundred block, and only by area for a crime against a person.");
        notes.Add("Some entries give only the kind of crime and the date, to protect the people involved. No entry names a person.");
        // Which categories is the spec's, not the blotter's: naming them would narrow each labelled row to a rarer few.
        notes.Add($"Some arrests give their charge as \"{settings.BlotterNeutralChargeLabel}\", with its level, since a charge's name can " +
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
        if (protections.Any(p => p is null))
            return (leftOutRows.Contains(key) ? BlotterTreatment.LeftOut : BlotterTreatment.Held, []);
        var held = protections.SelectMany(p => p!.UnknownAges).DistinctBy(u => u.Key)
            .Select(u => new BlotterHeldPerson(u.Key, u.Label, confirmedAges.Contains(u.Key))).ToList();
        if (held.Count == 0)
            return (shown, held);
        if (leftOutRows.Contains(key))
            return (BlotterTreatment.LeftOut, held);
        return (held.All(h => h.Confirmed) ? shown : BlotterTreatment.Held, held);
    }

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
            // D5: the Texas addendum's flag where the state has it, else the relationship rule.
            var familyViolence = state.HasTexasNibrsAddendum
                ? ReducesAsFamilyViolence(TexasFamilyViolence.Evaluate(i))
                : NibrsOffenseGroups.IsFamilyViolence(codes, i.Victims.SelectMany(v => v.RelationshipList).Select(r => r.Code));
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

        var juvenileArrests = arrests.Where(a => ExportJuveniles.ReportedAgeUnder(a.NibrsAge, adultAge)).ToList();
        var juvenileCitations = citations.Where(c => ExportJuveniles.ReportedAgeUnder(c.NibrsAge, adultAge)).Select(c => c.Id).ToHashSet();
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

    private static string? Area(string? zip) => string.IsNullOrWhiteSpace(zip) ? null : $"ZIP code {zip}";

    /// <summary>The hundred block (D42), or the area where the agency gives only areas or there is no street.</summary>
    internal static string? Masked(string? hundredBlock, string? zip, string precision) =>
        precision == ReportSettingValues.HundredBlock && !string.IsNullOrWhiteSpace(hundredBlock) ? hundredBlock : Area(zip);
}
