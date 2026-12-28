using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Commands.StartReport;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Vehicles;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// A whole new report saved at once (roadmap 4.13, entry by type, E20 and E22) on PostgreSQL, which production runs and where two
/// requests really run at once: the pipeline's harness with its records database on the server, and the host's wiring of the
/// transaction the commands share, so every handler outside it has a connection of its own.
/// </summary>
public sealed class PostgresStartReportTests : MasterIndexHarness
{
    private readonly PostgresTestDatabase? _database = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddScoped<IncidentFactory>();
        if (_database is null)
            return;
        services.RemoveAll<AppDbContext>();
        services.RemoveAll<IApplicationDbContext>();
        // With the interceptor that stamps who created a report: a start key answers only the person whose report it is on.
        services.AddScoped(sp => new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(_database.ConnectionString, npgsql => npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery))
            .AddInterceptors(new AuditInterceptor(sp.GetRequiredService<IModificationContext>())).Options);
        services.AddTransient<AppDbContext>(sp => ActivatorUtilities.CreateInstance<AppDbContext>(sp, sp.GetRequiredService<DbContextOptions<AppDbContext>>()));
        services.AddSharedSaveScope();
    }

    public override void Dispose()
    {
        base.Dispose();
        _database?.Dispose();
    }

    private static StartReportCommand Report(string description, Guid? role = null, Guid? kind = null, Guid? key = null) => new(
        key ?? Guid.NewGuid(),
        new IncidentDetails { IncidentNum = "", LocalNum = "", Description = description, CFSNum = "" },
        Place: role is null ? null : new StartReportPlace(New: new CreateLocationCommand($"{description} Rd", "Plano")),
        People: role is null
            ? null
            : [new StartReportPerson("p1", New: Person(description.Replace(" ", "", StringComparison.Ordinal)), Roles: [new StartReportRole(role.Value, StatementTaken: true)])],
        Narrative: new StartReportNarrative("Narrative", "Seen from the road.", kind));

    private static CreateNameCommand Person(string last) =>
        new(NameTypes.Person, last, "Ada", null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, true, null);

    private sealed record Rows(int Incidents, int Names, int Locations, int Links, int Narratives, int Outbox, int ReadModels, int MatchKeys);

    private async Task<Rows> RowsAsync()
    {
        await using var db = CreateDb();
        return new Rows(
            await db.Incidents.IgnoreQueryFilters().CountAsync(), await db.Names.IgnoreQueryFilters().CountAsync(), await db.Locations.IgnoreQueryFilters().CountAsync(),
            await db.NameInvolvements.IgnoreQueryFilters().CountAsync(), await db.Narratives.IgnoreQueryFilters().CountAsync(), await db.OutboxMessages.CountAsync(),
            await db.IncidentReadModels.IgnoreQueryFilters().CountAsync(), await db.NameMatchKeyReadModels.IgnoreQueryFilters().CountAsync());
    }

    private async Task<long> SequenceAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        var number = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.IncidentNum).SingleAsync();
        return long.Parse(number[(number.LastIndexOf('-') + 1)..], System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The narrative's own create refuses its kind, when the place, the report, the person and their role were saved: PostgreSQL has
    /// nothing of them after the rollback, and the number the try took is a gap, given to no later report.
    /// </summary>
    [PostgresFact]
    public async Task A_refusal_after_the_first_saves_leaves_nothing_and_the_number_it_took_is_not_used_again_on_postgres()
    {
        var role = await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness");
        var first = await SequenceAsync((await Send(Report("Before"))).IncidentId);
        var rows = await RowsAsync();
        var key = Guid.NewGuid();

        var refused = await Record.ExceptionAsync(() => Send(Report("Sable Creek", role, kind: Guid.NewGuid(), key)));

        Assert.NotNull(refused);
        Assert.Equal(StartReportParts.Narrative, StartReportParts.Of(refused));
        Assert.Equal(rows, await RowsAsync());

        // The same key saves it whole once it is put right, with the number after the one that was lost, and it is in the lists.
        var saved = await Send(Report("Sable Creek", role, key: key));
        Assert.False(saved.AlreadyStarted);
        Assert.Equal(first + 2, await SequenceAsync(saved.IncidentId));
        var after = await RowsAsync();
        Assert.Equal((rows.Incidents + 1, rows.Names + 1, rows.Locations + 1, rows.Links + 1, rows.Narratives + 1, rows.ReadModels + 1),
            (after.Incidents, after.Names, after.Locations, after.Links, after.Narratives, after.ReadModels));
        await using var db = CreateDb();
        Assert.False(await db.OutboxMessages.AnyAsync(m => m.ProcessedOnUtc == null));
    }

    /// <summary>
    /// A request sent several times at once makes one report: the others wait on the unique index until the first commits, then answer
    /// with it. The agency's counter is not held meanwhile, so other reports are saved beside them, each with a number of its own.
    /// </summary>
    [PostgresFact]
    public async Task Sends_of_one_key_at_once_make_one_report_and_hold_up_no_other_on_postgres()
    {
        var role = await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness");
        for (var round = 0; round < 5; round++)
        {
            var same = Report($"Hazel {round}", role);
            var before = await RowsAsync();

            var sends = Enumerable.Range(0, 3).Select(_ => Task.Run(() => Send(same))).ToList();
            var others = Enumerable.Range(0, 3).Select(i => Task.Run(() => Send(Report($"Other {round} {i}")))).ToList();
            var answers = await Task.WhenAll(sends).WaitAsync(TimeSpan.FromMinutes(2));
            var beside = await Task.WhenAll(others).WaitAsync(TimeSpan.FromMinutes(2));

            var report = Assert.Single(answers.Select(a => a.IncidentId).Distinct());
            Assert.Single(answers, a => !a.AlreadyStarted);
            var after = await RowsAsync();
            Assert.Equal((before.Incidents + 4, before.Names + 1, before.Locations + 1), (after.Incidents, after.Names, after.Locations));
            var numbers = new List<long>();
            foreach (var id in beside.Select(b => b.IncidentId).Append(report))
                numbers.Add(await SequenceAsync(id));
            Assert.Equal(4, numbers.Distinct().Count());
        }
    }

    /// <summary>
    /// The parts PR 9b added, on PostgreSQL: the last of them, the list of filled-in answers, refuses an answer the report does not
    /// hold, when the person, the vehicle, the item, the offense, the offender and the victim were saved. Nothing of them is left, in
    /// the indexes either; put right, the same key saves the report whole.
    /// </summary>
    [PostgresFact]
    public async Task A_refusal_in_the_last_new_part_leaves_no_vehicle_item_or_state_answer_on_postgres()
    {
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        var involved = await RoleAsync(PicklistTypes.VehicleInvolvementRole, "SuspectVehicle");
        var stolen = await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7");
        var key = Guid.NewGuid();
        StartReportCommand Burglary(string attempted) => Report("Quarry Bend", victim, key: key) with
        {
            Vehicles =
            [
                new StartReportVehicle("v1", New: new CreateVehicleCommand(
                        new VehicleDetailsInput { VinState = VehicleVinStates.Unknown, ModelYear = 2015, MakeCode = "FORD", Model = "Focus", PrimaryColorCode = "BLU", VehicleTypeCode = VehicleTypes.Automobile },
                        new VehiclePlateInput("QRY4471", "TX", false, 2027, false, null, null, null, null, null)),
                    Roles: [new StartReportVehicleRole(involved, OwnerRef: "p1")]),
            ],
            Property =
            [
                new StartReportItem("i1", New: new CreatePropertyItemCommand(new PropertyItemDetailsInput
                    {
                        PropertyDescriptionCode = "07", IsIdentifiable = true, Make = "Dell", SerialNumberState = PropertySerialStates.Known, SerialNumber = "QRY5CG1204",
                    }),
                    Roles: [new StartReportItemRole(stolen, Facts: new ReportPropertyFactsInput { Value = 900 }, OwnerRef: "p1")]),
            ],
            Offenses = [new StartReportOffense("o1", "23F", new IncidentOffenseDetails { AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"], LocationType = "18" })],
            UnknownOffender = true,
            Victims = [new StartReportVictim("vi1", "p1", new IncidentVictimDetails { VictimType = "I", OffenseCodes = ["23F"] })],
            FilledAnswers =
            [
                new StartReportFilledAnswer(FilledAnswerRules.VictimOffenses, "vi1", "23F", FilledAnswerKind.FromEntries),
                new StartReportFilledAnswer("7", "o1", attempted, FilledAnswerKind.FromEntries),
            ],
        };
        async Task<(int Vehicles, int Items, int VehicleLinks, int ItemLinks)> ThingsAsync()
        {
            await using var db = CreateDb();
            return (await db.Vehicles.IgnoreQueryFilters().CountAsync(), await db.PropertyItems.IgnoreQueryFilters().CountAsync(),
                await db.VehicleInvolvements.IgnoreQueryFilters().CountAsync(), await db.PropertyInvolvements.IgnoreQueryFilters().CountAsync());
        }
        var rows = await RowsAsync();
        var things = await ThingsAsync();

        var refused = await Record.ExceptionAsync(() => Send(Burglary(attempted: "A")));

        Assert.Equal(Incident.FilledAnswerDiffersCode, Assert.IsType<DomainException>(refused).Code);
        Assert.Equal(StartReportParts.FilledAnswer(1), StartReportParts.Of(refused));
        Assert.Equal(rows, await RowsAsync());
        Assert.Equal(things, await ThingsAsync());

        var saved = await Send(Burglary(attempted: "C"));

        Assert.False(saved.AlreadyStarted);
        Assert.Equal((things.Vehicles + 1, things.Items + 1, things.VehicleLinks + 1, things.ItemLinks + 1), await ThingsAsync());
        await using var read = CreateDb();
        var incident = await read.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == saved.IncidentId);
        Assert.Equal(["24", "7"], incident.FilledAnswers.Select(a => a.Answer).Order(StringComparer.Ordinal));
        Assert.True(Assert.Single(incident.Offenders).IsUnknown);
        Assert.False(await read.OutboxMessages.AnyAsync(m => m.ProcessedOnUtc == null));
    }
}
