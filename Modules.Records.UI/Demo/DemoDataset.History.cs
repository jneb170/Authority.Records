using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The year of history (demo sprint S-c): the incidents the demo agency wrote before the seeded weeks, from
/// <see cref="DemoHistory"/>'s plan, so the reports and analytics have a year to compare. Each is a report approved and closed, with
/// its NIBRS offense and victim, its reporting officer, an arrest where the plan made one (its person one of
/// <see cref="HistoryPeople"/>), and a finished case (<see cref="DemoCases.PlayHistorySafelyAsync"/>). The numbers and the texts are
/// made when the seeder runs, from the date it runs on.
/// <para>
/// It is written after the host is listening, in the background (<see cref="DemoSeeder.SeedHistoryAsync"/>), and only on a database
/// the seeder has just filled: the seeded weeks take about two minutes on a fresh database, the history as long again, and the deploy
/// waits three minutes for the app to answer. It is off unless <c>Demo:History:Enabled</c> is true.
/// </para>
/// </summary>
internal static partial class DemoDataset
{
    /// <summary>
    /// Writes the year of history, once, on a database the seeder has just filled: the history's people, incidents and arrests,
    /// their NIBRS segments, their approval and closing, their dates, and their cases. A step that fails is logged and the rest go on.
    /// </summary>
    /// <param name="limit">Only the oldest this many incidents (tests); all of them when null.</param>
    /// <param name="renewSignIn">How often the seeder's sign-ins are renewed (tests); <see cref="DemoSeederSignIn.RenewalInterval"/> when null.</param>
    internal static async Task SeedHistoryAsync(
        IServiceProvider sp, ApplicationUser actor, Guid jurisdictionId, Guid agencyId, ILogger logger, int? limit, TimeSpan? renewSignIn,
        CancellationToken stop)
    {
        await DemoSeederSignIn.SignInAsync(sp, actor);
        // The app is open to everyone while this runs, the demo admin's own sign-in included.
        await using var signedIn = await DemoSeederSignIn.KeepAsync(sp, logger, renewSignIn);
        var db = sp.GetRequiredService<AppDbContext>();

        // Done already (a visitor's reset has not emptied the database): the first of its people is there.
        var first = HistoryPeople[0];
        if (await db.Names.IgnoreQueryFilters().AnyAsync(n =>
                n.JurisdictionId == jurisdictionId && n.LastOrBusinessName.ToLower() == first.Last.ToLower() && n.FirstName!.ToLower() == first.First.ToLower()))
        {
            logger.LogInformation("Demo dataset: the year of history is there already.");
            return;
        }

        var started = DateTime.UtcNow;
        var seeder = new Seeder(sp, db, logger) { RenewSignIn = renewSignIn ?? DemoSeederSignIn.RenewalInterval };
        try
        {
            await seeder.RunHistoryAsync(jurisdictionId, agencyId, limit, stop);
        }
        finally
        {
            await seeder.SignOutAsync();
        }
        logger.LogInformation(
            "Demo dataset: the year of history was seeded in {Seconds:0} s: {Names} names, {Incidents} incidents, {Arrests} arrests ({Failures} step(s) failed).",
            (DateTime.UtcNow - started).TotalSeconds, seeder.Names.Count, seeder.Incidents.Count, seeder.Arrests.Count, seeder.Failures);
    }

    /// <summary>The incident numbers of the seeded weeks: the rest of the demo's incidents are the year of history.</summary>
    internal static string[] SeededWeekIncidentNumbers => [.. IncidentSeeds.Select(s => s.Num)];

    /// <summary>
    /// The people the history's arrests are of (<see cref="DemoHistory.PeopleCount"/> of them). No home address: an arrest needs
    /// none. Their surnames sit away from the seeded weeks', so the name duplicate checks do not pair any.
    /// </summary>
    private static readonly PersonSeed[] HistoryPeople =
    [
        new("hp01", "Delgado",    "Rafael",   "Antonio", "M", "W", "H", new(1992, 9, 14),  70, 175, "BLK", "BRO", "41230981", null, "972-555-0201"),
        new("hp02", "Hartman",    "Brandon",  "Lee",     "M", "W", "N", new(1989, 2, 3),   72, 200, "BRO", "BLU", "38820417", null, null),
        new("hp03", "Nakamura",   "Kenji",    null,      "M", "A", "N", new(1995, 6, 21),  67, 150, "BLK", "BRO", null,       null, "972-555-0207"),
        new("hp04", "Pruitt",     "Danielle", "Marie",   "F", "W", "N", new(1990, 11, 8),  65, 145, "BLN", "GRN", "44918260", null, null),
        new("hp05", "Salazar",    "Jesse",    "Ray",     "M", "W", "H", new(1999, 4, 17),  69, 165, "BLK", "BRO", null,       null, "972-555-0213"),
        new("hp06", "Tran",       "Vincent",  "Quoc",    "M", "A", "N", new(1986, 12, 30), 66, 155, "BLK", "BRO", "30174452", null, null),
        new("hp07", "Vance",      "Courtney", "Elaine",  "F", "B", "N", new(1993, 3, 25),  64, 140, "BLK", "BRO", "47703318", null, "972-555-0219"),
        new("hp08", "Whitmore",   "Gerald",   "Dean",    "M", "W", "N", new(1971, 8, 12),  74, 225, "GRY", "BLU", "22419076", null, null),
        new("hp09", "Yoder",      "Austin",   "Cole",    "M", "W", "N", new(2000, 1, 19),  71, 180, "BRO", "HAZ", null,       null, null),
        new("hp10", "Zimmerman",  "Tamika",   "Renee",   "F", "B", "N", new(1997, 7, 4),   66, 160, "BLK", "BRO", "49055127", null, "972-555-0225"),
        new("hp11", "Abbott",     "Terrence", "Lamar",   "M", "B", "N", new(1984, 10, 2),  73, 210, "BLK", "BRO", "35568804", null, null),
        new("hp12", "Castillo",   "Mariana",  "Sol",     "F", "W", "H", new(1994, 5, 16),  63, 135, "BLK", "BRO", null,       null, "972-555-0231"),
        new("hp13", "Fleming",    "Dustin",   "Wayne",   "M", "W", "N", new(1978, 9, 9),   70, 190, "RED", "GRN", "28846193", null, null),
        new("hp14", "Gutierrez",  "Eduardo",  null,      "M", "W", "H", new(1988, 1, 28),  68, 170, "BLK", "BRO", "40312765", null, null),
        new("hp15", "Holloway",   "Shawna",   "Dawn",    "F", "W", "N", new(1982, 12, 11), 64, 150, "BRO", "HAZ", null,       null, "972-555-0237"),
        new("hp16", "Ivey",       "Jordan",   "Tate",    "M", "B", "N", new(2002, 2, 22),  70, 165, "BLK", "BRO", null,       null, null),
    ];

    /// <summary>Whether a place of that seed key is seeded (the plan's places must be).</summary>
    internal static bool HasPlace(string key) => Places.Any(p => p.Key == key);

    /// <summary>Where the place of that seed key is.</summary>
    internal static (double Lat, double Lng) PointOf(string key) => Places.Where(p => p.Key == key).Select(p => (p.Lat, p.Lng)).Single();

    /// <summary>The NIBRS location type (DE 9) of each place, for the kinds that do not fix one.</summary>
    private static readonly Dictionary<string, string> PlaceLocationTypes = new()
    {
        ["pharmacy"] = "09", ["5th-main"] = "13", ["library"] = "11", ["oak22"] = "20", ["quickstop"] = "07", ["park"] = "50",
        ["mall"] = "12", ["elm415"] = "20", ["taproom"] = "03", ["storage"] = "19", ["oak-center"] = "13", ["pecan610"] = "20",
        ["willow1450"] = "20", ["lakeview88"] = "20",
    };

    /// <summary>
    /// The organization <see cref="DemoOrganizations"/> seeds at a place: a history report's business or government victim there
    /// is linked to it (roadmap 1.13 PR 6, D17), when it is there.
    /// </summary>
    internal static readonly Dictionary<string, string> PlaceOrganizations = new()
    {
        ["pharmacy"] = "Cottonbell Pharmacy", ["quickstop"] = "Redbud Corner Store", ["mall"] = "Harvest Lane Market",
        ["library"] = "Cedar Elm Public Library",
    };

    private static readonly Dictionary<string, string> OfficerTexts = new()
    {
        ["ramirez"] = "Ofc. J. Ramirez #214",
        ["chen"] = "Ofc. M. Chen #231",
        ["thompson"] = "Sgt. L. Thompson #108",
    };

    private sealed partial class Seeder
    {
        /// <summary>The history reports' NIBRS segments, written while they are drafts (<see cref="DemoNibrs"/>).</summary>
        public List<DemoNibrs.Script> HistoryNibrs { get; } = [];

        /// <summary>How the history cases end, played once their reports are approved (<see cref="DemoCases.PlayHistorySafelyAsync"/>).</summary>
        public List<DemoCases.HistoryCase> HistoryCases { get; } = [];

        /// <summary>Runs the history's steps in the order the seeded weeks' are: the records, their NIBRS segments, their approval, their dates, their cases.</summary>
        public async Task RunHistoryAsync(Guid jurisdictionId, Guid agencyId, int? limit, CancellationToken stop)
        {
            _stop = stop;
            // This seeder writes the history alone: the seeded weeks are in the database already.
            _people.Clear();
            _incidentSeeds.Clear();
            _arrestSeeds.Clear();

            await Step("load the picklists and charges", LoadLookupsAsync);
            _officers = await DemoOfficers.FindAsync(sp.GetRequiredService<UserManager<ApplicationUser>>());
            await Step("find the seeded places", FindPlacesAsync);

            await CreateHistoryAsync(limit);
            // The history's numbers are written, not generated: the year's counter must pass them, or a visitor's next report (a reset in January
            // after history dated that month) would draw a number the history holds.
            await Step("continue the incident numbers", () => EnsureIncidentCounterAsync(db, jurisdictionId, agencyId));

            // The NIBRS segments go in while the reports are drafts, as the seeded weeks' do; then the arrests, the approval and closing.
            await DemoNibrs.EnsureHistorySafelyAsync(sp, db, jurisdictionId, logger, HistoryNibrs, Arrests.Values.ToList(), stop);
            await ApplyLifecycleAsync();
            await ApplyIncidentReviewAsync();
            await SignOutAsync();
            await Step("backdate the history", () => BackdateRecordsAsync(_now - Days(DemoHistory.OldestDaysAgo + 5) + Hours(13 * People.Length)));
            // After the approval, which opened each report's case.
            await DemoCases.PlayHistorySafelyAsync(sp, db, agencyId, HistoryCases, logger, stop);
            // The cases' dates were moved in the records alone, after the rebuild above; a visitor's first page may have started one of its own.
            await Step("bring the history's case rows up to its dates", async () =>
            {
                await RebuildReadModelsHandler.WhenIdleAsync(jurisdictionId).WaitAsync(stop);
                await _sender.Send(new RebuildReadModelsCommand());
            });
            await Step("queue the history's report facts", () => QueueReportFactsAsync(jurisdictionId, agencyId));
        }

        /// <summary>
        /// The reports' figures were built when each record was written, before its dates were moved back and its case finished:
        /// the records are queued so the worker builds them from what they are now (an approved date of the seeding day, for one,
        /// would put the whole year in the daily activity).
        /// </summary>
        private async Task QueueReportFactsAsync(Guid jurisdictionId, Guid agencyId)
        {
            var now = DateTime.UtcNow;
            var incidentIds = Incidents.Values.Select(i => i.Id).ToList();
            var caseIds = await db.Cases.AsNoTracking().Where(c => incidentIds.Contains(c.IncidentId)).Select(c => c.Id).ToListAsync();
            db.ReportFactsQueue.AddRange(
                incidentIds.Select(id => (ReportFactRecordTypes.Incident, id))
                    .Concat(Arrests.Values.Select(id => (ReportFactRecordTypes.Arrest, id)))
                    .Concat(caseIds.Select(id => (ReportFactRecordTypes.Case, id)))
                    .Select(r => new ReportFactsQueueEntry(jurisdictionId, agencyId, r.Item1, r.Item2, now)));
            await db.SaveChangesAsync();
        }

        /// <summary>The seeded places' ids, by seed key: their address is how a place is found (the seeded one, not a visitor's later namesake).</summary>
        private async Task FindPlacesAsync()
        {
            foreach (var p in Places)
            {
                var id = await db.Locations.AsNoTracking()
                    // Before roadmap 1.12 PR 8 an intersection was seeded as one street text, "15th St & K Ave".
                    .Where(l => (l.StreetAddress == p.Street && l.CrossStreetName == p.CrossStreet || p.CrossStreet != null && l.StreetAddress == p.StreetLine)
                        && l.StreetNumber == p.Number && l.AptSuite == p.Apt)
                    .OrderBy(l => l.RecordNumber)
                    .Select(l => (Guid?)l.Id)
                    .FirstOrDefaultAsync();
                if (id is { } found)
                    Locations[p.Key] = found;
            }
        }

        /// <summary>The history's people, its incidents and their arrests.</summary>
        private async Task CreateHistoryAsync(int? limit)
        {
            foreach (var person in HistoryPeople)
            {
                _people.Add(person);
                await Step($"name {person.Key}", () => CreateNameAsync(person));
            }

            var usedNumbers = SeededWeekIncidentNumbers.ToHashSet(StringComparer.Ordinal);
            var places = Places.ToDictionary(p => p.Key);
            var perDay = new Dictionary<DateTime, int>();

            foreach (var plan in DemoHistory.Plan.Take(limit ?? int.MaxValue))
            {
                var place = places[plan.Place];
                var seed = HistoryIncident(plan, place, usedNumbers, perDay);
                _incidentSeeds.Add(seed);
                await Step($"incident {seed.Key}", () => CreateIncidentAsync(seed));
                if (!Incidents.ContainsKey(seed.Key))
                    continue;

                HistoryCases.Add(HistoryCaseOf(plan, seed.Num));
                if (plan.Kind.OffenseCodes.Length > 0)
                    HistoryNibrs.Add(HistoryScript(plan, place, seed.Num));

                if (plan.Arrest is { } arrest)
                {
                    var arrested = WhenOf(seed).Reported + TimeSpan.FromMinutes(arrest.AfterMinutes);
                    var arrestSeed = new ArrestSeed(
                        DemoHistory.ArrestKeyOf(plan.Key), arrest.Person, plan.Key, plan.Place, arrest.ArrestType,
                        _now - arrested, plan.Kind.Charges, Narrative: null, Close: true);
                    _arrestSeeds.Add(arrestSeed);
                    await Step($"arrest {arrestSeed.Key}", () => CreateArrestAsync(arrestSeed));
                }
            }
        }

        /// <summary>
        /// The incident number follows the date as the agency's numbers do (about twelve a day, the year first), and is never one of the
        /// seeded weeks' or another history incident's.
        /// </summary>
        private IncidentSeed HistoryIncident(
            DemoHistory.HistoryIncident plan, PlaceSeed place, HashSet<string> used, Dictionary<DateTime, int> perDay)
        {
            var ago = Days(plan.DaysAgo);
            var day = AgencyLocalTime.FromUtc(Ago(ago), DemoZone).Local.Date;
            perDay[day] = perDay.GetValueOrDefault(day) + 1;
            var year = day.Year % 100;
            var sequence = (int)(day.DayOfYear * 12.3) + perDay[day];
            string number;
            while (!used.Add(number = $"{year:00}-{sequence:000000}"))
                sequence++;

            var kind = plan.Kind;
            var item = kind.Items.Length == 0 ? string.Empty : kind.Items[plan.Item];
            var officer = OfficerTexts[plan.Reporting];
            string Fill(string text) => text.Replace("{P}", PlaceText(place)).Replace("{O}", officer).Replace("{I}", item);

            var narrative = Fill(kind.Narratives[Math.Min(plan.Variant, kind.Narratives.Length - 1)]);
            if (plan.Arrest is { } arrest)
            {
                var person = HistoryPeople.Single(p => p.Key == arrest.Person);
                narrative += $"\n\n{person.First} {person.Last} was identified and arrested; see the linked arrest.";
            }

            return new IncidentSeed(
                plan.Key, number, $"CFS-{year:00}-{sequence + 14_000:000000}", Fill(kind.Summaries[plan.Variant]), plan.Place, ago,
                kind.Charges, narrative, RecordStatus.Closed, SubmitForReview: false,
                Times: new SeedTimes(plan.From, plan.To, plan.Reported));
        }

        /// <summary>"Cottonbell Pharmacy, 2300 E Wrenfield Blvd", or the intersection.</summary>
        private static string PlaceText(PlaceSeed p)
        {
            return p.PlaceName is null ? p.StreetLine : $"{p.PlaceName}, {p.StreetLine}";
        }

        private static DemoCases.HistoryCase HistoryCaseOf(DemoHistory.HistoryIncident plan, string number)
        {
            var explanation = plan.Outcome switch
            {
                DemoHistory.Outcome.ClearedByArrest => "A suspect was arrested and charged; the arrest is linked to the report.",
                DemoHistory.Outcome.Unfounded => "Follow-up found no offense occurred; the reporting party withdrew the complaint.",
                DemoHistory.Outcome.Suspended => plan.Code == "LeadsExhausted"
                    ? "Follow-up is complete and the leads are exhausted. The case can be reopened with new information."
                    : "The suspect could not be identified from the evidence. The case can be reopened with new information.",
                _ => plan.Code switch
                {
                    "VictimDeclines" => "The victim does not want to pursue charges.",
                    "NonCriminal" => "Not a criminal matter: no offense, no follow-up.",
                    "HandledByPatrol" => "Handled by patrol; no follow-up needed.",
                    "ReferredToOtherAgency" => "Referred to the agency with jurisdiction over the account or the suspect.",
                    _ => "No suspect information, witnesses or physical evidence to follow up; the report stands for pattern analysis.",
                },
            };
            return new DemoCases.HistoryCase(number, plan.Kind.CaseTeam, plan.Outcome, plan.Code, explanation);
        }

        /// <summary>The report's NIBRS offense and victim segments, and its offender when someone was arrested.</summary>
        private static DemoNibrs.Script HistoryScript(DemoHistory.HistoryIncident plan, PlaceSeed place, string number)
        {
            var kind = plan.Kind;
            var location = kind.Location ?? PlaceLocationTypes[place.Key];
            var drunk = place.Key == "taproom";
            string[]? weapons = null;
            if (kind.Name == "aggravated-assault")
                weapons = [plan.Item switch { 0 => "12", 1 => "20", _ => "30" }];
            else if (kind.Name == "robbery")
                weapons = [plan.Item switch { 0 => "20", 1 => "11", _ => "40" }];
            else if (kind.Name == "assault")
                weapons = ["40"];

            var offenses = kind.OffenseCodes
                .Select(code => (code, DemoNibrs.Offense(
                    location,
                    weapons,
                    activities: code is "35A" or "35B" ? ["P"] : null,
                    entry: code == "220" ? "F" : null,
                    usingCodes: code is "35A" or "35B" ? ["D"] : drunk ? ["A"] : null)))
                .ToArray();

            var victimType = kind.Victim == "*"
                ? place.Key is "park" or "library" ? "G" : place.Key is "pecan610" or "lakeview88" or "elm415" or "willow1450" ? "I" : "B"
                : kind.Victim;
            var offender = plan.Arrest is { } arrest ? HistoryPeople.Single(p => p.Key == arrest.Person) : null;
            var person = victimType == "I";
            var victim = new DemoNibrs.VictimSeed(
                victimType, kind.OffenseCodes,
                Injuries: kind.Injuries,
                Circumstances: kind.Circumstances,
                Relationship: person && offender is not null ? "ST" : null,
                Resident: person ? "R" : null,
                Organization: Modules.Records.Domain.Common.Nibrs.NibrsCodes.OrganizationVictimTypes.Contains(victimType)
                              && PlaceOrganizations.TryGetValue(place.Key, out var organization)
                    ? organization
                    : null);

            return new DemoNibrs.Script(
                number, offenses, [victim],
                offender is null ? [] : [new DemoNibrs.Person(offender.Last, offender.First)]);
        }
    }
}
