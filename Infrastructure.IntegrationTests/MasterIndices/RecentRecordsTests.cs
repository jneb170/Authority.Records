using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Pins;
using Modules.Records.Application.RecentRecords;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.RecentRecords;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The recent list (roadmap 5.1) through the real pipeline: what a note stores, what the list says and in which order, what drops out
/// of it without a word, merged names, the limits, and the daily cleanup with nobody signed in. Another user's and another agency's
/// list, roles and refusals over HTTP are <c>RecentRecordsApiTests</c>'.
/// </summary>
public sealed class RecentRecordsTests : MasterIndexHarness
{
    private static readonly DateTime Start = new(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc);

    private readonly Clock _clock = new() { Now = Start };
    private readonly CapturingAuditWriter _audit = new();
    private readonly OtherTab _otherTab = new();

    private sealed class Clock : TimeProvider
    {
        public DateTime Now { get; set; }
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<TimeProvider>(_ => _clock);
        services.AddSingleton<IAuditWriter>(_audit);
        services.ConfigureDbContext<SqliteTestAppDbContext>(o => o.AddInterceptors(_otherTab));
    }

    /// <summary>Another request of the user's, committed while the next save is under way.</summary>
    private sealed class OtherTab : SaveChangesInterceptor
    {
        public Func<Task>? Next { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Next is { } save)
            {
                Next = null;
                await save();
            }
            return result;
        }
    }

    public RecentRecordsTests() => ActAs(UserA, AgencyA);

    private async Task OpenAsync(string type, Guid id, RecentRecordAct act = RecentRecordAct.Opened)
    {
        _clock.Now = _clock.Now.AddMinutes(1);
        await Send(new NoteRecentRecordCommand(type, id, act));
    }

    private async Task<IReadOnlyList<RecentRecordItemDto>> ListAsync(int? take = null) => (await Send(new GetMyRecentRecordsQuery(take))).Items;

    private async Task<List<RecentRecord>> RowsAsync()
    {
        await using var db = CreateDb();
        return await db.RecentRecords.IgnoreQueryFilters().AsNoTracking().ToListAsync();
    }

    private async Task<Guid> CarAsync() => (await Send(new CreateVehicleCommand(
        new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Known, Vin = "1HGCM82633A004352", ModelYear = 2003, MakeCode = "HOND", Model = "Accord", StyleCode = "4D",
            PrimaryColorCode = "SIL", VehicleTypeCode = VehicleTypes.Automobile,
        },
        new VehiclePlateInput("ABC1234", "TX", false, 2027, false, "PC", null, null, null, null)))).Id;

    private async Task<Guid> NameIdAsync(long recordNumber)
    {
        await using var db = CreateDb();
        return await db.Names.Where(n => n.RecordNumber == recordNumber).Select(n => n.Id).SingleAsync();
    }

    [Fact]
    public async Task The_latest_comes_first_each_with_what_tells_it_from_others_of_its_kind()
    {
        var incident = await CreateIncidentAsync(number: "26-000512");
        var created = await Send(new CreateNameCommand(NameTypes.Person, "Carter", "Marcus", "Lee", null, null, new DateTime(1985, 4, 2),
            null, null, null, null, null, null, null, null, null, null, null, false, null));
        var person = await NameIdAsync(created.RecordNumber);
        var business = await CreateNameAsync("Lone Star Pawn", null, nameType: NameTypes.Business);
        var place = await CreateLocationAsync("Main St", "Austin");
        var car = await CarAsync();
        await OpenAsync(PinnedRecordTypes.Incident, incident);
        await OpenAsync(PinnedRecordTypes.Name, person);
        await OpenAsync(PinnedRecordTypes.Name, business);
        await OpenAsync(PinnedRecordTypes.Location, place);
        await OpenAsync(PinnedRecordTypes.Vehicle, car);
        await Send(new PinRecordCommand(PinnedRecordTypes.Name, person));

        var items = await ListAsync();

        Assert.Equal([car, place, business, person, incident], items.Select(i => i.RecordId));
        // The make by its label, as the vehicle's own page has it.
        Assert.Equal(("2003 HONDA MOTOR CO., LTD Accord", "TX ABC1234"), (items[0].Identifier, items[0].Detail));
        Assert.DoesNotContain("1HGCM82633A004352", items[0].ToString());
        Assert.Equal(("Lone Star Pawn", null, NameTypes.Business), (items[2].Identifier, items[2].Detail, items[2].NameType));
        Assert.Equal(("Carter, Marcus", "born 04/02/1985", NameTypes.Person), (items[3].Identifier, items[3].Detail, items[3].NameType));
        // The date itself and the middle name too, for a form that is given the person; nothing else on the list has them.
        Assert.Equal(("Carter, Marcus Lee", new DateTime(1985, 4, 2)), (items[3].FullName, items[3].DateOfBirth));
        Assert.Equal("Lone Star Pawn", items[2].FullName);
        Assert.All(items.Where(i => i.NameType is null), i => Assert.Null(i.FullName));
        Assert.All(items.Where(i => i.RecordId != items[3].RecordId), i => Assert.Null(i.DateOfBirth));
        Assert.Equal(("26-000512", null, "Open"), (items[4].Identifier, items[4].Detail, items[4].Status));
        Assert.Equal([person], items.Where(i => i.Pinned).Select(i => i.RecordId));
        Assert.Equal(Start.AddMinutes(1), items[4].LastAtUtc);
        Assert.Equal(ConfigurationKeys.DefaultRecentRecordsDays, (await Send(new GetMyRecentRecordsQuery())).KeptDays);

        // The make by its name alone, without the NCIC table's note about it.
        var truck = (await Send(new CreateVehicleCommand(
            new VehicleDetailsInput { ModelYear = 2019, MakeCode = "FORD", Model = "F-150", VehicleTypeCode = VehicleTypes.Automobile }, null))).Id;
        await OpenAsync(PinnedRecordTypes.Vehicle, truck);
        var unplated = (await ListAsync())[0];
        Assert.Equal(("2019 FORD F-150", $"#{unplated.RecordNumber}"), (unplated.Identifier, unplated.Detail));
        await Send(new RemoveRecentRecordCommand(PinnedRecordTypes.Vehicle, truck));

        // Opened again: at the top, on the row it had.
        await OpenAsync(PinnedRecordTypes.Incident, incident);
        Assert.Equal([incident, car, place, business, person], (await ListAsync()).Select(i => i.RecordId));
        Assert.Equal(5, (await RowsAsync()).Count);
    }

    [Fact]
    public async Task The_panel_gets_the_pinned_records_too_opened_lately_or_not()
    {
        var (opened, pinnedOnly, both, gone) = (await CreateIncidentAsync(), await CreateNameAsync("Carter", "Marcus", new DateTime(1985, 4, 2)),
            await CreateLocationAsync(), await CreateIncidentAsync());
        await OpenAsync(PinnedRecordTypes.Incident, opened);
        await OpenAsync(PinnedRecordTypes.Location, both);
        await Send(new PinRecordCommand(PinnedRecordTypes.Name, pinnedOnly));
        await Send(new PinRecordCommand(PinnedRecordTypes.Location, both));
        await Send(new PinRecordCommand(PinnedRecordTypes.Incident, gone));
        await SealAsync(PinnedRecordTypes.Incident, gone);
        ActWith(new HashSet<string>(RolePermissions.For(RoleNames.Officer)));
        _audit.Clear();

        var panel = await Send(new GetMyRecentRecordsQuery(IncludePinned: true));

        Assert.Equal([both, opened], panel.Items.Select(i => i.RecordId));
        Assert.Equal([(both, (DateTime?)Start.AddMinutes(2)), (pinnedOnly, null)], panel.PinnedItems.Select(i => (i.RecordId, i.LastAtUtc)));
        Assert.Equal("born 04/02/1985", panel.PinnedItems[1].Detail);
        Assert.Equal(new[] { opened, both, pinnedOnly }.Order(), Assert.Single(_audit.Entries).Subjects.Select(s => s.RecordId!.Value).Order());

        // Not asked for, not given: a row about them would name records nobody was shown.
        _audit.Clear();
        Assert.Empty((await Send(new GetMyRecentRecordsQuery())).PinnedItems);
        Assert.Equal(2, Assert.Single(_audit.Entries).Subjects.Count);
    }

    [Fact]
    public async Task A_row_holds_the_record_and_when_and_nothing_about_it()
    {
        var person = await CreateNameAsync("Carter", "Marcus", new DateTime(1985, 4, 2));
        await OpenAsync(PinnedRecordTypes.Name, person);
        await OpenAsync(PinnedRecordTypes.Name, person, RecentRecordAct.Used);

        var row = Assert.Single(await RowsAsync());
        Assert.Equal((JurisdictionId, AgencyA, UserA, PinnedRecordTypes.Name, person), (row.JurisdictionId, row.AgencyId, row.UserId, row.RecordType, row.RecordId));
        Assert.Equal((Start.AddMinutes(1), Start.AddMinutes(2), Start.AddMinutes(2)), (row.LastOpenedAtUtc, row.LastUsedAtUtc, row.LastAtUtc));
        // The only text a row can hold is the kind of record: no column for a name, a number, a plate or where it was reached from.
        await using var db = CreateDb();
        Assert.Equal([nameof(RecentRecord.RecordType)], db.Model.FindEntityType(typeof(RecentRecord))!.GetProperties().Where(p => p.ClrType == typeof(string)).Select(p => p.Name));
    }

    [Fact]
    public async Task Opening_a_record_makes_no_second_audit_row_and_a_list_names_what_it_showed()
    {
        var shown = await CreateIncidentAsync();
        var sealed_ = await CreateIncidentAsync();
        await OpenAsync(PinnedRecordTypes.Incident, shown);
        await OpenAsync(PinnedRecordTypes.Incident, sealed_);
        await SealAsync(PinnedRecordTypes.Incident, sealed_);
        ActWith(new HashSet<string>(RolePermissions.For(RoleNames.Officer)));
        _audit.Clear();

        await OpenAsync(PinnedRecordTypes.Incident, shown);
        Assert.Empty(_audit.Entries);

        await ListAsync();
        var list = Assert.Single(_audit.Entries);
        Assert.Equal([shown], list.Subjects.Select(s => s.RecordId!.Value));

        _audit.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() => OpenAsync(PinnedRecordTypes.Incident, sealed_));
        var refused = Assert.Single(_audit.Entries);
        Assert.Equal((AuditOutcomes.NotFound, sealed_), (refused.Outcome, refused.Subjects.Single().RecordId));
    }

    [Fact]
    public async Task A_record_out_of_sight_drops_out_without_a_word_and_comes_back_when_it_may_be_seen_again()
    {
        var kept = await CreateIncidentAsync();
        var gone = await CreateIncidentAsync();
        var deleted = await CreateNameAsync("Carter", "Marcus");
        foreach (var (type, id) in new[] { (PinnedRecordTypes.Incident, kept), (PinnedRecordTypes.Incident, gone), (PinnedRecordTypes.Name, deleted) })
            await OpenAsync(type, id);
        ActWith(new HashSet<string>(RolePermissions.For(RoleNames.Officer)));
        Assert.Equal(3, (await ListAsync()).Count);

        await SealAsync(PinnedRecordTypes.Incident, gone);
        await using (var db = CreateDb())
        {
            await db.NameReadModels.Where(n => n.Id == deleted).ExecuteDeleteAsync();
        }

        Assert.Equal([kept], (await ListAsync()).Select(i => i.RecordId));
        // Asked for one, it gives one: a shorter answer would say that something was left out.
        Assert.Equal([kept], (await ListAsync(take: 1)).Select(i => i.RecordId));

        await SealAsync(PinnedRecordTypes.Incident, gone, sealedNow: false);
        Assert.Equal([gone, kept], (await ListAsync()).Select(i => i.RecordId));
    }

    [Fact]
    public async Task A_type_the_user_may_no_longer_read_is_not_listed()
    {
        var incident = await CreateIncidentAsync();
        var car = await CarAsync();
        await OpenAsync(PinnedRecordTypes.Incident, incident);
        await OpenAsync(PinnedRecordTypes.Vehicle, car);

        ActWith(RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.VehicleRead).ToHashSet());

        Assert.Equal([incident], (await ListAsync()).Select(i => i.RecordId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => OpenAsync(PinnedRecordTypes.Vehicle, car));
    }

    [Fact]
    public async Task A_name_merged_into_another_is_listed_once_as_the_one_that_was_kept()
    {
        var kept = await CreateNameAsync("Carter", "Marcus", new DateTime(1985, 4, 2));
        var retired = await CreateNameAsync("Karter", "Marcus", new DateTime(1985, 4, 2));
        var last = await CreateNameAsync("Cartor", "Marcus", new DateTime(1985, 4, 2));
        await OpenAsync(PinnedRecordTypes.Name, kept);
        await OpenAsync(PinnedRecordTypes.Name, retired);
        await Send(new MergeNamesCommand(kept, retired, [], "Same person: fingerprints match"));

        var item = Assert.Single(await ListAsync());
        Assert.Equal((kept, "Carter, Marcus", Start.AddMinutes(2)), (item.RecordId, item.Identifier, item.LastAtUtc));

        // Through a second merge too, and a note of the retired record is one of the kept.
        await Send(new MergeNamesCommand(last, kept, [], "Same person: fingerprints match"));
        await OpenAsync(PinnedRecordTypes.Name, retired);
        item = Assert.Single(await ListAsync());
        Assert.Equal((last, "Cartor, Marcus", Start.AddMinutes(3)), (item.RecordId, item.Identifier, item.LastAtUtc));

        // Taking it off the list takes the rows behind it too.
        Assert.Equal(3, (await RowsAsync()).Count);
        await Send(new RemoveRecentRecordCommand(PinnedRecordTypes.Name, last));
        Assert.Empty(await RowsAsync());
    }

    [Fact]
    public async Task A_record_new_to_the_list_opened_in_two_tabs_at_once_is_one_row_and_neither_fails()
    {
        var place = await CreateLocationAsync("Elm St");
        var done = false;
        _otherTab.Next = async () =>
        {
            await Send(new NoteRecentRecordCommand(PinnedRecordTypes.Location, place, RecentRecordAct.Opened));
            done = true;
        };

        await OpenAsync(PinnedRecordTypes.Location, place, RecentRecordAct.Used);

        Assert.True(done);
        var row = Assert.Single(await RowsAsync());
        Assert.Equal((_clock.Now, _clock.Now), (row.LastOpenedAtUtc, row.LastUsedAtUtc));
    }

    [Fact]
    public async Task Thirty_of_a_type_are_kept_the_oldest_going_first_and_another_type_loses_none()
    {
        var incident = await CreateIncidentAsync();
        await OpenAsync(PinnedRecordTypes.Incident, incident);
        var places = new List<Guid>();
        for (var i = 0; i <= RecentRecord.MaxPerType; i++)
        {
            places.Add(await CreateLocationAsync($"Oak{i} St"));
            await OpenAsync(PinnedRecordTypes.Location, places[i]);
        }

        Assert.Equal([.. Enumerable.Reverse(places).Take(RecentRecord.MaxPerType), incident], (await ListAsync()).Select(i => i.RecordId));
        Assert.Equal(RecentRecord.MaxPerType + 1, (await RowsAsync()).Count);
        Assert.Equal(places[^3..].AsEnumerable().Reverse(), (await ListAsync(take: 3)).Select(i => i.RecordId));
    }

    [Fact]
    public async Task A_record_past_the_agencys_days_is_off_the_list_at_once_and_deleted_by_the_daily_pass()
    {
        var (old, recent) = (await CreateIncidentAsync(), await CreateIncidentAsync());
        await OpenAsync(PinnedRecordTypes.Incident, old);
        var opened = _clock.Now;
        _clock.Now = opened.AddDays(8);
        await OpenAsync(PinnedRecordTypes.Incident, recent);
        // Another agency, with the default of 30 days.
        ActAs(UserB, AgencyB);
        var theirs = await CreateIncidentAsync();
        _clock.Now = opened;
        await OpenAsync(PinnedRecordTypes.Incident, theirs);
        ActAs(UserA, AgencyA);
        _clock.Now = opened.AddDays(9);
        Assert.Equal(2, (await ListAsync()).Count);

        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.RecentRecordsDays, "7"));
            await db.SaveChangesAsync();
        }
        var answer = await Send(new GetMyRecentRecordsQuery());
        Assert.Equal(7, answer.KeptDays);
        Assert.Equal([recent], answer.Items.Select(i => i.RecordId));

        Assert.Equal(1, await CleanAsync());
        Assert.Equal(new[] { recent, theirs }.Order(), (await RowsAsync()).Select(r => r.RecordId).Order());

        // Whether or not its owner ever comes back.
        _clock.Now = opened.AddDays(60);
        Assert.Equal(2, await CleanAsync());
        Assert.Empty(await RowsAsync());
    }

    [Fact]
    public async Task Clearing_empties_the_users_own_list_in_this_agency_and_leaves_pins_and_others_alone()
    {
        var (first, second) = (await CreateIncidentAsync(), await CreateIncidentAsync());
        await OpenAsync(PinnedRecordTypes.Incident, first);
        await OpenAsync(PinnedRecordTypes.Incident, second);
        await Send(new PinRecordCommand(PinnedRecordTypes.Incident, first));
        ActAs(UserB, AgencyA);
        await OpenAsync(PinnedRecordTypes.Incident, first);
        ActAs(UserA, AgencyB);
        await OpenAsync(PinnedRecordTypes.Incident, await CreateIncidentAsync());
        ActAs(UserA, AgencyA);

        await Send(new RemoveRecentRecordCommand(PinnedRecordTypes.Incident, second));
        Assert.Equal([first], (await ListAsync()).Select(i => i.RecordId));
        await Send(new ClearMyRecentRecordsCommand());

        Assert.Empty(await ListAsync());
        Assert.Equal([(UserA, AgencyB), (UserB, AgencyA)], (await RowsAsync()).Select(r => (r.UserId, r.AgencyId)).OrderBy(r => r.UserId == UserB));
        Assert.Single((await Send(new GetMyPinsQuery())).Items);
    }

    private async Task<int> CleanAsync()
    {
        var (user, agency, _) = Acting;
        // As the host runs it: nobody is signed in, and asking who is fails.
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            using var cleaner = new RecentRecordCleaner(
                Provider, Options.Create(new RecentRecordCleanerOptions()), _clock, NullLogger<RecentRecordCleaner>.Instance);
            return await cleaner.RunOnceAsync(CancellationToken.None);
        }
        finally
        {
            ActAs(user, agency);
        }
    }
}
