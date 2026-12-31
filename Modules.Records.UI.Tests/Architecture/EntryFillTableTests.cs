using System.Text.RegularExpressions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.UI.Tests.Architecture;

/// <summary>
/// The entry page fills in state answers by a table of its own (<c>web/src/features/incidents/entry/fills.ts</c>, roadmap 4.13,
/// entry by type, E12 to E16), and the server lists a filled-in answer only from its closed table
/// (<see cref="FilledAnswerRules"/>): a row of the page's that the server would refuse loses the whole report at the save.
/// This reads the page's rows and fails for one the server does not take, and for a code the page names that the FBI's lists
/// do not hold or that means something else than the page says.
/// </summary>
public sealed partial class EntryFillTableTests
{
    private sealed record Row(string Id, string Answer, FilledAnswerKind Kind, string[] Values);

    private static string Source(string file = "fills.ts") =>
        File.ReadAllText(Path.Combine(SettingsTableAccessTests.RepositoryRoot(), "web", "src", "features", "incidents", "entry", file));

    private static List<Row> Rows() => [.. RowLine().Matches(Source()).Select(m => new Row(
        m.Groups["id"].Value,
        m.Groups["answer"].Value,
        Enum.Parse<FilledAnswerKind>(m.Groups["kind"].Value),
        [.. QuotedValue().Matches(m.Groups["values"].Value).Select(v => v.Groups[1].Value)]))];

    [Fact]
    public void Every_row_the_page_fills_in_is_one_the_server_lists()
    {
        var rows = Rows();
        // The table as it stands; a row written in another shape would be skipped without this.
        Assert.Equal(Regex.Count(Source(), @"^\s*\{ id: '[^']+', answer:", RegexOptions.Multiline), rows.Count);
        Assert.True(rows.Count >= 10, "The fill table of the entry page was not read.");

        Assert.All(rows, row =>
        {
            var rule = FilledAnswerRules.Find(row.Answer);
            Assert.True(rule is not null, $"{row.Id}: the server never lists answer {row.Answer} as filled in.");
            Assert.NotEmpty(row.Values);
            // 24 holds the offenses of the victim, several codes in one value: each is checked as a code below.
            Assert.All(row.Values, value => Assert.True(FilledAnswerRules.Allows(rule, row.Kind, value),
                $"{row.Id}: the server refuses {row.Answer} = {value} as {row.Kind}."));
        });
    }

    [Fact]
    public void The_page_never_fills_in_what_is_always_asked()
    {
        // Bias (8A), a person's age, sex and race (26 to 28, 37 to 39) and an assault's circumstances (31) are never filled in (E15).
        Assert.DoesNotContain(Rows(), r => r.Answer is "8A" or "31" or "26" or "27" or "28" or "37" or "38" or "39");
    }

    [Fact]
    public void The_codes_the_page_names_mean_what_it_says()
    {
        var rows = Rows().ToDictionary(r => r.Id);

        // A vehicle burglary is a theft from a motor vehicle or of its parts: never 220, and no 290 for the window.
        Assert.Equal(["23F", "23G"], rows["offense-items"].Values);
        Assert.Equal(["23F"], rows["offense-type"].Values);
        Assert.Contains("From Motor Vehicle", NibrsOffenses.Find("23F")!.Name, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Parts", NibrsOffenses.Find("23G")!.Name, StringComparison.OrdinalIgnoreCase);

        // A theft is any offense of its pattern, from the type's kind or the officer's answer; never a robbery (120).
        var theft = EntryPatterns.Get(EntryPatterns.Theft).OffenseCodes;
        Assert.Equal(theft, rows["theft-type"].Values);
        Assert.Equal(theft, rows["theft-kind"].Values);
        // The two of a theft from a car are the other page's; its victim's row names them.
        Assert.Equal(theft.Except(rows["victim-offenses"].Values), rows["victim-theft"].Values);

        // "asksCargoTheft" in fills.ts: of the offenses of these pages, a burglary, 23D, 23F, 23H, 240 and every fraud but a benefit claim (26D)
        // ask about cargo theft.
        string[] filed = ["220", "290", .. theft, "240", .. EntryPatterns.Get(EntryPatterns.Assault).OffenseCodes, .. EntryPatterns.Get(EntryPatterns.DrugsOrWeapon).OffenseCodes, .. EntryPatterns.Get(EntryPatterns.Fraud).OffenseCodes];
        Assert.Equal(filed.Where(NibrsCodes.CargoTheftOffenses.Contains), ListOf("cargoTheftOffenses"));

        // Each uses property, so "nothing taken" may be answered None on any.
        Assert.All(theft, code => Assert.True(NibrsOffenseFields.UsesProperty(code)));
        Assert.Equal([NibrsCodes.LossNone], rows["nothing-taken"].Values);

        // "Kind of place": street, parking lot, home. Never 25, Other/Unknown, by itself.
        var places = NibrsCodes.LocationType.Codes.ToDictionary(c => c.Code, c => c.Meaning);
        Assert.Equal(["13", "18", "20"], rows["place"].Values);
        Assert.Contains("Street", places["13"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Parking", places["18"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Residence", places["20"], StringComparison.OrdinalIgnoreCase);
        // A shop's shelves: which kind of shop.
        Assert.Equal(["07", "08", "12", "24"], rows["place-store"].Values);
        Assert.Equal(rows["place-store"].Values, ListOf("storeTypes"));
        Assert.Contains("Convenience", places["07"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Department", places["08"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Grocery", places["12"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Specialty", places["24"], StringComparison.OrdinalIgnoreCase);

        Assert.Equal(["A", "C"], rows["attempted"].Values);
        Assert.All(rows["attempted"].Values, code => Assert.Contains(NibrsCodes.AttemptedCompleted.Codes, c => c.Code == code));
        Assert.Contains(NibrsCodes.VictimType.Codes, c => c.Code == "I" && c.Meaning.Contains("Individual", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(NibrsCodes.PropertyDescription.Codes, c => c.Code == "38" && c.Meaning.Contains("Vehicle Parts", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Each_kind_of_theft_is_the_offense_the_server_has_for_it()
    {
        var kinds = KindLine().Matches(Source()).Select(m => (Code: m.Groups["id"].Value, Offense: m.Groups["offense"].Value));

        Assert.Equal(
            EntryPatterns.Get(EntryPatterns.Theft).Kinds.Select(k => (k.Code, Offense: k.OffenseCode)).Order(),
            kinds.Order());
    }

    /// <summary>
    /// "What did they do?" (<c>assault.ts</c>): each choice is the offense the server has for it, and every assault is completed.
    /// </summary>
    [Fact]
    public void Each_kind_of_assault_is_the_offense_the_server_has_for_it()
    {
        var pattern = EntryPatterns.Get(EntryPatterns.Assault);
        var kinds = KindLine().Matches(Source("assault.ts")).Select(m => (Code: m.Groups["id"].Value, Offense: m.Groups["offense"].Value));
        Assert.Equal(pattern.Kinds.Select(k => (k.Code, Offense: k.OffenseCode)).Order(), kinds.Order());

        var rows = Rows().ToDictionary(r => r.Id);
        Assert.Equal(pattern.OffenseCodes, rows["assault-type"].Values);
        Assert.Equal(pattern.OffenseCodes, rows["assault-kind"].Values);
        Assert.Equal(pattern.OffenseCodes, rows["victim-assault"].Values);
        Assert.Equal(["C"], rows["assault-completed"].Values);

        // A threat takes neither a weapon nor an injury, and only an aggravated assault takes the circumstances.
        Assert.Equal(pattern.OffenseCodes.Where(NibrsOffenseFields.UsesWeapons), ListOf("weaponAndInjuryOffenses", "assault.ts"));
        Assert.Equal(pattern.OffenseCodes.Where(code => NibrsOffenseFields.UsesInjury([code])), ListOf("weaponAndInjuryOffenses", "assault.ts"));
        Assert.Equal(["13A"], pattern.OffenseCodes.Where(code => NibrsOffenseFields.Circumstances([code]).Count > 0));
    }

    /// <summary>
    /// A burglary and vandalism (roadmap 4.13, entry by type, PR 12a): one offense each, a burglary with how they got in and, at a
    /// hotel or rented storage, how many rooms or units, and "nothing taken" beside an attempt and a completed one alike.
    /// </summary>
    [Fact]
    public void A_burglary_and_vandalism_are_the_offense_the_server_has_for_them()
    {
        var rows = Rows().ToDictionary(r => r.Id);
        foreach (var (pattern, type, victim) in new[]
        {
            (EntryPatterns.Burglary, "burglary-type", "victim-burglary"), (EntryPatterns.Vandalism, "vandalism-type", "victim-vandalism"),
        })
        {
            Assert.Equal(EntryPatterns.Get(pattern).OffenseCodes, rows[type].Values);
            Assert.Equal(EntryPatterns.Get(pattern).OffenseCodes, rows[victim].Values);
        }

        // How they got in is a burglary's alone, and both of its answers are on the page, under the words the page has for them.
        Assert.True(NibrsOffenseFields.UsesMethodOfEntry("220"));
        Assert.False(NibrsOffenseFields.UsesMethodOfEntry("290"));
        Assert.Equal(NibrsCodes.MethodOfEntry.Codes.Select(c => c.Code), rows["entry-method"].Values);
        var entry = Regex.Match(Source("burglary.ts"), @"entryCodes = \{ force: '(?<force>\w)', noForce: '(?<none>\w)' \}");
        Assert.Equal("Force", NibrsCodes.MethodOfEntry.Codes.Single(c => c.Code == entry.Groups["force"].Value).Meaning);
        Assert.Equal("No Force", NibrsCodes.MethodOfEntry.Codes.Single(c => c.Code == entry.Groups["none"].Value).Meaning);
        Assert.Equal(NibrsOffenseFields.PremisesEnteredLocationTypes("220").Order(), ListOf("premisesCounted", "burglary.ts").Order());

        // The kinds of building: an office, a hotel, rented storage.
        var places = NibrsCodes.LocationType.Codes.ToDictionary(c => c.Code, c => c.Meaning);
        Assert.Equal(["05", "14", "19"], rows["place-building"].Values);
        Assert.Equal(rows["place-building"].Values, ListOf("buildingTypes"));
        Assert.Contains("Office", places["05"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Hotel", places["14"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Storage", places["19"], StringComparison.OrdinalIgnoreCase);

        // "None" beside a burglary they got into (error 081), and never on vandalism, which was done only where something was damaged.
        Assert.Contains(NibrsOffenseFields.PropertyLossAnswers("220", "C"), c => c.Code == NibrsCodes.LossNone);
        Assert.Empty(NibrsOffenseFields.PropertyLossAnswers("290", "C"));

        // Error 390: a building cannot be taken in a burglary and a vehicle can; the table has no row for vandalism.
        Assert.Equal(NibrsIncidentCheck.IllogicalDescriptions["220"].Order(), ListOf("structures").Order());
        Assert.False(NibrsIncidentCheck.IllogicalDescriptions.ContainsKey("290"));
    }

    /// <summary>
    /// A fraud (roadmap 4.13, entry by type, PR 12a): one offense for each kind, online where the state takes that kind of place, any
    /// kind of item, and no value asked of one the state counts at nothing.
    /// </summary>
    [Fact]
    public void Each_kind_of_fraud_is_the_offense_the_server_has_for_it()
    {
        var pattern = EntryPatterns.Get(EntryPatterns.Fraud);
        var kinds = KindLine().Matches(Source("fraud.ts")).Select(m => (Code: m.Groups["id"].Value, Offense: m.Groups["offense"].Value)).ToList();
        Assert.Equal(pattern.Kinds.Select(k => (k.Code, Offense: k.OffenseCode)).Order(), kinds.Order());

        var rows = Rows().ToDictionary(r => r.Id);
        Assert.Equal(pattern.OffenseCodes, rows["fraud-type"].Values);
        Assert.Equal(pattern.OffenseCodes, rows["fraud-kind"].Values);
        Assert.Equal(pattern.OffenseCodes, rows["victim-fraud"].Values);
        Assert.All(pattern.OffenseCodes, code => Assert.True(NibrsOffenseFields.UsesProperty(code)));

        // "Online" (error 205): on these offenses of the pages, and on no theft, burglary or assault with a weapon or a blow.
        Assert.Equal([NibrsCodes.CyberspaceLocationType], rows["place-online"].Values);
        string[] filed = [.. EntryPatterns.Get(EntryPatterns.Assault).OffenseCodes, "220", "240", "290", .. EntryPatterns.Get(EntryPatterns.Theft).OffenseCodes, .. EntryPatterns.Get(EntryPatterns.DrugsOrWeapon).OffenseCodes, .. pattern.OffenseCodes];
        Assert.Equal(filed.Where(NibrsOffenseFields.AllowsCyberspace), ListOf("onlineOffenses"));

        // Error 390 refuses a fraud no kind of item, so the page offers them all, those named first being kinds the state has.
        Assert.All(pattern.OffenseCodes, code => Assert.False(NibrsIncidentCheck.IllogicalDescriptions.ContainsKey(code)));
        var descriptions = NibrsCodes.PropertyDescription.Codes.ToDictionary(c => c.Code, c => c.Meaning);
        Assert.All(ListOf("lostFirst", "fraud.ts"), code => Assert.True(descriptions.ContainsKey(code), code));
        Assert.Contains("Money", descriptions["20"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Card", descriptions["09"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Identity", descriptions["66"], StringComparison.OrdinalIgnoreCase);
        Assert.Equal(NibrsPropertySegments.FixedValues.Where(f => f.Value == 0).Select(f => f.Key).Order(), ListOf("countedAtNothing", "fraud.ts").Order());
    }

    /// <summary>
    /// A stolen vehicle (roadmap 4.13, entry by type, PR 12a): every kind the vehicle index has is one offense with one kind of item,
    /// a motor vehicle's going with 240 and any other's with 23H, and each is an item that offense takes.
    /// </summary>
    [Fact]
    public void Each_kind_of_vehicle_is_an_offense_and_an_item_the_server_takes_together()
    {
        var pattern = EntryPatterns.Get(EntryPatterns.StolenVehicle);
        Assert.Equal(["240", "23H"], pattern.OffenseCodes);
        var rows = Rows().ToDictionary(r => r.Id);
        Assert.Equal(["240"], rows["vehicle-type"].Values);
        Assert.Equal(pattern.OffenseCodes, rows["vehicle-kind"].Values);
        Assert.Equal(pattern.OffenseCodes, rows["victim-vehicle"].Values);

        var source = Source("stolenVehicle.ts");
        var kinds = Regex.Matches(source, @"id: '(?<id>\w+)', offense: '(?<offense>\w+)', description: '(?<item>\d+)'")
            .Select(m => (Kind: m.Groups["id"].Value, Offense: m.Groups["offense"].Value, Item: m.Groups["item"].Value)).ToList();
        Assert.Equal(VehicleTypes.All.Where(t => t != VehicleTypes.Other).Order(), kinds.Select(k => k.Kind).Order());
        // "Other", by whether it drives on land by its own motor.
        kinds.AddRange(Regex.Matches(source, @"(?<id>yes|no): \{ offense: '(?<offense>\w+)', description: '(?<item>\d+)'")
            .Select(m => (m.Groups["id"].Value, m.Groups["offense"].Value, m.Groups["item"].Value)));
        Assert.Equal(12, kinds.Count);

        Assert.All(kinds, k =>
        {
            Assert.Equal(k.Offense == "240", NibrsCodes.MotorVehicleDescriptions.Contains(k.Item));
            Assert.False(NibrsIncidentCheck.IllogicalDescriptions.TryGetValue(k.Offense, out var refused) && refused.Contains(k.Item), k.Kind);
        });
        var descriptions = NibrsCodes.PropertyDescription.Codes.ToDictionary(c => c.Code, c => c.Meaning);
        (string Kind, string Meaning)[] means =
        [
            (VehicleTypes.Automobile, "Automobile"), (VehicleTypes.Truck, "Truck"), (VehicleTypes.Motorcycle, "Other Motor Vehicle"),
            (VehicleTypes.RecreationalVehicle, "Recreational Vehicle"), (VehicleTypes.Bus, "Bus"), (VehicleTypes.Trailer, "Trailer"),
            (VehicleTypes.ConstructionEquipment, "Construction"), (VehicleTypes.FarmEquipment, "Farm Equipment"),
            (VehicleTypes.Aircraft, "Aircraft"), (VehicleTypes.Boat, "Watercraft"), ("yes", "Other Motor Vehicle"), ("no", "Other"),
        ];
        Assert.All(means, m => Assert.Contains(m.Meaning, descriptions[kinds.Single(k => k.Kind == m.Kind).Item], StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Drugs or a weapon found (roadmap 4.13, entry by type, PR 12b): each kind on the list is one of the pattern's offenses, with an
    /// item that offense takes, society as its victim, and an answer to what they were doing that the state takes for it.
    /// </summary>
    [Fact]
    public void What_was_found_is_the_offense_the_item_and_the_answers_the_server_takes()
    {
        var offenses = EntryPatterns.Get(EntryPatterns.DrugsOrWeapon).OffenseCodes;
        var source = Source("found.ts");
        var kinds = KindLine().Matches(source).ToDictionary(m => m.Groups["id"].Value, m => m.Groups["offense"].Value);
        Assert.Equal(offenses, kinds.Values);
        Assert.Contains("Drug/Narcotic", NibrsOffenses.Find(kinds["drug"])!.Name, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Drug Equipment", NibrsOffenses.Find(kinds["equipment"])!.Name, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Weapon", NibrsOffenses.Find(kinds["weapon"])!.Name, StringComparison.OrdinalIgnoreCase);

        var rows = Rows().ToDictionary(r => r.Id);
        Assert.Equal(offenses, rows["found-offense"].Values);
        Assert.Equal(offenses, rows["victim-found"].Values);
        // Every one of them is a crime against society, whose victim is of that type and no other.
        Assert.Equal([NibrsCodes.VictimSociety], rows["victim-society"].Values);
        Assert.Contains("Society", NibrsCodes.VictimType.Codes.Single(c => c.Code == "S").Meaning, StringComparison.OrdinalIgnoreCase);
        Assert.All(offenses, code => Assert.Equal("Society", NibrsOffenses.Find(code)!.CrimeAgainst));

        // Drugs and their equipment are items of the state report; a weapon is not, so its role is one the report does not count.
        Assert.Equal([true, true, false], offenses.Select(NibrsOffenseFields.UsesProperty));
        Assert.Contains("seized: '" + NibrsCodes.LossSeized + "', evidence: 'EVIDENCE'", source, StringComparison.Ordinal);
        var descriptions = NibrsCodes.PropertyDescription.Codes.ToDictionary(c => c.Code, c => c.Meaning);
        var found = Regex.Match(source, @"foundDescriptions = \{ drug: '(?<drug>\d+)', equipment: '(?<equipment>\d+)' \}");
        Assert.Equal(NibrsCodes.PropertyDrugs, found.Groups["drug"].Value);
        Assert.Contains("Narcotic Equipment", descriptions[found.Groups["equipment"].Value], StringComparison.OrdinalIgnoreCase);

        // The weapons, each with the item it is.
        var weapons = Regex.Matches(source, @"\{ code: '(?<code>\d+)', label: '(?<label>[^']+)', description: '(?<item>\d+)'")
            .Select(m => (Code: m.Groups["code"].Value, Label: m.Groups["label"].Value, Item: m.Groups["item"].Value)).ToList();
        Assert.Equal(rows["weapon-found"].Values, weapons.Select(w => w.Code));
        Assert.True(NibrsOffenseFields.UsesWeapons("520"));
        (string Code, string Meaning, string Item)[] means =
        [
            ("12", "Handgun", "Firearms"), ("13", "Rifle", "Firearms"), ("14", "Shotgun", "Firearms"), ("15", "Other Firearm", "Firearms"),
            ("11", "Firearm", "Firearms"), ("20", "Knife", "Weapons"), ("30", "Blunt", "Weapons"), ("60", "Explosives", "Explosives"), ("90", "Other", "Weapons"),
        ];
        Assert.Equal(means.Length, weapons.Count);
        Assert.All(means, m =>
        {
            Assert.Contains(m.Meaning, NibrsCodes.WeaponForce.Codes.Single(c => c.Code == m.Code).Meaning, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(m.Item, descriptions[weapons.Single(w => w.Code == m.Code).Item], StringComparison.OrdinalIgnoreCase);
        });

        // What they were doing: each answer is one the state takes for each of the three, and at most as many as it takes. It is the
        // officer's own, so neither the page nor the server ever lists it as filled in.
        var doing = Regex.Matches(source, @"\{ code: '(?<code>[A-Z])', label: ").Select(m => m.Groups["code"].Value).ToList();
        Assert.Equal(["P", "U", "D", "T", "B", "C", "O", "E"], doing);
        Assert.All(offenses, code =>
        {
            Assert.True(NibrsOffenseFields.RequiresCriminalActivity(code));
            Assert.Empty(doing.Except(NibrsOffenseFields.CriminalActivities(code).Select(c => c.Code)));
        });
        Assert.Contains("mostCodes = 3;", source, StringComparison.Ordinal);
        Assert.Null(FilledAnswerRules.Find("12"));
        Assert.DoesNotContain(rows.Values, r => r.Answer == "12");

        // The measure of an amount nobody knows, and the kind of drug the page leaves out.
        Assert.Contains("Not Reported", NibrsCodes.DrugMeasurement.Codes.Single(c => c.Code == "XX").Meaning, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Over 3", NibrsCodes.DrugType.Codes.Single(c => c.Code == "X").Meaning, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("notMeasured = 'XX'", source, StringComparison.Ordinal);
        Assert.Contains("overThreeKinds = 'X'", source, StringComparison.Ordinal);
        // "Number of plants" is offered for the drugs the save takes it for (error 367).
        Assert.Contains($"plantsMeasure = '{NibrsCodes.MeasurementPlants}'", source, StringComparison.Ordinal);
        var plants = Regex.Match(source, @"plantDrugs: readonly string\[\] = \[(?<codes>[^\]]*)\]").Groups["codes"].Value;
        Assert.Equal(NibrsCodes.PlantDrugTypes.Order(), Regex.Matches(plants, "[A-Z]").Select(m => m.Value).Order());
    }

    /// <summary>The page's plain words beside the state's own, so a code that means something else than the page says is seen here.</summary>
    [Theory]
    [InlineData("weapon", "99", "None")]
    [InlineData("weapon", "40", "Personal Weapons")]
    [InlineData("weapon", "85", "Asphyxiation")]
    [InlineData("weapon", "20", "Knife")]
    [InlineData("weapon", "12", "Handgun")]
    [InlineData("weapon", "30", "Blunt")]
    [InlineData("weapon", "35", "Motor Vehicle")]
    [InlineData("injury", "N", "None")]
    [InlineData("injury", "M", "Minor")]
    [InlineData("injury", "B", "Broken")]
    [InlineData("injury", "L", "Laceration")]
    [InlineData("injury", "I", "Internal")]
    [InlineData("injury", "U", "Unconscious")]
    [InlineData("injury", "T", "Teeth")]
    [InlineData("injury", "G", "Gunshot")]
    [InlineData("injury", "O", "Other")]
    [InlineData("relationship", "SE", "Was Spouse")]
    [InlineData("relationship", "BG", "Boyfriend/Girlfriend")]
    [InlineData("relationship", "XS", "Ex-Spouse")]
    [InlineData("relationship", "XR", "Ex-Relationship")]
    [InlineData("relationship", "PA", "Parent")]
    [InlineData("relationship", "CH", "Child")]
    [InlineData("relationship", "SB", "Sibling")]
    [InlineData("relationship", "OF", "Other Family")]
    [InlineData("relationship", "CO", "Cohabitant")]
    [InlineData("relationship", "FR", "Friend")]
    [InlineData("relationship", "NE", "Neighbor")]
    [InlineData("relationship", "AQ", "Acquaintance")]
    [InlineData("relationship", "ST", "Stranger")]
    [InlineData("relationship", "RU", "Unknown")]
    public void The_codes_an_assault_names_mean_what_the_page_says(string row, string code, string meaning)
    {
        var list = row switch { "weapon" => NibrsCodes.WeaponForce, "injury" => NibrsCodes.Injury, _ => NibrsCodes.Relationship };
        Assert.Contains(code, Rows().Single(r => r.Id == row).Values);
        Assert.Contains(meaning, list.Codes.Single(c => c.Code == code).Meaning, StringComparison.OrdinalIgnoreCase);
        // Every injury the state has is on the page, so its question needs no second list.
        if (row == "injury")
            Assert.Equal(list.Codes.Select(c => c.Code).Order(StringComparer.Ordinal), Rows().Single(r => r.Id == row).Values.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The kinds of item the page offers no item of are those error 390 refuses for that offense. The page leaves structures out of
    /// "anything else" (23H) too, which the edit allows and nobody carries off.
    /// </summary>
    [Fact]
    public void The_items_the_page_offers_are_ones_the_state_report_takes()
    {
        string[] never = [.. ListOf("motorVehicles"), .. ListOf("structures")];
        string[] shop = [.. never, .. ListOf("notFromAShop")];
        string[] pocket = [.. shop, .. ListOf("norFromAPocket")];
        Assert.Equal(NibrsCodes.MotorVehicleDescriptions.Order(), ListOf("motorVehicles").Order());

        Assert.All(EntryPatterns.Get(EntryPatterns.Theft).OffenseCodes, code =>
        {
            var left = code switch { "23A" or "23B" => pocket, "23C" => shop, _ => never };
            var refused = NibrsIncidentCheck.IllogicalDescriptions[code];
            Assert.Equal((code == "23H" ? refused.Union(ListOf("structures")) : refused).Order(), left.Order());
        });
    }

    /// <summary>The quoted codes of a list the page's rules keep under this name.</summary>
    private static IEnumerable<string> ListOf(string name, string file = "fills.ts") => QuotedValue()
        .Matches(Regex.Match(Source(file), $@"const {name}: readonly string\[\] = \[(?<values>[^\]]*)\]").Groups["values"].Value)
        .Select(m => m.Groups[1].Value);

    [GeneratedRegex(@"\{ id: '(?<id>[^']+)', offense: '(?<offense>[^']+)' \}")]
    private static partial Regex KindLine();

    [GeneratedRegex(@"\{ id: '(?<id>[^']+)', answer: '(?<answer>[^']+)', kind: '(?<kind>[^']+)', values: \[(?<values>[^\]]*)\] \}")]
    private static partial Regex RowLine();

    [GeneratedRegex(@"'([^']+)'")]
    private static partial Regex QuotedValue();
}
