using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.Geofile;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Locations.Queries.GetLocationReviewQueue;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.FieldContacts;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The location review queue on PostgreSQL (roadmap 1.12 PR 7b). It takes the places in no area, or in an address table, from those that four kinds of report
/// used, as sets, and PostgreSQL puts such sets together in another order than SQLite, where <c>LocationReviewQueueFlowTests</c> runs.
/// </summary>
public sealed class PostgresLocationReviewQueueTests : AreaFlowHarness
{
    private readonly PostgresTestDatabase? _database = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddScoped<IncidentFactory>();
        if (_database is null)
            return;
        // As the host registers it: a context for each request that asks for one, and the stamps of who entered a report and when.
        services.RemoveAll<AppDbContext>();
        services.RemoveAll<IApplicationDbContext>();
        services.AddDbContext<AppDbContext>((sp, options) => options
            .UseNpgsql(_database.ConnectionString, npgsql => npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery))
            .AddInterceptors(new AuditInterceptor(sp.GetRequiredService<IModificationContext>())), ServiceLifetime.Transient);
        services.AddTransient<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
    }

    public override void Dispose()
    {
        base.Dispose();
        _database?.Dispose();
    }

    [PostgresFact]
    public async Task Each_reason_finds_the_places_a_report_of_any_kind_used_and_only_those_it_is_true_of()
    {
        await using (var db = CreateDb())
            Assert.True(db.Database.IsNpgsql());
        // Used by a report of each kind, and by none, of each: matched by the address table; in a beat; in none; with no point.
        var places = new List<(Guid Id, string Expected)>();
        var number = 100;
        foreach (var (longitude, inTheTable, reasons) in new (double?, bool, string)[]
        {
            (-96.75, true, ""), (-96.75, false, "Unverified"), (-96, false, "Unverified,OutsideAreas"), (null, false, "Unverified,NoCoordinates"),
        })
            foreach (var used in new Func<Guid, Task>?[] { ByAnIncident, ByACitation, ByAnArrest, ByAFieldContact, null })
            {
                number += 2;
                var place = await PlaceAsync($"{(inTheTable ? number : number + 1000)}", longitude);
                if (used is not null)
                    await used(place);
                places.Add((place, used is null ? "" : reasons));
            }
        await InForceAsync(await LayerAsync(), new DateOnly(2025, 1, 1), Shapes(-96.8, "101", "102"));
        await InForceAsync(await LayerAsync("Streets", AreaLayerKinds.District), new DateOnly(2025, 1, 1), "Main,St,1,999,Both,Plano,75074,D1\n");
        await RunWorkerAsync();

        var queue = await Send(new GetLocationReviewQueueQuery(PageSize: 100));
        Assert.Equal(
            places.Where(p => p.Expected.Length > 0).OrderBy(p => p.Id),
            queue.Items.Select(i => (i.Location.Id, string.Join(',', i.Reasons))).OrderBy(p => p.Id));
        foreach (var reason in LocationReviewReasons.All)
        {
            var found = await Send(new GetLocationReviewQueueQuery([reason], PageSize: 100));
            Assert.Equal(places.Where(p => p.Expected.Split(',').Contains(reason)).Select(p => p.Id).Order(), found.Items.Select(i => i.Location.Id).Order());
        }
    }

    private async Task ByAnIncident(Guid place) => await Send(new CreateIncidentCommand(
        new IncidentDetails { IncidentNum = NextIncidentNumber("26-R"), LocalNum = string.Empty, Description = "Disturbance" },
        new DateTime(2025, 3, 10, 18, 0, 0, DateTimeKind.Utc), LocationId: place));

    private async Task ByAnArrest(Guid place) => await Send(new CreateArrestCommand(
        await CreateNameAsync("Sample", "Jordan", new DateTime(1988, 2, 2)), new DateTime(2025, 3, 11, 9, 0, 0), [], LocationId: place));

    private async Task ByAFieldContact(Guid place) => await Send(new CreateFieldContactCommand(new FieldContactEntry
    {
        Kind = FieldContactKind.Consensual, ReasonId = (await Send(new GetFieldContactOptionsQuery())).Reasons[0].Id,
        ContactedAt = new DateTimeOffset(2025, 3, 13, 18, 0, 0, TimeSpan.Zero), LocationId = place,
        Persons = [new() { Role = FieldContactPersonRole.Contacted, DescriptionAtTime = "Tall, green jacket" }],
    }));

    private async Task ByACitation(Guid place) => await Send(new CreateCitationCommand("Speeding", new DateTime(2025, 3, 12, 9, 0, 0), [], LocationId: place));
}
