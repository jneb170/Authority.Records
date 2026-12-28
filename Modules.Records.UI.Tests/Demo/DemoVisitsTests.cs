using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.DemoVisits;
using Modules.Records.UI.Demo;
using Modules.Records.UI.Tests.Account;
using Modules.Records.UI.Tests.Api;
using Modules.Records.UI.Tests.Api.Systems;
using global::Shared.Infrastructure.DemoVisits;
using global::Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// Who has tried the public demo (roadmap 0.1), through the real sign-in page and the API: each visit is one entry with its roles and the
/// address it came from, only Super reads them, and neither the address a visitor claims nor a failure to write it down changes anything.
/// </summary>
public sealed class DemoVisitsTests(DemoVisitsTests.VisitHost host) : IClassFixture<DemoVisitsTests.VisitHost>
{
    private const string List = "/api/v1/installation/demo-visits";

    [Fact]
    public async Task A_visit_is_one_entry_with_its_address_and_the_roles_taken_in_order()
    {
        using var visitor = host.ClientAt("8.8.4.1");
        var before = DateTime.UtcNow;
        await DemoRoleTests.EnterAsync(visitor, "patrol");
        foreach (var role in new[] { "records", "patrol", "supervisor" })
            await ChangeAsync(visitor, role);

        var visit = Assert.Single(await ListedAsync(), v => Text(v, "address") == "8.8.4.1");

        Assert.Equal("Patrol officer, Records clerk, Supervisor", Text(visit, "roles"));
        Assert.InRange(visit.GetProperty("startedUtc").GetDateTime(), before.AddSeconds(-1), DateTime.UtcNow);
        Assert.True(visit.GetProperty("lastActiveUtc").GetDateTime() > visit.GetProperty("startedUtc").GetDateTime());
        Assert.Null(Text(visit, "city"));
        // Nothing of the session or the account, and nothing of what was opened.
        Assert.Equal(["address", "city", "country", "id", "lastActiveUtc", "region", "roles", "startedUtc"],
            visit.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        // The session the visitor is in now, for how long they stay.
        var me = await ApiRecords.JsonAsync(await visitor.GetAsync("/api/v1/auth/me"));
        var stored = await StoredAsync("8.8.4.1");
        Assert.Equal(me.GetProperty("userId").GetString(), await InAuthAsync(db => db.UserSessions.Where(s => s.Id == stored.SessionId).Select(s => s.UserId).SingleAsync()));
    }

    [Fact]
    public async Task The_newest_come_first_a_page_at_a_time_and_the_project_s_own_checks_are_apart()
    {
        using (var check = host.ClientAt("8.8.4.2"))
        {
            check.Http.DefaultRequestHeaders.Add("Cookie", $"{DemoEntry.OwnCheckCookie}=1");
            await DemoRoleTests.EnterAsync(check, null);
        }
        foreach (var address in new[] { "8.8.4.3", "8.8.4.4" })
        {
            using var visitor = host.ClientAt(address);
            await DemoRoleTests.EnterAsync(visitor, null);
        }
        await AddAsync("8.8.4.5", v => v.StartedUtc = v.LastActiveUtc = DateTime.UtcNow.AddDays(-8));

        var all = await AnswerAsync(List);
        var addresses = all.GetProperty("visits").GetProperty("items").EnumerateArray().Select(v => Text(v, "address")).ToList();
        Assert.Equal(["8.8.4.4", "8.8.4.3"], addresses.Take(2));
        Assert.Equal("8.8.4.5", addresses[^1]);
        Assert.DoesNotContain("8.8.4.2", addresses);
        Assert.Equal(addresses.Count - 1, all.GetProperty("visitorsLastSevenDays").GetInt32());
        Assert.Equal(1, all.GetProperty("automaticChecks").GetInt32());

        var second = (await AnswerAsync($"{List}?page=2&pageSize=1")).GetProperty("visits");
        Assert.Equal((2, addresses.Count), (second.GetProperty("pageNumber").GetInt32(), second.GetProperty("totalCount").GetInt32()));
        Assert.Equal("8.8.4.3", Text(Assert.Single(second.GetProperty("items").EnumerateArray()), "address"));

        var checks = await AnswerAsync($"{List}?automatic=true");
        Assert.Equal("8.8.4.2", Text(Assert.Single(checks.GetProperty("visits").GetProperty("items").EnumerateArray()), "address"));
        Assert.Equal(addresses.Count - 1, checks.GetProperty("visitorsLastSevenDays").GetInt32());
    }

    [Theory]
    [InlineData("supervisor")]
    [InlineData("patrol")]
    [InlineData("records")]
    public async Task No_visitor_reads_it_whatever_their_role(string role)
    {
        using var visitor = host.ClientAt("8.8.4.6");
        await DemoRoleTests.EnterAsync(visitor, role);

        var refused = await visitor.GetAsync(List);

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.DoesNotContain("8.8.4", await refused.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(RoleNames.Admin)]
    [InlineData(RoleNames.Command)]
    [InlineData(RoleNames.Auditor)]
    public async Task No_role_of_an_agency_reads_it(string role)
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(role));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(List)).StatusCode);
    }

    [Fact]
    public async Task Nobody_signed_out_reads_it_and_a_look_is_recorded_without_the_addresses()
    {
        using (var nobody = host.NewClient())
            Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.GetAsync(List)).StatusCode);
        await AddAsync("8.8.4.7");
        var super = await host.CreateUserAsync(RoleNames.Super, Guid.Empty);
        using var client = await host.SignedInAsync(super);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(List)).StatusCode);

        var row = Assert.Single(await host.AuditRowsOfAsync(super.UserId), r => r.RequestName == nameof(GetDemoVisitsQuery));
        Assert.Equal(AuditCategories.Of(AuditKind.Admin), row.Category);
        Assert.DoesNotContain("8.8.4", row.Payload + row.Message);
    }

    /// <summary>The demo agency's own log is read inside the demo: a visit adds nothing to it but the sign-in's row, as before.</summary>
    [Fact]
    public async Task A_visit_adds_no_account_change_to_the_audit_log()
    {
        using var visitor = host.ClientAt("8.8.4.8");
        await DemoRoleTests.EnterAsync(visitor, "patrol");
        var me = Guid.Parse((await ApiRecords.JsonAsync(await visitor.GetAsync("/api/v1/auth/me"))).GetProperty("userId").GetString()!);

        Assert.NotNull(await StoredAsync("8.8.4.8"));
        foreach (var row in await host.AuditRowsOfAsync(me))
        {
            Assert.DoesNotContain("8.8.4.8", row.Payload + row.Message);
            Assert.DoesNotContain("DemoVisit", row.Payload + row.Message);
        }
    }

    /// <summary>
    /// Behind the proxy the last address of the header is the one the proxy saw. What a visitor writes in the header stands before it, and
    /// is not used.
    /// </summary>
    [Fact]
    public async Task An_address_a_visitor_claims_is_not_the_one_kept()
    {
        using var visitor = host.ClientAt("172.18.0.3"); // the proxy
        visitor.Http.DefaultRequestHeaders.Add("X-Forwarded-For", "1.1.1.1, 8.8.4.9");
        visitor.Http.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        visitor.Http.DefaultRequestHeaders.Add("Forwarded", "for=1.1.1.2");
        visitor.Http.DefaultRequestHeaders.Add("X-Real-IP", "1.1.1.3");
        await DemoRoleTests.EnterAsync(visitor, null);

        var addresses = (await ListedAsync()).Select(v => Text(v, "address")).ToList();

        Assert.Contains("8.8.4.9", addresses);
        Assert.DoesNotContain(addresses, a => a == "172.18.0.3" || a?.StartsWith("1.1.1.", StringComparison.Ordinal) == true);
    }

    /// <summary>The visitor comes in all the same, and the log says what failed without the address.</summary>
    [Fact]
    public async Task A_visit_that_cannot_be_written_stops_nobody()
    {
        await InAuthAsync(db => db.Database.ExecuteSqlRawAsync("ALTER TABLE DemoVisits RENAME TO Away"));
        try
        {
            using var visitor = host.ClientAt("8.8.4.10");
            await DemoRoleTests.EnterAsync(visitor, "patrol");
            await ChangeAsync(visitor, "records");
            Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/api/v1/auth/me")).StatusCode);
        }
        finally
        {
            await InAuthAsync(db => db.Database.ExecuteSqlRawAsync("ALTER TABLE Away RENAME TO DemoVisits"));
        }
        Assert.Contains(host.Logged, m => m.StartsWith("A visit to the demo could not be recorded", StringComparison.Ordinal));
        Assert.DoesNotContain(host.Logged, m => m.Contains("8.8.4.10", StringComparison.Ordinal));
    }

    /// <summary>The button is free to press: a machine that presses it all day must not bury the people. It still lets everybody in.</summary>
    [Fact]
    public async Task Past_the_hour_s_most_visits_are_let_in_and_not_recorded()
    {
        await InAuthAsync(async db =>
        {
            db.DemoVisits.AddRange(Enumerable.Range(0, DemoVisitLog.MostInAnHour).Select(i => new RecordedDemoVisit
            {
                SessionId = $"flood-{i}", Roles = "Supervisor", Address = $"8.8.17.{i % 250}", StartedUtc = DateTime.UtcNow, LastActiveUtc = DateTime.UtcNow,
            }));
            return await db.SaveChangesAsync();
        });
        try
        {
            using var visitor = host.ClientAt("8.8.4.18");
            await DemoRoleTests.EnterAsync(visitor, "patrol");
            await ChangeAsync(visitor, "records");
            Assert.False(await InAuthAsync(db => db.DemoVisits.AnyAsync(v => v.Address == "8.8.4.18")));
        }
        finally
        {
            await InAuthAsync(db => db.DemoVisits.Where(v => v.SessionId.StartsWith("flood-")).ExecuteDeleteAsync());
        }
    }

    /// <summary>One machine can hold a whole /64 of IPv6 addresses.</summary>
    [Theory]
    [InlineData("8.8.4.17", "8.8.4.17", "8.8.4.18")]
    [InlineData("2600:1700:1:2::17", "2600:1700:1:2:aaaa::1", "2600:1700:1:3::17")]
    public async Task One_machine_s_visits_past_its_most_are_not_recorded_and_another_s_still_are(string held, string machineAt, string personAt)
    {
        await InAuthAsync(async db =>
        {
            db.DemoVisits.AddRange(Enumerable.Range(0, DemoVisitLog.MostFromOneAddressInAnHour).Select(i => new RecordedDemoVisit
            {
                SessionId = $"flood-{i}", Roles = "Supervisor", Address = held, StartedUtc = DateTime.UtcNow, LastActiveUtc = DateTime.UtcNow,
            }));
            return await db.SaveChangesAsync();
        });
        using var machine = host.ClientAt(machineAt);
        await DemoRoleTests.EnterAsync(machine, null);
        using var person = host.ClientAt(personAt);
        await DemoRoleTests.EnterAsync(person, null);

        var others = await InAuthAsync(db => db.DemoVisits.Where(v => !v.SessionId.StartsWith("flood-")).Select(v => v.Address).ToListAsync());
        await InAuthAsync(db => db.DemoVisits.Where(v => v.Address == held || v.Address == personAt).ExecuteDeleteAsync());

        Assert.DoesNotContain(machineAt, others);
        Assert.Contains(personAt, others);
    }

    /// <summary>Presses at the same moment, as a machine makes them: each has to see the entries of the ones before it.</summary>
    [Fact]
    public async Task Visits_at_the_same_moment_do_not_pass_the_most_from_one_address()
    {
        var log = host.Services.GetRequiredService<DemoVisitLog>();
        try
        {
            await Task.WhenAll(Enumerable.Range(0, DemoVisitLog.MostFromOneAddressInAnHour + 10).Select(i =>
                Task.Run(() => log.EnteredAsync($"flood-{i}", "Supervisor", "8.8.4.22", automatic: false))));

            Assert.Equal(DemoVisitLog.MostFromOneAddressInAnHour, await InAuthAsync(db => db.DemoVisits.CountAsync(v => v.Address == "8.8.4.22")));
        }
        finally
        {
            await InAuthAsync(db => db.DemoVisits.Where(v => v.SessionId.StartsWith("flood-")).ExecuteDeleteAsync());
        }
    }

    /// <summary>Changes of role have no hourly limit: only coming in may add an entry.</summary>
    [Fact]
    public async Task Changes_of_role_add_no_entry_however_many_at_once_or_when_the_visit_has_none()
    {
        using var visitor = host.ClientAt("8.8.4.11");
        await DemoRoleTests.EnterAsync(visitor, "patrol");
        await visitor.RefreshAntiforgeryTokenAsync();
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            visitor.PutAsync("/api/v1/auth/demo-role", new { role = i % 2 == 0 ? "records" : "supervisor" })));
        Assert.Contains(answers, a => a.StatusCode == HttpStatusCode.OK);
        Assert.StartsWith("Patrol officer, ", (await StoredAsync("8.8.4.11")).Roles); // the only one

        using var unrecorded = host.ClientAt("8.8.4.21");
        await DemoRoleTests.EnterAsync(unrecorded, "patrol");
        await InAuthAsync(db => db.DemoVisits.Where(v => v.Address == "8.8.4.21").ExecuteDeleteAsync());
        await ChangeAsync(unrecorded, "records");
        Assert.False(await InAuthAsync(db => db.DemoVisits.AnyAsync(v => v.Address == "8.8.4.21")));
    }

    /// <summary>
    /// Pressed twice before the demo opens, the button would make two visits of one (<c>wwwroot/js/submitOnce.js</c>). Here the sign-in
    /// card's own button, which stands where the project panel is hidden; the panel's is in <see cref="DemoLandingTests"/>.
    /// </summary>
    [Fact]
    public async Task The_demo_button_of_the_sign_in_card_is_sent_once()
    {
        using var client = host.NewClient();
        AssertDemoButtonIsSentOnce(await client.Http.GetStringAsync("/Account/Login"), "Try the demo");
    }

    internal static void AssertDemoButtonIsSentOnce(string page, string button)
    {
        var form = Assert.Single(System.Text.RegularExpressions.Regex.Matches(page, "<form[^>]*handler=Demo[^>]*>.*?</form>",
            System.Text.RegularExpressions.RegexOptions.Singleline)).Value;
        Assert.Contains(button, form);
        Assert.Contains("data-submit-once", form[..form.IndexOf('>')]);
        Assert.Contains("<script src=\"/js/submitOnce.js\"></script>", page);
    }

    // ----- What is done to them every minute ------------------------------------------------------------------------------

    [Fact]
    public async Task How_long_a_visit_lasted_is_copied_from_its_session_and_stays_when_the_account_goes()
    {
        using var visitor = host.ClientAt("8.8.4.12");
        await DemoRoleTests.EnterAsync(visitor, "patrol");
        var stored = await StoredAsync("8.8.4.12");
        var active = stored.StartedUtc.AddMinutes(42);
        await InAuthAsync(db => db.UserSessions.Where(s => s.Id == stored.SessionId).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastActivityUtc, active)));

        await Upkeep().CopyActivityAsync(default);
        Assert.Equal(active, (await StoredAsync("8.8.4.12")).LastActiveUtc);

        await InAuthAsync(db => db.UserSessions.Where(s => s.Id == stored.SessionId).ExecuteDeleteAsync());
        await Upkeep().CopyActivityAsync(default);
        Assert.Equal(active, (await StoredAsync("8.8.4.12")).LastActiveUtc);
    }

    [Fact]
    public async Task Each_visit_is_looked_up_once_and_one_from_nowhere_never()
    {
        await AddAsync("8.8.4.13");
        await AddAsync("8.8.4.14");
        await AddAsync("10.0.0.13");
        await AddAsync(null);
        var places = new Places
        {
            // Too long, cut inside a character; and what a database refuses as text.
            Known = { ["8.8.4.13"] = new IpPlace(new string('x', 99) + "\U0001F600", " ", "United\0 States"), ["8.8.4.14"] = IpPlace.Unknown },
        };

        // While nobody can say, they wait.
        await Upkeep(new Places { Ready = false }).FindPlacesAsync(default);
        Assert.Null((await StoredAsync("8.8.4.13")).PlaceCheckedUtc);

        await Upkeep(places).FindPlacesAsync(default);
        var asked = places.Asked.Count;
        await Upkeep(places).FindPlacesAsync(default);

        var found = await StoredAsync("8.8.4.13");
        Assert.Equal((new string('x', 99), null, "United States"), (found.City, found.Region, found.Country));
        Assert.NotNull((await StoredAsync("8.8.4.14")).PlaceCheckedUtc);
        Assert.NotNull((await StoredAsync("10.0.0.13")).PlaceCheckedUtc);
        Assert.Equal(asked, places.Asked.Count);
        Assert.Contains("8.8.4.13", places.Asked);
        Assert.DoesNotContain("10.0.0.13", places.Asked);
        Assert.Equal(0, await InAuthAsync(db => db.DemoVisits.CountAsync(v => v.PlaceCheckedUtc == null)));
    }

    [Fact]
    public async Task A_visit_is_kept_a_year()
    {
        await AddAsync("8.8.4.15", v => v.StartedUtc = DateTime.UtcNow.AddDays(-364));
        await AddAsync("8.8.4.16", v => v.StartedUtc = DateTime.UtcNow.AddDays(-366));

        await Upkeep().RemoveOldAsync(default);

        Assert.True(await InAuthAsync(db => db.DemoVisits.AnyAsync(v => v.Address == "8.8.4.15")));
        Assert.False(await InAuthAsync(db => db.DemoVisits.AnyAsync(v => v.Address == "8.8.4.16")));
        await InAuthAsync(db => db.DemoVisits.Where(v => v.Address == "8.8.4.15").ExecuteDeleteAsync());
    }

    /// <summary>
    /// The service itself, a minute at a time. The second day's end of an old visit says that the first minute's work was done to its end,
    /// so what was not asked by then is not asked.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Old_visits_go_every_day_and_places_are_looked_for_only_where_the_demo_is_on(bool demo)
    {
        await AddAsync("8.8.4.19");
        var (places, minutes, removals) = (new Places(), new Minutes(), new Removals());
        using var upkeep = new DemoVisitUpkeep(host.Services.GetRequiredService<IServiceScopeFactory>(), places,
            Options.Create(new DemoModeOptions { Enabled = demo }), minutes, removals);
        await upkeep.StartAsync(default);
        try
        {
            foreach (var day in new[] { 0, 1 })
            {
                minutes.Now = DateTimeOffset.UtcNow.AddDays(day);
                await AddAsync("8.8.4.20", v => v.StartedUtc = minutes.Now.UtcDateTime.AddDays(-366));
                await minutes.PassAsync();
                await removals.NextAsync();
            }
        }
        finally
        {
            await upkeep.StopAsync(default);
        }

        Assert.False(await InAuthAsync(db => db.DemoVisits.AnyAsync(v => v.Address == "8.8.4.20")));
        Assert.Equal(demo, places.Asked.Contains("8.8.4.19"));
        await InAuthAsync(db => db.DemoVisits.Where(v => v.Address == "8.8.4.19").ExecuteDeleteAsync());
    }

    // ----- Helpers --------------------------------------------------------------------------------------------------------

    private DemoVisitUpkeep Upkeep(IIpPlaces? places = null) => new(
        host.Services.GetRequiredService<IServiceScopeFactory>(), places ?? new Places(), Options.Create(new DemoModeOptions { Enabled = true }),
        TimeProvider.System, NullLogger<DemoVisitUpkeep>.Instance);

    private static async Task ChangeAsync(ApiClient visitor, string role)
    {
        await visitor.RefreshAntiforgeryTokenAsync();
        Assert.Equal(HttpStatusCode.OK, (await visitor.PutAsync("/api/v1/auth/demo-role", new { role })).StatusCode);
    }

    private async Task<JsonElement> AnswerAsync(string path)
    {
        using var super = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Super, Guid.Empty));
        return await ApiRecords.JsonAsync(await super.GetAsync(path));
    }

    private async Task<List<JsonElement>> ListedAsync() =>
        [.. (await AnswerAsync($"{List}?pageSize=200")).GetProperty("visits").GetProperty("items").EnumerateArray()];

    private static string? Text(JsonElement visit, string property) => visit.GetProperty(property).GetString();

    private Task<RecordedDemoVisit> StoredAsync(string address) =>
        InAuthAsync(db => db.DemoVisits.AsNoTracking().SingleAsync(v => v.Address == address));

    private Task AddAsync(string? address, Action<RecordedDemoVisit>? change = null) => InAuthAsync(async db =>
    {
        var now = DateTime.UtcNow;
        var visit = new RecordedDemoVisit { SessionId = Guid.NewGuid().ToString("N"), Roles = "Supervisor", Address = address, StartedUtc = now, LastActiveUtc = now };
        change?.Invoke(visit);
        db.DemoVisits.Add(visit);
        return await db.SaveChangesAsync();
    });

    private async Task<T> InAuthAsync<T>(Func<AuthDbContext, Task<T>> work)
    {
        using var scope = host.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<AuthDbContext>());
    }

    private sealed class Places : IIpPlaces
    {
        public bool Ready { get; init; } = true;
        public Dictionary<string, IpPlace> Known { get; } = [];
        public List<string> Asked { get; } = [];

        public Task<IpPlace?> FindAsync(IPAddress address, CancellationToken cancellationToken = default)
        {
            Asked.Add(address.ToString());
            return Task.FromResult(Ready ? Known.GetValueOrDefault(address.ToString(), IpPlace.Unknown) : null);
        }
    }

    /// <summary>A clock whose timer rings when the test says that a minute has passed.</summary>
    private sealed class Minutes : TimeProvider
    {
        private readonly TaskCompletionSource<Action> _ring = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _ring.TrySetResult(() => callback(state));
            return new Silent();
        }

        public async Task PassAsync() => (await _ring.Task.WaitAsync(TimeSpan.FromMinutes(1)))();

        private sealed class Silent : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>Hears that old visits were removed; anything else the service says is a failure.</summary>
    private sealed class Removals : ILogger<DemoVisitUpkeep>
    {
        private readonly System.Threading.Channels.Channel<string> _said = System.Threading.Channels.Channel.CreateUnbounded<string>();

        public async Task NextAsync() =>
            Assert.StartsWith("Removed ", await _said.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromMinutes(1)));

        IDisposable? ILogger.BeginScope<TState>(TState state) => null;
        bool ILogger.IsEnabled(LogLevel logLevel) => true;

        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _said.Writer.TryWrite(formatter(state, exception));
    }

    /// <summary>
    /// The demo's host behind a proxy, as production runs it (<c>ASPNETCORE_FORWARDEDHEADERS_ENABLED</c>: the framework's own options, set
    /// here the same way), with the address of whoever connects chosen by the test, and what it logs kept.
    /// </summary>
    public sealed class VisitHost : WebSignInThrottleTests.AddressHost, ILoggerProvider, ILogger
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _logged = new();

        public IReadOnlyCollection<string> Logged => _logged;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Demo:Enabled", "true");
            builder.UseSetting("ForwardedHeaders_Enabled", "true");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<ILoggerProvider>(this);
                // Whoever connects comes before what the framework reads from the proxy's header, as a connection does.
                var connection = services.Single(s => s.ImplementationType == typeof(SystemsApiHost.ClientAddress));
                services.Remove(connection);
                services.Insert(0, connection);
            });
        }

        ILogger ILoggerProvider.CreateLogger(string categoryName) => this;
        IDisposable? ILogger.BeginScope<TState>(TState state) => null;
        bool ILogger.IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _logged.Enqueue(formatter(state, exception) + exception);
    }
}
