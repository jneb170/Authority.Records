using System.Text.Json;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The calls the simulated dispatch system sends (roadmap 1G.0 PR 10, <see cref="NorthlineCadSimulator"/>), in its own words and
/// field names. Every caller is made up and every phone number is of the range kept for fiction (555-0100 to 555-0199); the places
/// are the demo's seeded ones, so a reviewer finds a match for most of them.
/// </summary>
internal static class DemoDispatchCalls
{
    /// <summary>The field names Northline sends, most of them ones "suggest matches" knows.</summary>
    internal static class Field
    {
        public const string EventNumber = "EventNumber", EventId = "EventId", Revision = "Revision", LastUpdate = "LastUpdate",
            CallReceived = "CallReceived", Dispatched = "Dispatched", EnRoute = "EnRoute", OnScene = "OnScene", Cleared = "Cleared",
            Nature = "Nature", Priority = "Priority", Address = "Address", CommonName = "CommonName", City = "City", Units = "Units",
            Officers = "Officers", Badge = "BadgeNumber", Disposition = "Disposition", CallerName = "Caller", CallerPhone = "CallbackNumber",
            Comments = "Comments";
    }

    /// <summary>Northline's dispositions: a report is needed, none is, and "gone on arrival".</summary>
    internal const string ReportNeeded = "RPT", NoReport = "NR", GoneOnArrival = "GOA";

    /// <summary>The one nature that is about a child, and the one the agency has not matched: only a connection in test is sent it.</summary>
    internal const string AboutChild = "JUV PROB", NotMatched = "DRONE CMPL";

    /// <summary>A call as the dispatcher took it, without its number and times.</summary>
    internal sealed record Call(
        string Nature, string Disposition, string Priority, string Address, string? Place, DemoOfficers.Officer Officer, string Caller,
        string Phone, string Comments);

    /// <summary>The calls that need a report. The simulator goes through them in turn and starts again, under new numbers.</summary>
    internal static readonly IReadOnlyList<Call> ForReport =
    [
        new("THEFT", ReportNeeded, "3", "2200 Harrow Ave", "Juniper Gate Storage", DemoOfficers.Ramirez, "Odell Tamsin", "972-555-0101",
            "RP says the lock on their unit was cut and a generator is gone. Last seen Sunday."),
        new("BURG VEH", ReportNeeded, "3", "930 E Marlow St", "Marlow Court Apartments", DemoOfficers.Chen, "Corliss Wren", "972-555-0102",
            "Passenger window broken overnight in the garage, level 2. Backpack and laptop taken. No suspect info."),
        new("VANDALISM", ReportNeeded, "4", "901 E Marlow St", "Lantern Hill Park", DemoOfficers.Thompson, "Parks night crew", "972-555-0103",
            "Spray paint on the pavilion and two benches. Crew will hold off cleaning until photos are taken."),
        new("FRAUD", ReportNeeded, "4", "1928 Harrow Ave", "Pecan Row Senior Living", DemoOfficers.Ramirez, "Imelda Frostburg", "972-555-0104",
            "RP bought gift cards for a caller who said they were from the power company. About $600. Has the receipts."),
        new("HIT RUN", ReportNeeded, "2", "15th St & K Ave", null, DemoOfficers.Chen, "Barnaby Holt", "972-555-0105",
            "Parked car struck. Other vehicle a white pickup, left westbound, partial plate from a witness. No injuries."),
        new("ASSAULT", ReportNeeded, "1", "1004 E Marlow St", "The Brass Finch Pub", DemoOfficers.Thompson, "Staff at the bar", "972-555-0106",
            "Two patrons pushing outside, one with a cut lip refused EMS. Both still there when units arrived."),
        new("THEFT", ReportNeeded, "3", "3513 E Wrenfield Blvd", "Harvest Lane Market", DemoOfficers.Ramirez, "Loss prevention", "972-555-0108",
            "One person left with a cart of detergent, not stopped. Store has video."),
        new("BURG VEH", ReportNeeded, "3", "1045 Marlow Pl", "Quarry Bend Apartments", DemoOfficers.Chen, "Hollis Marchetti", "972-555-0109",
            "Truck bed box pried open, hand tools missing. RP has serial numbers for some."),
        new("THEFT", ReportNeeded, "4", "1501 Quillwood St", "Cedar Elm Library", DemoOfficers.Thompson, "Sunniva Clark", "972-555-0110",
            "Bicycle taken from the rack by the north entrance while RP was inside. Cable lock cut."),
        new("VANDALISM", ReportNeeded, "4", "2300 E Wrenfield Blvd", "Cottonbell Pharmacy", DemoOfficers.Ramirez, "Store manager", "972-555-0111",
            "Drive-through window cracked by a thrown rock. Nobody hurt."),
        new("FRAUD", ReportNeeded, "4", "1200 E Marlow St", "Alder Flats Apartments", DemoOfficers.Chen, "Leocadia Byrne", "972-555-0112",
            "RP paid a deposit for a rental listing that turned out to be false. Has the messages and the transfer record."),
        new("THEFT", ReportNeeded, "3", "3601 E Dovetail St", "Redbud Corner Store", DemoOfficers.Thompson, "Clerk", "972-555-0113",
            "Driver left without paying for fuel, about $48. Clerk has the plate."),
    ];

    /// <summary>
    /// What a connection just turned on is sent, oldest first: most of a day's calls, of which five need a report. The first five
    /// of <see cref="ForReport"/>, among calls that need none, one of them about a child.
    /// </summary>
    internal static readonly IReadOnlyList<Call> Opening =
    [
        new("ALARM", NoReport, "2", "2200 Harrow Ave", "Juniper Gate Storage", DemoOfficers.Chen, "Alarm company", "972-555-0114",
            "Office door contact. Building secure, keyholder reset it."),
        ForReport[0],
        new("WELFARE CK", NoReport, "2", "1928 Harrow Ave", "Pecan Row Senior Living", DemoOfficers.Thompson, "Verity Oakes", "972-555-0116",
            "Daughter out of state could not reach a resident. Resident fine, phone was off the hook."),
        ForReport[1],
        new("DISTURB", GoneOnArrival, "3", "15th St & K Ave", null, DemoOfficers.Ramirez, "Passerby", "972-555-0117",
            "People arguing on the corner. Nobody there when units arrived."),
        ForReport[2],
        new(AboutChild, NoReport, "3", "1501 Quillwood St", "Cedar Elm Library", DemoOfficers.Chen, "Library staff", "972-555-0118",
            "Child about 10 waiting alone after closing. Parent arrived while the officer was there."),
        ForReport[3],
        new("ALARM", NoReport, "2", "2300 E Wrenfield Blvd", "Cottonbell Pharmacy", DemoOfficers.Ramirez, "Alarm company", "972-555-0119",
            "Motion alarm, stock room. A box had fallen, no entry."),
        ForReport[4],
        new("WELFARE CK", GoneOnArrival, "3", "901 E Marlow St", "Lantern Hill Park", DemoOfficers.Thompson, "Passerby", "972-555-0120",
            "Person asleep on a bench. Gone on arrival."),
        new("DISTURB", NoReport, "3", "1200 E Marlow St", "Alder Flats Apartments", DemoOfficers.Chen, "Neighbor", "972-555-0122",
            "Loud music. Turned down on contact."),
    ];

    /// <summary>
    /// What a connection put in test is sent: two calls the matching reads, and two of a nature nobody has matched, so test mode
    /// shows what it is for.
    /// </summary>
    internal static readonly IReadOnlyList<Call> Trial =
    [
        ForReport[0],
        new(NotMatched, NoReport, "4", "901 E Marlow St", "Lantern Hill Park", DemoOfficers.Ramirez, "Park visitor", "972-555-0123",
            "Drone flying low over the playground. Operator moved on when asked."),
        Opening[0],
        new(NotMatched, NoReport, "4", "15th St & K Ave", null, DemoOfficers.Chen, "Resident", "972-555-0124",
            "Drone hovering outside an upstairs window. Not there when units arrived."),
    ];

    /// <summary>A unit's call sign by the officer who answered.</summary>
    private static string UnitOf(DemoOfficers.Officer officer) => "2A" + officer.Badge[1..];

    /// <summary>The message of <paramref name="call"/> under <paramref name="number"/>, received by dispatch at <paramref name="received"/> (with the agency's offset).</summary>
    internal static byte[] Message(Call call, string number, DateTimeOffset received)
    {
        string At(int minutes) => received.AddMinutes(minutes).ToString("yyyy-MM-dd'T'HH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture);
        return JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?>
        {
            [Field.EventNumber] = number,
            [Field.EventId] = "NL-" + number,
            [Field.Revision] = 1,
            [Field.LastUpdate] = At(MinutesLong),
            [Field.CallReceived] = At(0),
            [Field.Dispatched] = At(2),
            [Field.EnRoute] = At(3),
            [Field.OnScene] = At(9),
            [Field.Cleared] = At(MinutesLong),
            [Field.Nature] = call.Nature,
            [Field.Priority] = call.Priority,
            [Field.Address] = call.Address,
            [Field.CommonName] = call.Place,
            [Field.City] = "Plano",
            [Field.Units] = UnitOf(call.Officer),
            [Field.Officers] = $"{call.Officer.LastName}, {call.Officer.FirstName[0]}",
            [Field.Badge] = call.Officer.Badge,
            [Field.Disposition] = call.Disposition,
            [Field.CallerName] = call.Caller,
            [Field.CallerPhone] = call.Phone,
            [Field.Comments] = call.Comments,
        });
    }

    /// <summary>How long after it was received a call is cleared: a call is sent once it is.</summary>
    internal const int MinutesLong = 34;
}
