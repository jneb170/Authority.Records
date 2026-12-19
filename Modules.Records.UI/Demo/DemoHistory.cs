namespace Modules.Records.UI.Demo;

/// <summary>
/// A year of demo history (demo sprint, S-c): the plan for the incidents the demo agency wrote before the seeded weeks, from
/// <see cref="OldestDaysAgo"/> to <see cref="NewestDaysAgo"/> days before the seeding day, so the reports, the analytics tiles and
/// the year-to-date and same-period-last-year comparisons have something to compare. The plan holds no date and no number: each
/// incident is a number of days back, a time of day, a kind, a place of the demo's places, who wrote it and how its case ended, all
/// drawn from a fixed random sequence, so every seeding writes the same history and <see cref="DemoOfficers"/> can name its officers
/// before the seeder runs. The seeder turns it into records (<c>DemoDataset.History.cs</c>): the numbers and the texts come from the
/// date it runs on.
/// <para>
/// The history stops <see cref="NewestDaysAgo"/> days back, past the 28-day window of the demo script's figures, so those figures
/// stay as they were (the script's step 5). Every report is approved and closed, every case is finished (screened out, cleared,
/// suspended or closed), and no history report is owed to the state: the agency's first NIBRS month stays the month of its first
/// seeded incident (<see cref="DemoNibrsSubmissions"/>), so no earlier month waits to be prepared.
/// </para>
/// </summary>
internal static class DemoHistory
{
    /// <summary>The newest history incident is this many days before the seeding day: past the demo script's 28-day window.</summary>
    internal const int NewestDaysAgo = 30;

    /// <summary>The oldest history incident, in days before the seeding day: past a year, so the last 28 days have a same period last year to compare to.</summary>
    internal const int OldestDaysAgo = 410;

    /// <summary>How many history incidents the plan holds.</summary>
    internal const int Count = 130;

    /// <summary>The seed key of history incident <paramref name="index"/> (from 1): the key of its arrest is <see cref="ArrestKeyOf"/>.</summary>
    internal static string KeyOf(int index) => $"h{index:000}";

    internal static string ArrestKeyOf(string incidentKey) => "a-" + incidentKey;

    /// <summary>Whether a seed key (of an incident or an arrest) is the history's: "h001", or the arrest "a-h001".</summary>
    internal static bool IsKey(string key)
    {
        var incident = key.StartsWith("a-", StringComparison.Ordinal) ? key[2..] : key;
        return incident.Length == 4 && incident[0] == 'h' && incident.Skip(1).All(char.IsAsciiDigit);
    }

    /// <summary>What a history case ended as; the seeder plays it on the case the approval opened (<c>DemoCases.PlayHistoryAsync</c>).</summary>
    internal enum Outcome
    {
        /// <summary>Screened out at intake with <see cref="HistoryIncident.Code"/>.</summary>
        ScreenedOut,

        /// <summary>Assigned to a detective and closed cleared by arrest.</summary>
        ClearedByArrest,

        /// <summary>Assigned to a detective, then suspended with <see cref="HistoryIncident.Code"/>.</summary>
        Suspended,

        /// <summary>Assigned to a detective, then closed as unfounded.</summary>
        Unfounded,
    }

    /// <summary>One history incident's plan.</summary>
    /// <param name="Index">From 1, oldest first.</param>
    /// <param name="DaysAgo">Whole days before the seeding day.</param>
    /// <param name="Kind">An entry of <see cref="Kinds"/>.</param>
    /// <param name="Variant">Which of the kind's wordings it uses.</param>
    /// <param name="Item">Which of the kind's items it names (what was taken, damaged or sold), or 0.</param>
    /// <param name="Reporting">The reporting officer's key (<see cref="DemoOfficers.All"/>).</param>
    /// <param name="Assisting">An assisting officer's key, or null.</param>
    /// <param name="Arrest">The arrest made on it, or null.</param>
    /// <param name="Outcome">How its case ended.</param>
    /// <param name="Code">The outcome's decline reason or suspension reason, or null.</param>
    internal sealed record HistoryIncident(
        int Index, int DaysAgo, Kind Kind, int Variant, int Item, TimeOnly From, TimeOnly? To, TimeOnly Reported,
        string Place, string Reporting, string? Assisting, HistoryArrest? Arrest, Outcome Outcome, string? Code)
    {
        public string Key => KeyOf(Index);
    }

    /// <summary>An arrest made on a history incident, of one of <see cref="People"/>.</summary>
    /// <param name="Person">A key of <c>DemoDataset.HistoryPeople</c> (by position, "hp01" and on).</param>
    /// <param name="ArrestType">A value of the arrest type picklist.</param>
    /// <param name="AfterMinutes">Minutes after the report was made.</param>
    /// <param name="Transporting">The officer who took the arrestee in, or null.</param>
    internal sealed record HistoryArrest(string Person, string ArrestType, int AfterMinutes, string? Transporting);

    /// <summary>
    /// A kind of incident: how often it happens, its NIBRS offense and where, its charges, who may be arrested for it and how its
    /// reports are worded. <c>{P}</c> in a text is the place, <c>{O}</c> the reporting officer, <c>{I}</c> the item.
    /// </summary>
    /// <param name="OffenseCodes">
    /// The NIBRS Group A offenses (DE 6) of the incident. None for an incident that is no offense (a collision, a welfare check)
    /// and for a Group B offense (disorderly conduct, trespass), which is reported only on its arrest, not on the incident (error 264).
    /// </param>
    /// <param name="Location">The NIBRS location type (DE 9) the places do not fix themselves, or null to take the place's.</param>
    /// <param name="Victim">The NIBRS victim type (DE 25) of the offenses' victim: B business, I individual, S society.</param>
    /// <param name="Charges">Seed charge references, as <c>DemoDataset</c> names them.</param>
    /// <param name="Places">Seed keys of the places it happens at.</param>
    /// <param name="Hours">The hours of the day it is likely to have happened in (From, spread of hours).</param>
    /// <param name="ArrestChance">The share of these that end in an arrest.</param>
    /// <param name="ArrestTypes">The arrest type picklist values the arrests are of.</param>
    /// <param name="CaseTeam">Whether a detective of property crimes or of crimes against persons would take it.</param>
    /// <param name="QuietOutcomes">What becomes of one with no arrest: decline reasons (screened out) and, from <see cref="Outcome"/>, the rest.</param>
    internal sealed record Kind(
        string Name, int Weight, string[] OffenseCodes, string? Location, string Victim, string[] Charges, string[] Places,
        (int From, int Spread) Hours, double ArrestChance, string[] ArrestTypes, string CaseTeam, string[] Summaries, string[] Narratives,
        string[] Items, string[] QuietReasons, string? Weapon = null, string[]? Injuries = null, string[]? Circumstances = null);

    private static string[] P(params string[] keys) => keys;

    private static readonly string[] Apartments = ["pecan610", "lakeview88", "elm415", "willow1450"];

    // The fixed words of the narratives: the officer arrives, finds, does what the kind asks. {P} place, {O} officer, {I} item.
    internal static readonly Kind[] Kinds =
    [
        new("vehicle-break-in", 14, ["23F"], "18", "I", ["Larceny-Theft"], [.. Apartments, "mall"], (0, 5), 0.03, ["OnView"], "Property",
            ["Theft from a vehicle at {P}: window broken overnight and {I} taken.",
             "Theft from a vehicle at {P}: unlocked car entered and {I} taken."],
            ["I ({O}) responded to {P} on a report of a vehicle burglary. The owner stated the vehicle had been parked in the lot overnight and that {I} was taken. " +
             "The owner had last seen the property the previous evening.\n\nI photographed the damage and checked the area for cameras. None cover the lot. The owner was given a case number for the insurance claim. No suspect information.",
             "I ({O}) contacted the owner of a vehicle at {P} who reported it entered while parked. {I} was missing. There was no forced entry to the doors, and the owner thought they might have left it unlocked.\n\nNeighbors saw no one. No cameras. The loss was entered and the owner told how to report serial numbers."],
            ["a laptop bag", "a handbag", "a set of power tools", "a backpack", "a wallet and phone", "a gym bag", "a tablet"],
            ["NoSolvabilityFactors", "NoSolvabilityFactors", "NoSolvabilityFactors", "HandledByPatrol"]),

        new("shoplifting", 13, ["23C"], null, "B", ["Theft Under $100"], ["mall", "pharmacy", "quickstop"], (11, 9), 0.08, ["OnView"], "Property",
            ["Shoplifting at {P}: loss prevention detained a subject with {I}.",
             "Shoplifting at {P}: a subject left without paying for {I}."],
            ["Store staff at {P} reported a subject who concealed {I} and walked past the last register. I ({O}) reviewed the store video, which showed the concealment.\n\nThe merchandise was recovered or valued by the store. The store asked for the subject to be trespassed from the property.",
             "I ({O}) responded to {P} to meet loss prevention. A subject had left the store with {I} without paying. The subject was gone on arrival; staff described them and provided the video.\n\nThe store asked that the report be kept for a repeat-offender file."],
            ["cosmetics valued at $38", "groceries valued at $52", "over-the-counter medicine valued at $44", "two phone chargers valued at $60", "a pack of razor blades valued at $27", "snacks and drinks valued at $31"],
            ["NoSolvabilityFactors", "HandledByPatrol", "HandledByPatrol", "VictimDeclines"]),

        new("package-theft", 8, ["23H"], "20", "I", ["Theft Under $100"], Apartments, (11, 9), 0.0, ["OnView"], "Property",
            ["Theft of a delivered parcel from a doorway at {P}.",
             "Theft of property left outside a unit at {P}: {I} taken."],
            ["The resident reported that a parcel the carrier showed as delivered was gone when they returned. The parcel held {I}.\n\nI ({O}) took the report at {P}. The breezeway has no cameras and no neighbor saw anyone. The resident was advised to report the loss to the seller."],
            ["clothing", "a small appliance", "books", "shoes", "cosmetics", "pet supplies"],
            ["NoSolvabilityFactors", "NoSolvabilityFactors", "VictimDeclines"]),

        new("burglary-business", 4, ["220"], null, "B", ["Burglary"], ["pharmacy", "quickstop", "storage", "taproom", "mall"], (0, 5), 0.10, ["Warrant"], "Property",
            ["Burglary of a business: {P} entered overnight; {I} taken.",
             "Burglary of a business at {P}: rear door forced and {I} taken."],
            ["I ({O}) responded to {P} on an alarm and found a rear door forced. The manager arrived and counted the loss: {I}.\n\nI photographed the pry marks and the door, and the video was requested from the business. Prints were processed where the suspect had touched the counter. The case was sent to investigations."],
            ["the cash drawer and some stock", "a safe", "cigarettes and cash", "tools and cash", "electronics", "a register and its contents"],
            ["NoSolvabilityFactors", "HandledByPatrol"]),

        new("burglary-residence", 4, ["220"], "20", "I", ["Burglary"], Apartments, (8, 4), 0.05, ["Warrant"], "Property",
            ["Burglary of an apartment at {P}: a door was forced while the resident was at work and {I} taken.",
             "Burglary of a residence at {P}: a window was forced and {I} taken."],
            ["The resident came home to find the unit entered and {I} missing. I ({O}) found the door frame split near the lock and no sign of the suspect.\n\nA canvass produced no witnesses. Photographs and a list of the missing property were entered, and the report went to investigations."],
            ["a television and game console", "jewelry and cash", "a laptop and a camera", "a bicycle and tools", "electronics"],
            ["NoSolvabilityFactors", "NoSolvabilityFactors"]),

        new("vehicle-theft", 5, ["240"], "18", "I", ["Motor Vehicle Theft"], ["pecan610", "lakeview88", "storage", "mall", "elm415"], (0, 5), 0.06, ["OnView"], "Property",
            ["Motor vehicle theft from {P}: {I} was taken.",
             "Stolen vehicle reported at {P}: {I} was gone from the lot."],
            ["The owner reported {I} stolen from {P}. I ({O}) confirmed the vehicle was not repossessed or moved by a family member and entered it into NCIC as stolen.\n\nThe lot has no cameras. The owner was given the report number for the insurer."],
            ["a 2016 Honda Accord", "a 2019 Ford F-150", "a 2014 Toyota Camry", "a 2018 Chevrolet Silverado", "a 2012 Nissan Altima", "a 2020 Kia Sportage"],
            ["NoSolvabilityFactors", "NoSolvabilityFactors"]),

        new("vandalism", 7, ["290"], null, "*", [], ["park", "library", "mall", "pecan610", "taproom", "lakeview88"], (20, 9), 0.02, ["OnView"], "Property",
            ["Criminal mischief at {P}: {I}.",
             "Vandalism reported at {P}: {I}."],
            ["I ({O}) responded to {P} and photographed the damage: {I}. The owner estimated the repair at several hundred dollars.\n\nThere were no witnesses and no camera coverage. The report was made for the owner's claim."],
            ["spray-painted tags on a wall", "a smashed window", "a damaged fence", "slashed tires on a parked car", "a broken light fixture", "damaged signage"],
            ["NoSolvabilityFactors", "HandledByPatrol"]),

        new("assault", 7, ["13B"], null, "I", ["dps:13990001|Assault Causing Bodily Injury"], ["taproom", "elm415", "park", "5th-main", "quickstop", "willow1450"], (19, 8), 0.45, ["ProbableCause", "OnView"], "Persons",
            ["Assault: a fight at {P} left one person with {I}.",
             "Assault at {P}: an argument became physical and one person had {I}."],
            ["I ({O}) responded to {P} on a disturbance. Two people had been arguing and one struck the other, leaving {I}. Both were separated and interviewed.\n\nThe victim wanted the offender held accountable. Witnesses gave consistent accounts."],
            ["a split lip", "a bruised cheek", "a laceration above an eye", "a swollen jaw", "scratches on the neck"],
            ["VictimDeclines", "VictimDeclines", "NoSolvabilityFactors"], Injuries: ["M"], Circumstances: null),

        new("aggravated-assault", 2, ["13A"], null, "I", ["Aggravated Assault"], ["elm415", "willow1450", "taproom", "5th-main"], (21, 6), 0.55, ["ProbableCause", "Warrant"], "Persons",
            ["Aggravated assault at {P}: the victim was attacked with {I}.",
             "Aggravated assault reported at {P}: the victim was threatened with {I}."],
            ["I ({O}) responded to {P}. The victim reported being threatened and attacked with {I}, and was seen by EMS.\n\nThe scene was photographed and statements were taken. The offender left before officers arrived. The report went to investigations."],
            ["a handgun", "a knife", "a bottle", "a pipe"],
            ["NoSolvabilityFactors"], Weapon: "12", Injuries: ["L"], Circumstances: ["01"]),

        new("harassment", 3, ["13C"], "20", "I", ["dps:13160012|Harassment"], Apartments, (10, 10), 0.08, ["Warrant"], "Persons",
            ["Harassment complaint at {P}: repeated unwanted {I}.",
             "Harassment at {P}: the complainant reports repeated {I}."],
            ["The complainant, a resident of {P}, reports repeated {I} from a former acquaintance after asking them to stop. I ({O}) collected screenshots and explained the protective order process.\n\nThe complainant did not want an arrest at this time. The report was made for the file."],
            ["text messages", "phone calls", "messages on social media", "visits to the door"],
            ["VictimDeclines", "NoSolvabilityFactors", "HandledByPatrol"]),

        new("drugs", 6, ["35A", "35B"], null, "S", ["dps:35620008|Possession of Marijuana < 2 oz", "Possession of Drug Paraphernalia"], ["park", "5th-main", "oak-center", "storage"], (20, 8), 0.65, ["OnView", "ProbableCause"], "Persons",
            ["Narcotics: {I} found at {P}.",
             "Drug possession at {P}: {I} found during a contact."],
            ["I ({O}) contacted a person at {P} after hours. A strong odor of marijuana came from the vehicle, and a search found {I}.\n\nThe substance was field tested and tagged, and the evidence was taken to the property room."],
            ["a small bag of marijuana and a glass pipe", "marijuana in a plastic bag and a pipe", "marijuana and rolling papers with a pipe"],
            ["HandledByPatrol", "NoSolvabilityFactors"]),

        new("disorderly-conduct", 4, [], null, "S", ["Disorderly Conduct"], ["taproom", "5th-main", "park", "quickstop"], (21, 6), 0.20, ["OnView"], "Persons",
            ["Disorderly conduct at {P}: {I}.",
             "Disturbance at {P}: {I}."],
            ["I ({O}) responded to {P} on a disturbance: {I}. The subject was identified and warned. Staff asked that the subject leave.\n\nNo one was hurt."],
            ["a subject shouting at patrons", "a loud argument spilling into the street", "a subject refusing to leave and cursing at staff", "two groups yelling at each other"],
            ["HandledByPatrol", "HandledByPatrol", "NonCriminal"]),

        new("criminal-trespass", 4, [], null, "S", ["dps:57070020|Criminal Trespass"], ["library", "mall", "storage", "park", "pharmacy"], (9, 12), 0.15, ["OnView"], "Persons",
            ["Criminal trespass at {P}: a person who had been warned returned.",
             "Trespass complaint at {P}: {I}."],
            ["Staff at {P} asked for a subject to be removed: {I}. I ({O}) contacted the subject, who was told the property was closed to them.\n\nThe subject left without incident."],
            ["a person sleeping inside after closing", "a person who had been warned before", "a person refusing to leave at closing", "a person loitering at the entrance"],
            ["HandledByPatrol", "HandledByPatrol", "NoSolvabilityFactors"]),

        new("fraud", 4, ["26A"], "25", "I", [], Apartments, (9, 8), 0.0, ["Warrant"], "Property",
            ["Fraud reported by a resident of {P}: {I}.",
             "Fraud report from {P}: {I}."],
            ["The complainant, a resident of {P}, reports {I}. I ({O}) took the report and copied the statements and messages the complainant had. The complainant was told to contact the bank and the credit bureaus.\n\nThe suspect is outside the area, and the report went to investigations."],
            ["a card used for purchases the owner did not make", "money sent for an online sale that never shipped", "a loan application opened in their name", "a call from a person posing as the utility company"],
            ["NoSolvabilityFactors", "NoSolvabilityFactors", "ReferredToOtherAgency"]),

        new("robbery", 2, ["120"], null, "I", ["dps:12990003|Robbery"], ["quickstop", "pharmacy", "5th-main", "oak-center"], (20, 8), 0.45, ["OnView", "ProbableCause"], "Persons",
            ["Robbery at {P}: {I}.",
             "Robbery reported at {P}: {I}."],
            ["I ({O}) responded to a robbery at {P}. The victim reported that {I}, and the offender left on foot.\n\nUnits searched the area. Video was requested, and the report went to investigations."],
            ["a male demanded cash and displayed a knife", "a male demanded the register and said he had a gun", "two males took a phone and wallet"],
            ["NoSolvabilityFactors"], Weapon: "20", Injuries: null),

        // Incidents that are no offense: they count as incidents and as nothing else, and their cases close at intake.
        new("collision", 7, [], null, "", [], ["5th-main", "oak-center", "mall", "quickstop"], (7, 14), 0.0, ["OnView"], "Property",
            ["Two-vehicle collision at {P}: {I}.",
             "Traffic collision at {P}: {I}."],
            ["I ({O}) responded to a collision at {P}: {I}. Both drivers exchanged information, and both vehicles were driven from the scene.\n\nNo one asked for EMS. A crash report was made."],
            ["minor damage, no injuries", "bumper damage, no injuries", "a vehicle backed into a parked car", "a rear-end collision at a light"],
            ["HandledByPatrol"]),

        new("welfare-check", 4, [], null, "", [], ["oak22", "elm415", "pecan610", "lakeview88"], (9, 12), 0.0, ["OnView"], "Persons",
            ["Welfare check at {P}: the resident was contacted and well.",
             "Welfare check at {P}: {I}."],
            ["Dispatch received a call from a relative who could not reach the resident. I ({O}) went to {P} and made contact. The resident was well; {I}.\n\nNo further action was needed."],
            ["the phone had been off", "the resident had been asleep", "the resident had been away", "the resident had lost their charger"],
            ["NonCriminal"]),

        new("found-property", 3, [], null, "", [], ["library", "park", "mall", "pharmacy"], (10, 9), 0.0, ["OnView"], "Property",
            ["Found property at {P}: {I}.",
             "Property turned in at {P}: {I}."],
            ["Staff at {P} turned in {I}. I ({O}) contacted the owner by the information in it, and the owner collected it."],
            ["a wallet with identification", "a set of keys", "a phone", "a backpack"],
            ["NonCriminal"]),
    ];

    /// <summary>
    /// The people the history's arrests are of: not in the seeded weeks' stories, so the name index has more than the weeks' fourteen.
    /// The people carry no home (an arrest needs none) and their surnames sit away from the others', so the duplicate checks
    /// do not pair them.
    /// </summary>
    internal const int PeopleCount = 16;

    /// <summary>Whether the incident is an offense: a Group A offense, or a Group B offense a charge names.</summary>
    private static bool IsOffense(Kind kind) => kind.OffenseCodes.Length > 0 || kind.Charges.Length > 0;

    internal static string PersonKeyOf(int index) => $"hp{index:00}";

    /// <summary>The fixed random sequence the plan is drawn from.</summary>
    private sealed class Rng(uint seed)
    {
        private uint _state = seed;

        public int Next(int maxExclusive)
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;
            return (int)(_state % (uint)maxExclusive);
        }

        public double NextDouble() => Next(1_000_000) / 1_000_000.0;
    }

    private static readonly string[] OfficerKeys = ["ramirez", "chen", "thompson"];

    /// <summary>The plan, oldest first. The same on every run.</summary>
    internal static readonly IReadOnlyList<HistoryIncident> Plan = BuildPlan();

    private static IReadOnlyList<HistoryIncident> BuildPlan()
    {
        var rng = new Rng(20261219);
        var totalWeight = Kinds.Sum(k => k.Weight);
        var span = OldestDaysAgo - NewestDaysAgo;
        var plan = new List<HistoryIncident>(Count);

        for (var i = 0; i < Count; i++)
        {
            // Oldest first: an even spread with a jitter inside each slot.
            var daysAgo = OldestDaysAgo - (int)(span * (i + rng.NextDouble()) / Count);
            daysAgo = Math.Clamp(daysAgo, NewestDaysAgo, OldestDaysAgo);

            var pick = rng.Next(totalWeight);
            var kind = Kinds[0];
            foreach (var k in Kinds)
            {
                if (pick < k.Weight) { kind = k; break; }
                pick -= k.Weight;
            }

            // No later than 22:55, so the times that follow stay on the day.
            var hour = Math.Min(22, (kind.Hours.From + rng.Next(kind.Hours.Spread + 1)) % 24);
            var from = new TimeOnly(hour, rng.Next(12) * 5);
            // A report found later (a burglary at night, a vehicle theft) runs over a span; the others are reported soon after.
            var found = hour + 9 < 24 && IsOffense(kind)
                && (kind.Name.StartsWith("burglary", StringComparison.Ordinal) || kind.Name is "vehicle-theft" or "vehicle-break-in");
            TimeOnly? to = found ? from.AddHours(2 + rng.Next(5)) : null;
            var reported = found ? (to ?? from).AddMinutes(25 + rng.Next(90)) : from.AddMinutes(10 + rng.Next(40));

            var reporting = OfficerKeys[rng.Next(100) switch { < 38 => 0, < 76 => 1, _ => 2 }];
            var assisting = rng.Next(100) < 18 ? OfficerKeys.Where(o => o != reporting).ElementAt(rng.Next(2)) : null;

            HistoryArrest? arrest = null;
            if (IsOffense(kind) && rng.NextDouble() < kind.ArrestChance)
            {
                var transporting = rng.Next(100) < 40 ? OfficerKeys.Where(o => o != reporting).ElementAt(rng.Next(2)) : null;
                arrest = new HistoryArrest(
                    PersonKeyOf(1 + rng.Next(PeopleCount)),
                    kind.ArrestTypes[rng.Next(kind.ArrestTypes.Length)],
                    30 + rng.Next(240),
                    transporting);
            }

            var (outcome, code) = Decide(kind, arrest is not null, rng);
            plan.Add(new HistoryIncident(
                i + 1, daysAgo, kind, rng.Next(kind.Summaries.Length), rng.Next(Math.Max(1, kind.Items.Length)), from, to, reported,
                kind.Places[rng.Next(kind.Places.Length)], reporting, assisting, arrest, outcome, code));
        }

        return plan;
    }

    /// <summary>How the case ended: an arrest cleared it; otherwise most were screened out, and some were worked and suspended or found unfounded.</summary>
    private static (Outcome Outcome, string? Code) Decide(Kind kind, bool arrested, Rng rng)
    {
        if (arrested)
            return (Outcome.ClearedByArrest, null);

        // An incident that is no offense, or a minor one, closes at intake.
        if (!IsOffense(kind) || kind.Name is "vandalism" or "disorderly-conduct" or "criminal-trespass" or "shoplifting")
            return (Outcome.ScreenedOut, kind.QuietReasons[rng.Next(kind.QuietReasons.Length)]);

        var roll = rng.Next(100);
        if (roll < 62)
            return (Outcome.ScreenedOut, kind.QuietReasons[rng.Next(kind.QuietReasons.Length)]);
        if (roll < 92)
            return (Outcome.Suspended, rng.Next(2) == 0 ? "LeadsExhausted" : "SuspectUnidentified");
        return (Outcome.Unfounded, null);
    }
}
