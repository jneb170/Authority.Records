using System.Text.Json;
using FluentValidation;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.OwnToDos;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.OwnLists;

namespace Infrastructure.IntegrationTests.Home;

/// <summary>
/// The home page's to-do list (roadmap 4.4) through the real pipeline: the user's own and nobody else's, its text in no audit row, and
/// gone from the database soon after it is ticked off, or after the agency's days.
/// </summary>
public sealed class OwnToDosTests : MasterIndexHarness
{
    private static readonly DateTime Start = new(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc);

    private readonly Clock _clock = new() { Now = Start };
    private readonly CapturingAuditWriter _audit = new();

    private sealed class Clock : TimeProvider
    {
        public DateTime Now { get; set; }
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<TimeProvider>(_ => _clock);
        services.AddSingleton<IAuditWriter>(_audit);
    }

    public OwnToDosTests() => ActAs(UserA, AgencyA);

    private async Task<ToDoDto> AddAsync(string text)
    {
        _clock.Now = _clock.Now.AddMinutes(1);
        return await Send(new AddToDoCommand(text));
    }

    private async Task<List<string>> TextsAsync() => [.. (await Send(new GetMyToDosQuery())).Items.Select(t => t.Text)];

    private async Task SetDaysAsync(string days)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.OwnToDoDays, days));
        await db.SaveChangesAsync();
    }

    private async Task<int> CleanAsync()
    {
        var acting = Acting;
        ActAs(Guid.Empty, Guid.Empty);
        using var cleaner = new OwnListCleaner(Provider, Options.Create(new OwnListCleanerOptions()), _clock, NullLogger<OwnListCleaner>.Instance);
        var deleted = await cleaner.RunOnceAsync(CancellationToken.None);
        ActAs(acting.UserId, acting.AgencyId);
        return deleted;
    }

    [Fact]
    public async Task A_line_is_added_ticked_off_brought_back_and_deleted_after_it_was_done()
    {
        var first = await AddAsync("  Call the lab back  ");
        var second = await AddAsync("Return the loaner radio");
        Assert.Equal(["Return the loaner radio", "Call the lab back"], await TextsAsync());

        await Send(new TickToDoCommand(first.Id, Done: true));
        Assert.Equal(["Return the loaner radio"], await TextsAsync());
        Assert.Equal(0, await CleanAsync()); // still there to be brought back
        await Send(new TickToDoCommand(first.Id, Done: false));
        Assert.Equal(2, (await TextsAsync()).Count);

        await Send(new TickToDoCommand(second.Id, Done: true));
        _clock.Now = _clock.Now.AddHours(2);
        Assert.Equal(1, await CleanAsync());
        Assert.Equal(["Call the lab back"], await TextsAsync());
        await Send(new TickToDoCommand(second.Id, Done: true)); // done already
        Assert.Equal("To-do not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new TickToDoCommand(second.Id, Done: false)))).Message);
    }

    [Fact]
    public async Task The_list_is_the_users_own_in_the_agency_they_work_in()
    {
        var mine = await AddAsync("Call the lab back");
        foreach (var (user, agency) in new[] { (UserB, AgencyA), (UserA, AgencyB), (UserB, AgencyB) })
        {
            ActAs(user, agency); // an Admin, as the harness's users are
            Assert.Empty(await TextsAsync());
            await Send(new TickToDoCommand(mine.Id, Done: true));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new TickToDoCommand(mine.Id, Done: false)));
        }
        ActAs(UserA, AgencyA);
        Assert.Equal(["Call the lab back"], await TextsAsync());
    }

    [Fact]
    public async Task What_it_says_is_in_no_audit_row_not_even_a_refused_ones()
    {
        await AddAsync("Ask Quellinger about the ladder");
        await Assert.ThrowsAsync<ValidationException>(() => Send(new AddToDoCommand("Ask Quellinger " + new string('x', OwnToDo.TextMaxLength))));
        await TextsAsync();

        Assert.Contains(_audit.Entries, e => e.RequestName?.Contains(nameof(AddToDoCommand)) == true);
        Assert.DoesNotContain("Quellinger", JsonSerializer.Serialize(_audit.Entries));
        Assert.Equal(["OwnToDos"], (await TracesAsync(["Quellinger"])).Select(t => t.Split('.')[0]).Distinct());
    }

    [Fact]
    public async Task An_empty_line_a_long_one_and_one_too_many_are_refused()
    {
        foreach (var text in new[] { "", "   ", new string('x', OwnToDo.TextMaxLength + 1) })
            await Assert.ThrowsAsync<ValidationException>(() => Send(new AddToDoCommand(text)));
        for (var i = 0; i < OwnToDo.MaxOpen; i++)
            await AddAsync($"To-do {i}");
        Assert.Equal("to-do.full", (await Assert.ThrowsAsync<DomainException>(() => AddAsync("One more"))).Code);
        var ticked = (await Send(new GetMyToDosQuery())).Items[0].Id;
        await Send(new TickToDoCommand(ticked, Done: false)); // open already: not one more
        await Send(new TickToDoCommand(ticked, Done: true));
        await AddAsync("One more");
        // Its place is taken: the tick cannot be taken back until another line goes.
        Assert.Equal("to-do.full", (await Assert.ThrowsAsync<DomainException>(() => Send(new TickToDoCommand(ticked, Done: false)))).Code);
        Assert.Equal(OwnToDo.MaxOpen, (await TextsAsync()).Count);
    }

    [Fact]
    public async Task Typing_and_ticking_all_day_keeps_only_the_latest_ticked_ones()
    {
        var first = await AddAsync("The first");
        await Send(new TickToDoCommand(first.Id, Done: true));
        for (var i = 0; i < OwnToDo.MaxTicked; i++)
            await Send(new TickToDoCommand((await AddAsync($"To-do {i}")).Id, Done: true));
        await AddAsync("Still open");

        await using var db = CreateDb();
        var rows = await db.OwnToDos.IgnoreQueryFilters().AsNoTracking().ToListAsync();
        Assert.Equal((OwnToDo.MaxTicked, 1), (rows.Count(t => t.DoneAtUtc != null), rows.Count(t => t.DoneAtUtc == null)));
        Assert.DoesNotContain(rows, t => t.Id == first.Id);
    }

    [Fact]
    public async Task Lines_past_a_shorter_setting_do_not_fill_the_list()
    {
        for (var i = 0; i < OwnToDo.MaxOpen; i++)
            await AddAsync($"To-do {i}");
        _clock.Now = _clock.Now.AddDays(3);
        await SetDaysAsync("2"); // the daily pass has not come yet
        Assert.Empty(await TextsAsync());
        await AddAsync("One more");
        Assert.Equal(["One more"], await TextsAsync());
    }

    [Fact]
    public async Task An_open_one_goes_after_the_agencys_days()
    {
        await SetDaysAsync("7");
        await AddAsync("Old");
        _clock.Now = _clock.Now.AddDays(5);
        await AddAsync("New");
        _clock.Now = _clock.Now.AddDays(3);
        Assert.Equal(["New"], await TextsAsync());
        Assert.Equal(1, await CleanAsync());
        Assert.Equal(["New"], await TextsAsync());
    }

    [Fact]
    public async Task An_agency_that_keeps_no_lists_offers_none_and_deletes_what_there_was()
    {
        await AddAsync("Call the lab back");
        await SetDaysAsync("0");
        var list = await Send(new GetMyToDosQuery());
        Assert.False(list.Offered);
        Assert.Empty(list.Items);
        Assert.Equal("to-do.not-offered", (await Assert.ThrowsAsync<DomainException>(() => AddAsync("Another"))).Code);
        Assert.Equal(1, await CleanAsync());
    }
}
