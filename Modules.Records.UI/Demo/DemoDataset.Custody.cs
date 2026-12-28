using MediatR;
using Modules.Records.Application.Arrests.Affidavits;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;
using Modules.Records.Application.Narratives.Commands.ReleaseNarrativeLock;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Demo;

/// <summary>
/// What became of the demo's arrested people (post-MVP item 5, PR 4). Every time is counted from the arrest, and the arrests from the
/// seeding, so the clocks are live after every reset: the robbery's still runs, and the burglary's was met the morning after the arrest. The
/// juvenile's (<see cref="DemoJuvenileCustody"/>) is the one that shows a limit passed.
/// </summary>
internal static partial class DemoDataset
{
    internal const string CountyJail = "CollinCounty";
    private const string CityJail = "PlanoCity";
    private const string Hospital = "Cedar Elm Medical Center";
    private const string DemoMagistrate = "Hon. Linda Marsh";

    /// <summary>The jails the demo agency books people into: the list has no defaults, since each agency names its own.</summary>
    internal static readonly (string Value, string Label, int SortOrder)[] Jails =
        [(CountyJail, "Collin County Jail", 1), (CityJail, "Plano City Jail", 2)];

    /// <param name="Jail">A <see cref="Jails"/> value.</param>
    /// <param name="Booked">Hours after the arrest, as every time here; a warrant's finding of probable cause came before it.</param>
    /// <param name="OnWarrant">The burglary's: seen by a magistrate, and probable cause found, when its story says (<see cref="DemoBurglary"/>).</param>
    private sealed record CustodySeed(
        string Answer, string? Jail = null, string? Place = null, double? Booked = null, double? MedicalRelease = null, double? Magistrate = null,
        double? ProbableCause = null, double? Released = null, string? ReleaseMethod = null, bool Affidavit = true, bool OnWarrant = false);

    private static readonly Dictionary<string, CustodySeed> CustodySeeds = new()
    {
        // Held on the warrant, signed the day before; a magistrate saw him the next morning, and no bond was posted.
        ["carter-warrant"] = new(ArrestCustodyAnswers.Jail, CountyJail, Booked: 1.5, OnWarrant: true),
        ["reyes-robbery"] = new(ArrestCustodyAnswers.Jail, CountyJail, Booked: 1.2),
        ["doyle-assault"] = new(ArrestCustodyAnswers.Jail, CountyJail, Booked: 1, Magistrate: 14, ProbableCause: 14, Released: 19, ReleaseMethod: "SuretyBond"),
        // The laboratory has to tell marijuana from hemp before the case is filed.
        ["simmons-park"] = new(ArrestCustodyAnswers.ReleasedWithoutCharges, Released: 2.5, Affidavit: false),
    };

    /// <summary>
    /// A history arrest's: a person summoned was cited and let go; of the others most went to jail and bonded out in time, and some to
    /// the hospital or another agency. From the record number, since the history is seeded apart from the weeks. Every jail is the
    /// city's: the simulated jail is the county's (<see cref="DemoCountyJail"/>), and a year of people long since out must not be
    /// sent to it when the history is written while its rule is already live.
    /// </summary>
    private static CustodySeed HistoryCustody(string arrestType, long recordNumber)
    {
        if (arrestType == ArrestTypeCited)
            return new(ArrestCustodyAnswers.CitedAndReleased, Released: 0.5, Affidavit: false);
        // On a warrant, probable cause was found before the arrest.
        double? found = arrestType == "Warrant" ? -40 : null;
        return (recordNumber % 5) switch
        {
            0 => new(ArrestCustodyAnswers.Hospital, Place: Hospital, MedicalRelease: 20, Magistrate: 9, ProbableCause: found ?? 9, Released: 20,
                ReleaseMethod: "PersonalBond"),
            1 => new(ArrestCustodyAnswers.OtherAgency, Place: "Allen Police Department", Released: 2),
            var n => new(ArrestCustodyAnswers.Jail, CityJail, Booked: 1.3, Magistrate: 12, ProbableCause: found ?? 12, Released: 17,
                ReleaseMethod: n == 3 ? "CashBond" : "SuretyBond"),
        };
    }

    private const string ArrestTypeCited = "Summons";

    /// <summary>
    /// The demo's one sworn affidavit (post-MVP item 12, PR 2): the robbery's, whose person was arrested without a warrant and has not
    /// seen a magistrate yet, so it is what the magistrate will be handed.
    /// </summary>
    internal const string SwornAffidavitArrest = "reyes-robbery";

    /// <summary>What its officer swore to: the facts of the robbery's report, without the clerk's name.</summary>
    internal const string SwornStatement =
        "I am a peace officer of the State of Texas. I was dispatched to a robbery that had just occurred at Redbud Corner Store, 3601 E Dovetail St. " +
        "The clerk told me that a man came to the counter with one hand in his jacket pocket, said he had a gun and demanded the money in the register. " +
        "She was afraid of being shot and handed him about $180 in cash. He left on foot, westbound.\n\n" +
        "I found a man who matched the clerk's description two blocks west of the store. I was in uniform. I ordered him to stop, and he ran. I detained him after a short foot pursuit " +
        "and identified him as Anthony Reyes.\n\n" +
        "I found $180 in mixed bills in his jacket pocket. I found no weapon. The clerk was brought to where he was detained and identified him as the man who had robbed her.";

    private sealed partial class Seeder
    {
        private Task RecordCustodyAsync(ISender sender, Guid arrestId, CustodySeed s, TimeSpan arrestedAgo)
        {
            CustodyTime? At(double? hoursAfter) => hoursAfter is { } hours ? Before(arrestedAgo - Hours(hours)) : null;
            CustodyTime Before(TimeSpan ago)
            {
                var time = AgoAgencyLocal(ago);
                return new(time.Local, time.ChoiceIn(DemoZone));
            }
            var arrestedAt = Ago(arrestedAgo);
            return sender.Send(new SaveArrestCustodyCommand(
                arrestId, ExpectedVersion: null, s.Answer,
                FacilityId: Pick(PicklistTypes.BookingFacility, s.Jail),
                PlaceName: s.Place,
                BookedAt: At(s.Booked),
                MedicalReleaseAt: At(s.MedicalRelease),
                MagistrateAt: s.OnWarrant ? Before(_now - DemoBurglary.SeenByMagistrateUtc(arrestedAt)) : At(s.Magistrate),
                MagistrateName: s.Magistrate is null && !s.OnWarrant ? null : DemoMagistrate,
                ProbableCauseAt: s.OnWarrant ? Before(_now - DemoBurglary.WarrantSignedUtc(arrestedAt)) : At(s.ProbableCause),
                ReleasedAt: At(s.Released),
                ReleaseMethodId: Pick(PicklistTypes.CustodyReleaseMethod, s.ReleaseMethod),
                AffidavitWritten: s.Affidavit,
                ForeignNational: false,
                EntryTimeZoneId: DemoZoneId));
        }

        /// <summary>
        /// Writes the affidavit as its officer does, prints it, and marks that print as sworn to before the sergeant, in the minute it
        /// is printed: a time before the print's own could not be.
        /// </summary>
        private async Task SwearAffidavitAsync(ISender sender, Guid arrestId)
        {
            var id = await sender.Send(new StartArrestAffidavitCommand(arrestId));
            var statement = (await sender.Send(new GetArrestAffidavitsQuery(arrestId)))!.Affidavits.Single(a => a.Id == id).Statement;
            await sender.Send(new AcquireNarrativeLockCommand(statement.Id));
            await sender.Send(new UpdateNarrativeContentCommand(statement.Id, statement.Title, SwornStatement, statement.Version));
            await sender.Send(new ReleaseNarrativeLockCommand(statement.Id));

            var print = await sender.Send(new PrintArrestAffidavitCommand(arrestId, id));
            var now = AgencyLocalTime.FromUtc(DateTime.UtcNow, DemoZone);
            await sender.Send(new MarkArrestAffidavitSwornCommand(
                arrestId, id, print.FileId ?? throw new InvalidOperationException("The demo's affidavit printed as a draft."),
                new CustodyTime(now.Local.Date + new TimeSpan(now.Local.Hour, now.Local.Minute, 0), now.ChoiceIn(DemoZone)),
                OathGiverName: $"Sgt. {DemoOfficers.Thompson.FirstName} {DemoOfficers.Thompson.LastName}", OathGiverTitle: "Peace Officer",
                EntryTimeZoneId: DemoZoneId));
        }
    }
}
