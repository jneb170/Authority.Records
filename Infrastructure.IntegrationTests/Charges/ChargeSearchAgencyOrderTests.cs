using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Charges.Commands.UpdateCharge;
using Modules.Records.Application.Charges.Queries.SearchCharges;
using Modules.Records.Application.Charges.SearchEntries;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Charges;

/// <summary>
/// The order a picker lists charges in adjusts to the agency (post-MVP item 11, <c>Documents/specs/charge-search.md</c>, "The
/// agency's order"): its own use of the last 12 months in doubling steps, then the charges it moved up, then the state's
/// starting order; and the agency's own shorthand over the supplied list. Through the whole pipeline, with the application's
/// one cache of the day's use and a clock the test moves: it is noon on 20 November 2026 in the agency's zone, so the 12
/// months are 20 November 2025 to 19 November 2026.
/// </summary>
public sealed class ChargeSearchAgencyOrderTests : MasterIndexHarness
{
    private static readonly DateOnly ListDate = new(2025, 9, 1);

    /// <summary>A wall-clock time inside the 12 months.</summary>
    private static readonly DateTime LastMonth = new(2026, 10, 15, 14, 0, 0);

    private readonly Clock _clock = new() { Now = new DateTime(2026, 11, 20, 18, 0, 0, DateTimeKind.Utc) };
    private int _numbers;

    private sealed class Clock : TimeProvider
    {
        public DateTime Now { get; set; }
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<TimeProvider>(_ => _clock);

    // ----- The starting order, and the charges moved up -----

    [Fact]
    public async Task AnAgencyWithNoRecords_GetsTheStatesStartingOrder()
    {
        await AddAsync(
            Agency("Abandoned Vehicle", "TRC", "683.002"),
            Dps("22990011", "BURGLARY OF VEHICLE", "PC", "30.04(d)(2)(A)", OffenseLevel.ClassAMisdemeanor),
            Dps("54040009", "DRIVING WHILE INTOXICATED", "PC", "49.04(b)", OffenseLevel.ClassBMisdemeanor));

        // An empty box lists the common charges first, in the supplied order (DWI before BMV), then the rest by name.
        Assert.Equal(["DRIVING WHILE INTOXICATED", "BURGLARY OF VEHICLE", "Abandoned Vehicle"], await NamesAsync(""));
    }

    [Fact]
    public async Task AChargeMovedUp_ComesAboveTheStartingOrder_AndTheAgencyOrdersThem()
    {
        var abandoned = Agency("Abandoned Vehicle", "TRC", "683.002");
        var zoning = Agency("Zoning Violation", "LGC", "211.012");
        await AddAsync(
            abandoned, zoning,
            Dps("54040009", "DRIVING WHILE INTOXICATED", "PC", "49.04(b)", OffenseLevel.ClassBMisdemeanor));

        var zoningEntry = await Send(new MoveChargeUpCommand(zoning.Id));
        Assert.Equal(["Zoning Violation", "DRIVING WHILE INTOXICATED", "Abandoned Vehicle"], await NamesAsync(""));

        var abandonedEntry = await Send(new MoveChargeUpCommand(abandoned.Id));
        Assert.Equal(["Zoning Violation", "Abandoned Vehicle", "DRIVING WHILE INTOXICATED"], await NamesAsync(""));

        await Send(new OrderMovedUpChargesCommand([abandonedEntry, zoningEntry]));
        Assert.Equal(["Abandoned Vehicle", "Zoning Violation", "DRIVING WHILE INTOXICATED"], await NamesAsync(""));
        var list = await Send(new GetChargeSearchListQuery());
        Assert.Equal(
            [(1, "Abandoned Vehicle", "TRC 683.002", (Guid?)abandoned.Id), (2, "Zoning Violation", "LGC 211.012", zoning.Id)],
            list.MovedUp.Select(m => (m.Place, m.OffenseName, m.Statute!, m.ChargeId)));

        // Taking the first off closes the places up.
        await Send(new RemoveChargeSearchEntryCommand(abandonedEntry));
        Assert.Equal([(1, "Zoning Violation")], (await Send(new GetChargeSearchListQuery())).MovedUp.Select(m => (m.Place, m.OffenseName)));
        Assert.Equal(["Zoning Violation", "DRIVING WHILE INTOXICATED", "Abandoned Vehicle"], await NamesAsync(""));
    }

    [Fact]
    public async Task MovingUp_RefusesTheSameChargeTwice_AnOrderThatNamesNotAll_AndAChargeSwitchedOff()
    {
        var abandoned = Agency("Abandoned Vehicle", "TRC", "683.002");
        var zoning = Agency("Zoning Violation", "LGC", "211.012");
        var off = Agency("Old Ordinance", "LGC", "1.01");
        off.Deactivate();
        await AddAsync(abandoned, zoning, off);

        var first = await Send(new MoveChargeUpCommand(abandoned.Id));
        await Send(new MoveChargeUpCommand(zoning.Id));

        var twice = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new MoveChargeUpCommand(abandoned.Id)));
        Assert.Contains("already moved up", twice.Message);
        var half = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new OrderMovedUpChargesCommand([first])));
        Assert.Contains("have changed", half.Message);
        var switchedOff = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new MoveChargeUpCommand(off.Id)));
        Assert.Contains("switched off", switchedOff.Message);
    }

    /// <summary>A charge moved up stays so when its own row is renamed or given another statute, and the audit log says it.</summary>
    [Fact]
    public async Task AChargeMovedUp_StaysSo_WhenItsRowIsRenamed_OrGivenAnotherStatute()
    {
        var abandoned = Agency("Abandoned Vehicle", "TRC", "683.002");
        var zoning = Agency("Zoning Violation", "LGC", "211.012");
        await AddAsync(abandoned, zoning);
        var entry = await Send(new MoveChargeUpCommand(zoning.Id));

        await Send(Renamed(zoning, "Zoning Ordinance Violation", "LGC", "211.0125"));

        Assert.Equal(["Zoning Ordinance Violation", "Abandoned Vehicle"], await NamesAsync(""));
        var line = Assert.Single((await Send(new GetChargeSearchListQuery())).MovedUp);
        Assert.Equal((entry, 1, "Zoning Ordinance Violation", "LGC 211.0125", (Guid?)zoning.Id),
            (line.EntryId, line.Place, line.OffenseName, line.Statute!, line.ChargeId));

        // A change of neither name, statute nor code writes nothing of the line.
        await Send(Renamed(zoning, "Zoning Ordinance Violation", "LGC", "211.0125"));
        await using var db = CreateDb();
        var followed = Assert.Single(await db.AuditLogReadModels.AsNoTracking()
            .Where(r => r.EventType == ChargeSearchChangeRows.EventType && r.ActionType == "Updated").ToListAsync());
        Assert.Equal("Charge \"Zoning Ordinance Violation\" stays moved up the pickers; it was \"Zoning Violation\".", followed.Message);
    }

    /// <summary>The line stays with a row that still is what it names, and never becomes a second line for one charge.</summary>
    [Fact]
    public async Task ARenamedCharge_TakesNoLineOfAnotherRow()
    {
        var zoning = Agency("Zoning Violation", "LGC", "211.012");
        var namesake = new Charge(
            JurisdictionId, AgencyA, UsStates.Texas, "Zoning Violation", "", "", "", "90J", OffenseLevel.ClassCMisdemeanor,
            OffenseLevel.ClassCMisdemeanor.IsFineOnly(), "LGC", "211.012");
        var abandoned = Agency("Abandoned Vehicle", "TRC", "683.002");
        await AddAsync(zoning, namesake, abandoned);
        await Send(new MoveChargeUpCommand(zoning.Id));
        await Send(new MoveChargeUpCommand(abandoned.Id));

        await Send(Renamed(zoning, "Zoning, Repeat", "LGC", "211.012"));
        Assert.Equal([("Zoning Violation", (Guid?)namesake.Id), ("Abandoned Vehicle", abandoned.Id)],
            (await Send(new GetChargeSearchListQuery())).MovedUp.Select(m => (m.OffenseName, m.ChargeId)));

        // Renamed to what the other line names: that line has it, and the older one says that its charge is gone.
        await Send(Renamed(namesake, "Abandoned Vehicle", "TRC", "683.002"));
        var after = (await Send(new GetChargeSearchListQuery())).MovedUp;
        Assert.Equal([("Zoning Violation", false), ("Abandoned Vehicle", true)], after.Select(m => (m.OffenseName, m.ChargeId is not null)));
    }

    /// <summary>Two people move up two charges at the same moment: both get the same place, and the page and the pickers agree on the order.</summary>
    [Fact]
    public async Task TwoChargesThatShareAPlace_AreInOneOrder_OnThePageAndInThePickers()
    {
        // By name and by the starting order Alpha is first; by key, the statute decides.
        var alpha = Agency("Offense Alpha", "PC", "99.009");
        var bravo = Agency("Offense Bravo", "PC", "99.001");
        await AddAsync(alpha, bravo);
        await using (var db = CreateDb())
        {
            foreach (var c in new[] { alpha, bravo })
                db.ChargeSearchEntries.Add(ChargeSearchEntry.MovedUp(JurisdictionId, AgencyA, null, c.StatuteCode, c.StatuteCitation, c.OffenseName, 1, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        var listed = (await Send(new GetChargeSearchListQuery())).MovedUp;
        Assert.Equal(["Offense Bravo", "Offense Alpha"], listed.Select(m => m.OffenseName));
        Assert.Equal(["Offense Bravo", "Offense Alpha"], await NamesAsync("offense"));

        // Put in order again, each has a place of its own.
        await Send(new OrderMovedUpChargesCommand(listed.Reverse().Select(m => m.EntryId).ToList()));
        Assert.Equal([(1, "Offense Alpha"), (2, "Offense Bravo")],
            (await Send(new GetChargeSearchListQuery())).MovedUp.Select(m => (m.Place, m.OffenseName)));
    }

    /// <summary>One over the limit, as two people at the same moment can leave it, is still a list that can be ordered.</summary>
    [Fact]
    public void AListOneOverTheLimit_CanStillBeOrdered()
    {
        var validator = new OrderMovedUpChargesCommandValidator();
        List<Guid> Ids(int count) => Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToList();

        Assert.True(validator.Validate(new OrderMovedUpChargesCommand(Ids(ChargeSearchEntry.MaxMovedUp + 1))).IsValid);
        Assert.False(validator.Validate(new OrderMovedUpChargesCommand(Ids((2 * ChargeSearchEntry.MaxMovedUp) + 1))).IsValid);
    }

    // ----- The agency's own use -----

    [Fact]
    public async Task NineRecords_ChangeNothing()
    {
        var (_, bravo) = await AlphaAndBravoAsync();
        await UseAsync(bravo, arrests: 5, citations: 3, incidents: 1);

        Assert.Equal(["Offense Alpha", "Offense Bravo"], await NamesAsync("offense"));
    }

    [Fact]
    public async Task TenRecords_OfArrestsCitationsAndIncidentsTogether_PutAChargeFirst()
    {
        var (_, bravo) = await AlphaAndBravoAsync();
        await UseAsync(bravo, arrests: 5, citations: 3, incidents: 2);

        Assert.Equal(["Offense Bravo", "Offense Alpha"], await NamesAsync("offense"));
        // Above a charge the agency moved up and above the state's common charges too: its own use comes first.
        Assert.Equal("Offense Bravo", (await NamesAsync(""))[0]);
    }

    /// <summary>Use counts in doubling steps (10, 20, 40, 80), so two charges used about as much keep their order.</summary>
    [Theory]
    [InlineData(41, 45, "Offense Alpha")] // one step (40 to 79): the name decides
    [InlineData(39, 41, "Offense Bravo")] // 20 to 39 against 40 to 79
    [InlineData(45, 80, "Offense Bravo")] // 40 to 79 against 80 and over
    public async Task UseCountsInDoublingSteps(int alphaRecords, int bravoRecords, string first)
    {
        var (alpha, bravo) = await AlphaAndBravoAsync();
        await UseAsync(alpha, arrests: alphaRecords / 2, citations: alphaRecords - alphaRecords / 2);
        await UseAsync(bravo, arrests: bravoRecords / 2, citations: bravoRecords - bravoRecords / 2);

        Assert.Equal(first, (await NamesAsync("offense"))[0]);
    }

    [Fact]
    public async Task ARecordEnteredAtNoon_MovesNothingUntilTheNextDay()
    {
        var (_, bravo) = await AlphaAndBravoAsync();
        Assert.Equal(["Offense Alpha", "Offense Bravo"], await NamesAsync("offense")); // the day's order is worked out

        await UseAsync(bravo, arrests: 10);
        Assert.Equal(["Offense Alpha", "Offense Bravo"], await NamesAsync("offense"));

        _clock.Now = _clock.Now.AddDays(1);
        Assert.Equal(["Offense Bravo", "Offense Alpha"], await NamesAsync("offense"));
    }

    [Fact]
    public async Task TodaysRecords_CountFromTomorrow()
    {
        var (_, bravo) = await AlphaAndBravoAsync();
        await UseAsync(bravo, arrests: 10, on: new DateTime(2026, 11, 20, 9, 0, 0));

        Assert.Equal(["Offense Alpha", "Offense Bravo"], await NamesAsync("offense")); // whole days, ending yesterday

        _clock.Now = _clock.Now.AddDays(1);
        Assert.Equal(["Offense Bravo", "Offense Alpha"], await NamesAsync("offense"));
    }

    /// <summary>
    /// A record is dated by its own date, never by when the charge was linked: old arrests typed in or imported today (their
    /// links are all of today) are not this year's work. The day before the 12 months begin is as old as any.
    /// </summary>
    [Fact]
    public async Task OldRecordsLinkedToday_DoNotCount()
    {
        var (_, bravo) = await AlphaAndBravoAsync();
        await UseAsync(bravo, arrests: 6, citations: 6, on: new DateTime(2024, 5, 1, 9, 0, 0));
        await UseAsync(bravo, arrests: 6, citations: 6, incidents: 2, on: new DateTime(2025, 11, 19, 23, 0, 0));

        Assert.Equal(["Offense Alpha", "Offense Bravo"], await NamesAsync("offense"));
    }

    /// <summary>An incident is dated by when it occurred where that is recorded, and by when it was reported where not.</summary>
    [Fact]
    public async Task AnIncident_IsDatedByWhenItOccurred()
    {
        var (alpha, bravo) = await AlphaAndBravoAsync();
        // Reported last month, occurred two years ago: old conduct.
        await UseAsync(alpha, incidents: 10, on: LastMonth, occurred: new DateTime(2024, 10, 1, 12, 0, 0, DateTimeKind.Utc));
        Assert.Equal(["Offense Alpha", "Offense Bravo"], await NamesAsync("offense"));

        // Occurred last month.
        await UseAsync(bravo, incidents: 10, on: LastMonth, occurred: new DateTime(2026, 10, 14, 12, 0, 0, DateTimeKind.Utc));
        _clock.Now = _clock.Now.AddDays(1);
        Assert.Equal(["Offense Bravo", "Offense Alpha"], await NamesAsync("offense"));
    }

    /// <summary>
    /// Use is counted by the state's code, not by the catalog row: when a new list replaces a code's row, the new row keeps
    /// the place the old row's records earned.
    /// </summary>
    [Fact]
    public async Task Use_SurvivesANewVersionOfTheStatesList()
    {
        var old = Dps("54040009", "DRIVING WHILE INTOXICATED", "PC", "49.04(b)", OffenseLevel.ClassBMisdemeanor);
        await AddAsync(old, Dps("23990191", "THEFT PROP <$100", "PC", "31.03(e)(1)", OffenseLevel.ClassCMisdemeanor));
        Assert.Equal(["THEFT PROP <$100", "DRIVING WHILE INTOXICATED"], await NamesAsync("")); // the starting order

        await UseAsync(old, arrests: 10);
        await using (var db = CreateDb())
        {
            var row = await db.Charges.SingleAsync(c => c.Id == old.Id);
            row.EndEffectivePeriod(new DateOnly(2026, 11, 1));
            db.Charges.Add(Charge.FromDpsList(JurisdictionId, AgencyA, "54040009", "DRIVING WHILE INTOXICATED BAC>=0.08", "PC", "49.04(b)",
                OffenseLevel.ClassBMisdemeanor, 21, new DateOnly(2026, 11, 1)));
            await db.SaveChangesAsync();
        }

        _clock.Now = _clock.Now.AddDays(1);
        Assert.Equal(["DRIVING WHILE INTOXICATED BAC>=0.08", "THEFT PROP <$100"], await NamesAsync(""));
    }

    [Fact]
    public async Task AnotherAgencysRecordsAndLines_NeverCount()
    {
        var (_, bravo) = await AlphaAndBravoAsync();
        // The same two charges in the other agency, which uses and moves up Bravo, and switches "dwi" off.
        ActAs(UserB, AgencyB);
        var theirBravo = Agency("Offense Bravo", "PC", "99.002", agencyId: AgencyB);
        await AddAsync(Agency("Offense Alpha", "PC", "99.001", agencyId: AgencyB), theirBravo);
        await UseAsync(theirBravo, arrests: 10, citations: 10, incidents: 2, agencyId: AgencyB);
        var theirEntry = await Send(new MoveChargeUpCommand(theirBravo.Id));
        Assert.Equal(["Offense Bravo", "Offense Alpha"], await NamesAsync("offense"));

        ActAs(UserA, AgencyA);
        Assert.Equal(["Offense Alpha", "Offense Bravo"], await NamesAsync("offense"));
        Assert.Empty((await Send(new GetChargeSearchListQuery())).MovedUp);

        // Their line is not this agency's to change, and their charge not this agency's to move up.
        var remove = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RemoveChargeSearchEntryCommand(theirEntry)));
        Assert.Equal("Charge search line not found.", remove.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new MoveChargeUpCommand(theirBravo.Id)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new OrderMovedUpChargesCommand([theirEntry])));
        Assert.NotEqual(bravo.Id, theirBravo.Id);
    }

    /// <summary>
    /// The order is the agency's, the same whoever asks: records outside what a reader may open count as for anybody else, or
    /// the order would tell each reader what is kept from them.
    /// </summary>
    [Fact]
    public async Task TheOrderIsTheSame_ForAReaderWhoMayNotOpenTheRecords()
    {
        var (_, bravo) = await AlphaAndBravoAsync();
        await UseAsync(bravo, arrests: 10);

        ActAs(UserB, AgencyA);
        ActWith(Permissions.All.ToHashSet(), new Dictionary<string, PermissionScope> { [Permissions.ArrestRead] = PermissionScope.Own });
        await using (var db = CreateDb())
            Assert.Equal(0, await db.Arrests.CountAsync()); // this reader sees none of them

        Assert.Equal(["Offense Bravo", "Offense Alpha"], await NamesAsync("offense"));
    }

    /// <summary>
    /// A restricted record counts for nobody, whoever asks: with nine a reader can count and one they cannot see, a charge that
    /// moved up would tell them of the tenth.
    /// </summary>
    [Theory]
    [InlineData(RestrictableRecordTypes.Arrest, true)]
    [InlineData(RestrictableRecordTypes.Arrest, false)]
    [InlineData(RestrictableRecordTypes.Citation, true)]
    [InlineData(RestrictableRecordTypes.Citation, false)]
    [InlineData(RestrictableRecordTypes.Incident, true)]
    [InlineData(RestrictableRecordTypes.Incident, false)]
    public async Task ARestrictedRecord_IsNotCounted_ForAnybody(string recordType, bool readerQualifies)
    {
        var (_, bravo) = await AlphaAndBravoAsync();
        var records = await UseAsync(
            bravo,
            arrests: recordType == RestrictableRecordTypes.Arrest ? 10 : 0,
            citations: recordType == RestrictableRecordTypes.Citation ? 10 : 0,
            incidents: recordType == RestrictableRecordTypes.Incident ? 10 : 0);
        await SealAsync(recordType, records[0]);
        if (!readerQualifies)
            ActWith(Permissions.All.Except([Permissions.RestrictedSealed]).ToHashSet());

        Assert.Equal(["Offense Alpha", "Offense Bravo"], await NamesAsync("offense"));
    }

    // ----- The agency's shorthand -----

    [Fact]
    public async Task ASuppliedShorthand_CanBeSwitchedOff_Replaced_AndPutBack()
    {
        await AddAsync(
            Dps("54040009", "DRIVING WHILE INTOXICATED", "PC", "49.04(b)", OffenseLevel.ClassBMisdemeanor),
            Agency("Public Intoxication", "PC", "49.02", OffenseLevel.ClassCMisdemeanor));
        Assert.Equal(["DRIVING WHILE INTOXICATED"], await NamesAsync("dwi"));
        var supplied = Line(await Send(new GetChargeSearchListQuery()), "DWI");
        Assert.Equal((null, ChargeShorthandSources.Supplied, true, 1, "Driving while intoxicated"), // as the picker names it
            (supplied.EntryId, supplied.Source, supplied.IsEnabled, supplied.ChargesFound, supplied.FirstFound));

        // Switched off: the words find only what they find as words, here nothing.
        var entryId = await Send(new AddChargeShorthandCommand("D.W.I.", null, IsEnabled: false));
        Assert.Empty(await NamesAsync("dwi"));
        var off = Line(await Send(new GetChargeSearchListQuery()), "DWI");
        Assert.Equal((entryId, ChargeShorthandSources.Changed, false), (off.EntryId, off.Source, off.IsEnabled));
        // It has no meaning of its own, which is how the screen knows that taking it away puts the supplied one back.
        Assert.Empty(off.Finds);
        Assert.NotEmpty(off.SuppliedFinds!);
        Assert.Equal((1, "Driving while intoxicated"), (off.ChargesFound, off.FirstFound));

        // The same words with the agency's own meaning replace the supplied one.
        await Send(new UpdateChargeShorthandCommand(entryId, ["PC 49.02"], IsEnabled: true));
        Assert.Equal(["Public Intoxication"], await NamesAsync("dwi"));
        var changed = Line(await Send(new GetChargeSearchListQuery()), "DWI");
        Assert.Equal((ChargeShorthandSources.Changed, true, 1, "Public Intoxication"),
            (changed.Source, changed.IsEnabled, changed.ChargesFound, changed.FirstFound));
        Assert.Equal(["PC 49.02"], changed.Finds);

        // Removing the agency's line puts the supplied one back.
        await Send(new RemoveChargeSearchEntryCommand(entryId));
        Assert.Equal(["DRIVING WHILE INTOXICATED"], await NamesAsync("dwi"));
    }

    [Fact]
    public async Task AnAgencysOwnShorthand_FindsItsCharges_AndSaysWhenItFindsNone()
    {
        await AddAsync(
            Agency("Accident Involving Damage to Vehicle", "TRC", "550.022"),
            Agency("Wrecker Without Permit", "OC", "2308.101"));

        await Send(new AddChargeShorthandCommand("Wreck", ["TRC 550.022"]));
        await Send(new AddChargeShorthandCommand("ghost", ["PC 99.99"]));

        // The shorthand's charge first; the row the word itself finds is still listed.
        Assert.Equal(["Accident Involving Damage to Vehicle", "Wrecker Without Permit"], await NamesAsync("wreck"));
        var list = await Send(new GetChargeSearchListQuery());
        var wreck = Line(list, "Wreck");
        Assert.Equal((ChargeShorthandSources.Own, 1, "Accident Involving Damage to Vehicle"), (wreck.Source, wreck.ChargesFound, wreck.FirstFound));
        Assert.Equal(0, Line(list, "ghost").ChargesFound);
        Assert.True(list.HasSuppliedList);
        Assert.True(list.TakesStateCodes);

        var twice = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new AddChargeShorthandCommand(" WRECK. ", ["PC 30.04"])));
        Assert.Contains("already has a line", twice.Message);
        var nothing = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new AddChargeShorthandCommand("zzz", null, IsEnabled: false)));
        Assert.Contains("Only a supplied shorthand", nothing.Message);
    }

    [Theory]
    [InlineData("", "PC 30.04")] // no words
    [InlineData("wreck", "burglary of a vehicle")] // a name: neither a statute nor a state code
    [InlineData("wreck", "")] // on, and finds nothing
    public async Task AShorthand_ThatIsNotOne_IsRefused(string words, string finds)
    {
        var refused = await Assert.ThrowsAnyAsync<Exception>(() =>
            Send(new AddChargeShorthandCommand(words, finds.Length == 0 ? [] : [finds])));

        Assert.IsNotType<InvalidOperationException>(refused); // by the validator, with the field named
        await using var db = CreateDb();
        Assert.Equal(0, await db.ChargeSearchEntries.CountAsync());
    }

    /// <summary>
    /// Two administrators add the same line at the same moment: both pass the check, and the later save is refused as if it
    /// had come after, not failed.
    /// </summary>
    [Fact]
    public async Task TheSameLineAddedByTwoAtOnce_IsRefusedForTheLater()
    {
        var (alpha, _) = await AlphaAndBravoAsync();
        await using var later = CreateDb();
        var line = ChargeSearchEntry.Shorthand(JurisdictionId, AgencyA, "wreck", [ChargeTarget.Statute("TRC", "550.022")], true, DateTime.UtcNow);
        later.ChargeSearchEntries.Add(line);
        var moved = ChargeSearchEntry.MovedUp(JurisdictionId, AgencyA, null, alpha.StatuteCode, alpha.StatuteCitation, alpha.OffenseName, 1, DateTime.UtcNow);
        await Send(new AddChargeShorthandCommand("Wreck", ["TRC 550.022"]));
        await Send(new MoveChargeUpCommand(alpha.Id));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ChargeSearchSaves.SaveNewAsync(later, line, "already there", CancellationToken.None));
        Assert.Equal("already there", refused.Message);

        await using var again = CreateDb();
        again.ChargeSearchEntries.Add(moved);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ChargeSearchSaves.SaveNewAsync(again, moved, "already there", CancellationToken.None));
    }

    /// <summary>Two administrators change one line at once: the later is refused, so no change row says it was what it no longer was.</summary>
    [Fact]
    public async Task OneLineChangedByTwoAtOnce_IsRefusedForTheLater()
    {
        var entryId = await Send(new AddChargeShorthandCommand("Wreck", ["TRC 550.022"]));
        await using var later = CreateDb();
        var line = await later.ChargeSearchEntries.SingleAsync(e => e.Id == entryId);

        _clock.Now = _clock.Now.AddMinutes(1);
        await Send(new UpdateChargeShorthandCommand(entryId, ["TRC 550.021"], IsEnabled: true));

        line.SetShorthand([ChargeTarget.Statute("TRC", "550.024")], true, DateTime.UtcNow);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => later.SaveChangesAsync());
        Assert.Equal(["TRC 550.021"], Line(await Send(new GetChargeSearchListQuery()), "Wreck").Finds);
    }

    /// <summary>
    /// The audit log keeps what each line was and became: the list itself keeps neither, and a line taken off is deleted.
    /// </summary>
    [Fact]
    public async Task EveryChange_IsAChangeRow_SayingWhatItWasAndBecame()
    {
        var (alpha, bravo) = await AlphaAndBravoAsync();
        var line = await Send(new AddChargeShorthandCommand("Quokka", ["PC 77.77"]));
        await Send(new UpdateChargeShorthandCommand(line, ["PC 88.88", "PC 99.001"], IsEnabled: true));
        await Send(new UpdateChargeShorthandCommand(line, ["PC 88.88", "PC 99.001"], IsEnabled: true)); // the same again: no change
        await Send(new UpdateChargeShorthandCommand(line, ["PC 88.88", "PC 99.001"], IsEnabled: false));
        await Send(new RemoveChargeSearchEntryCommand(line));
        var first = await Send(new MoveChargeUpCommand(alpha.Id));
        var second = await Send(new MoveChargeUpCommand(bravo.Id));
        await Send(new OrderMovedUpChargesCommand([second, first]));
        await Send(new OrderMovedUpChargesCommand([second, first])); // the same again: no change
        await Send(new RemoveChargeSearchEntryCommand(second));

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.AsNoTracking()
            .Where(r => r.EventType == ChargeSearchChangeRows.EventType).OrderBy(r => r.OccurredOnUtc).ToListAsync();
        Assert.Equal(
        [
            "Charge shorthand \"Quokka\" added: finds PC 77.77.",
            "Charge shorthand \"Quokka\" changed: finds PC 88.88, PC 99.001; it was: finds PC 77.77.",
            "Charge shorthand \"Quokka\" changed: finds PC 88.88, PC 99.001, switched off; it was: finds PC 88.88, PC 99.001.",
            "Charge shorthand \"Quokka\" removed. It was: finds PC 88.88, PC 99.001, switched off.",
            "Charge \"Offense Alpha\" moved up the pickers, place 1.",
            "Charge \"Offense Bravo\" moved up the pickers, place 2.",
            "The order of the 2 charges moved up the pickers changed.",
            "Charge \"Offense Bravo\" no longer moved up the pickers.",
        ], rows.Select(r => r.Message));
        Assert.All(rows, r => Assert.Equal((AgencyA, UserA, "ChargeSearchEntry"), (r.AgencyId!.Value, r.UserId!.Value, r.RecordType)));
        Assert.All(rows.Take(4), r => Assert.Equal(line, r.AggregateId));
        Assert.Contains("PC 77.77", rows[1].Payload);
        Assert.Matches("Offense Bravo.*Offense Alpha", rows[6].Payload);
    }

    // ----- Another state -----

    /// <summary>
    /// The supplied list is Texas's: an agency of another state gets no Texas shorthand, name or grade, only what it adds
    /// itself, by statute (it has no list of state codes).
    /// </summary>
    [Fact]
    public async Task AnAgencyOfAnotherState_GetsNoTexasList_OnlyItsOwn()
    {
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.AgencyState, "WA"));
            await db.SaveChangesAsync();
        }
        await AddAsync(
            Agency("Driving Under the Influence", "RCW", "46.61.502", OffenseLevel.MisdemeanorUnspecified, state: "WA"),
            Agency("Theft in the Third Degree", "RCW", "9A.56.050", OffenseLevel.MisdemeanorUnspecified, state: "WA"),
            // Texas rows left in the catalog are no other state's law: no picker there offers them.
            Dps("54040009", "DRIVING WHILE INTOXICATED", "PC", "49.04(b)", OffenseLevel.ClassBMisdemeanor));

        Assert.Empty(await NamesAsync("dwi"));
        var theft = Assert.Single(await SearchAsync("theft"));
        Assert.Equal(("Theft in the Third Degree", null, null, false),
            (theft.OffenseName, theft.ReadableName, theft.SuggestedForValue, theft.GradedByValue));
        Assert.Equal(["Driving Under the Influence", "Theft in the Third Degree"], await NamesAsync(""));
        var list = await Send(new GetChargeSearchListQuery());
        Assert.Equal((false, false, 0), (list.HasSuppliedList, list.TakesStateCodes, list.Shorthands.Count));

        await Send(new AddChargeShorthandCommand("DUI", ["RCW 46.61.502"]));
        Assert.Equal(["Driving Under the Influence"], await NamesAsync("dui"));
        var code = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new AddChargeShorthandCommand("bmv", ["22990011"])));
        Assert.Contains("publishes no list of offense codes", code.Message);
    }

    // ----- The filters stay the gate -----

    /// <summary>Shorthand and a value never bring back a row the picker's filters refused: a citation takes fine-only charges.</summary>
    [Fact]
    public async Task TheCitationPicker_OffersOnlyChargesACitationTakes()
    {
        await AddAsync(
            Dps("23990191", "THEFT PROP <$100", "PC", "31.03(e)(1)", OffenseLevel.ClassCMisdemeanor),
            Dps("23990193", "THEFT PROP >=$750<$2,500", "PC", "31.03(e)(3)", OffenseLevel.ClassAMisdemeanor));

        Assert.Equal(["THEFT PROP <$100", "THEFT PROP >=$750<$2,500"], await NamesAsync("theft"));

        var onACitation = Assert.Single(await SearchAsync("theft", citationEligibleOnly: true));
        Assert.Equal("THEFT PROP <$100", onACitation.OffenseName);
        // $900 is the Class A row's, which a citation does not take: the row offered stays, and says that it is not for $900.
        var notForIt = Assert.Single(await SearchAsync("theft 900", citationEligibleOnly: true));
        Assert.Equal(("THEFT PROP <$100", null, 900m), (notForIt.OffenseName, notForIt.SuggestedForValue, notForIt.NotForValue));
        Assert.Equal(50m, Assert.Single(await SearchAsync("theft 50", citationEligibleOnly: true)).SuggestedForValue);
        // On an arrest the value's row comes first and says so.
        var onAnArrest = await SearchAsync("theft 900");
        Assert.Equal(("THEFT PROP >=$750<$2,500", 900m), (onAnArrest[0].OffenseName, onAnArrest[0].SuggestedForValue));
    }

    /// <summary>For an older offense date a shorthand finds the row in effect then, as every search does.</summary>
    [Fact]
    public async Task AnOlderOffenseDate_GetsTheRowInEffectThen()
    {
        var old = Dps("54040009", "DRIVING WHILE INTOXICATED", "PC", "49.04(b)", OffenseLevel.ClassBMisdemeanor);
        old.EndEffectivePeriod(new DateOnly(2026, 6, 1));
        await AddAsync(old, Charge.FromDpsList(JurisdictionId, AgencyA, "54040009", "DRIVING WHILE INTOXICATED BAC>=0.08", "PC", "49.04(b)",
            OffenseLevel.ClassBMisdemeanor, 21, new DateOnly(2026, 6, 1)));

        Assert.Equal(["DRIVING WHILE INTOXICATED BAC>=0.08"], await NamesAsync("dwi"));
        Assert.Equal(["DRIVING WHILE INTOXICATED"], (await SearchAsync("dwi", effectiveOn: new DateOnly(2026, 1, 15))).Select(c => c.OffenseName));
    }

    // ----- Helpers -----

    private async Task<(Charge Alpha, Charge Bravo)> AlphaAndBravoAsync()
    {
        var alpha = Agency("Offense Alpha", "PC", "99.001");
        var bravo = Agency("Offense Bravo", "PC", "99.002");
        await AddAsync(alpha, bravo);
        return (alpha, bravo);
    }

    private Charge Agency(
        string name, string statuteCode, string statuteCitation, OffenseLevel level = OffenseLevel.ClassBMisdemeanor,
        Guid? agencyId = null, string state = UsStates.Texas) =>
        new(JurisdictionId, agencyId ?? AgencyA, state, name, "", "", "", "90Z", level, level.IsFineOnly(), statuteCode, statuteCitation);

    /// <summary>The Charges page's Save of an agency's own row, with another name and statute.</summary>
    private static UpdateChargeCommand Renamed(Charge charge, string name, string statuteCode, string statuteCitation) =>
        new(charge.Id, name, charge.UcrCategory, charge.NibrsGroup, charge.CrimeAgainst, charge.UcrCode, charge.OffenseLevel!.Value,
            charge.IsCitationEligible, IsActive: true, statuteCode, statuteCitation);

    private Charge Dps(string code, string literal, string statuteCode, string statuteCitation, OffenseLevel level) =>
        Charge.FromDpsList(JurisdictionId, AgencyA, code, literal, statuteCode, statuteCitation, level, 20, ListDate);

    private async Task AddAsync(params Charge[] charges)
    {
        await using var db = CreateDb();
        db.Charges.AddRange(charges);
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Records of <paramref name="agencyId"/> that name <paramref name="charge"/>, dated <paramref name="on"/> (an arrest's and
    /// a citation's wall-clock time; an incident's time reported, and <paramref name="occurred"/> where given). Their charge
    /// links are all made now. Returns the records' ids.
    /// </summary>
    private async Task<List<Guid>> UseAsync(
        Charge charge, int arrests = 0, int citations = 0, int incidents = 0, DateTime? on = null, DateTime? occurred = null,
        Guid? agencyId = null)
    {
        var when = on ?? LastMonth;
        var agency = agencyId ?? AgencyA;
        var made = new List<Guid>();
        await using var db = CreateDb();
        for (var i = 0; i < arrests; i++)
        {
            var arrest = new Arrest(JurisdictionId, agency, nameId: null, when, $"A-{++_numbers:D5}", primaryIncidentId: null);
            db.Arrests.Add(arrest);
            db.ArrestChargeLinks.Add(new ArrestChargeLink(JurisdictionId, arrest.Id, charge.Id, UserA));
            made.Add(arrest.Id);
        }
        for (var i = 0; i < citations; i++)
        {
            var citation = new Citation(JurisdictionId, agency, "Charge search test", when, $"C-{++_numbers:D5}");
            db.Citations.Add(citation);
            db.CitationChargeLinks.Add(new CitationChargeLink(JurisdictionId, citation.Id, charge.Id, UserA));
            made.Add(citation.Id);
        }
        for (var i = 0; i < incidents; i++)
        {
            var incident = new IncidentFactory().Create(new CreateIncidentRequest
            {
                JurisdictionId = JurisdictionId,
                AgencyId = agency,
                Details = new IncidentDetails { IncidentNum = $"I-{++_numbers:D5}", Description = "Charge search test", LocalNum = string.Empty },
                // The agency is six hours behind UTC in winter and five in summer: the same day either way.
                ReportedOnUtc = DateTime.SpecifyKind(when.AddHours(6), DateTimeKind.Utc),
            });
            db.Incidents.Add(incident);
            if (occurred is { } at)
                db.Entry(incident).Property(nameof(Incident.OccurredOn)).CurrentValue = at;
            db.IncidentChargeLinks.Add(new IncidentChargeLink(JurisdictionId, incident.Id, charge.Id, UserA));
            made.Add(incident.Id);
        }
        await db.SaveChangesAsync();
        return made;
    }

    private Task<IReadOnlyList<ChargeDto>> SearchAsync(string term, bool citationEligibleOnly = false, DateOnly? effectiveOn = null) =>
        Send(new SearchChargesQuery(term, CitationEligibleOnly: citationEligibleOnly, EffectiveOn: effectiveOn));

    private async Task<List<string>> NamesAsync(string term) => (await SearchAsync(term)).Select(c => c.OffenseName).ToList();

    private static ChargeShorthandDto Line(ChargeSearchListDto list, string words) =>
        list.Shorthands.Single(s => string.Equals(s.Words, words, StringComparison.OrdinalIgnoreCase)
                                    || ChargeShorthand.Normalize(s.Words) == ChargeShorthand.Normalize(words));
}
