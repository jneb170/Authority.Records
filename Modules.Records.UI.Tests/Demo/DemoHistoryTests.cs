using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.UI.Demo;
using Modules.Records.UI.Services;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The year of demo history (demo sprint S-c): the plan it is drawn from, and the oldest of it written into a seeded host, as the
/// background step writes all of it after the app is listening on a freshly seeded database.
/// </summary>
public sealed class DemoHistoryTests : IClassFixture<DemoHistoryTests.HistoryHost>
{
    /// <summary>How many of the plan's oldest incidents the host writes: enough for every kind of ending, few enough to be quick.</summary>
    private const int Written = 14;

    private readonly HistoryHost _host;

    public DemoHistoryTests(HistoryHost host) => _host = host;

    [Fact]
    public void The_plan_is_a_year_of_incidents_before_the_seeded_weeks_oldest_first_with_unique_keys()
    {
        var plan = DemoHistory.Plan;

        Assert.Equal(DemoHistory.Count, plan.Count);
        Assert.Equal(plan.Count, plan.Select(p => p.Key).Distinct().Count());
        Assert.All(plan, p => Assert.InRange(p.DaysAgo, DemoHistory.NewestDaysAgo, DemoHistory.OldestDaysAgo));
        Assert.Equal(plan.OrderByDescending(p => p.DaysAgo), plan);
        // Past a year, so the last 28 days have a same period last year to compare to; past the 28 days of the demo script's figures.
        Assert.True(DemoHistory.OldestDaysAgo > 365);
        Assert.True(DemoHistory.NewestDaysAgo > 28);
        Assert.All(plan, p => Assert.True(DemoDataset.HasPlace(p.Place), $"{p.Key} is at {p.Place}, which is not a seeded place."));
        Assert.All(plan, p => Assert.True(p.From <= p.Reported && (p.To is null || (p.From <= p.To && p.To <= p.Reported))));
    }

    [Fact]
    public void The_plan_fills_hot_spots_at_the_demo_agency_s_settings_but_not_at_the_recommended_ones()
    {
        // The heat map opened on an empty map: no square of the demo reached the recommended minimum (roadmap 2.8).
        var settings = DemoDataset.AgencyConfiguration.ToDictionary(c => c.Key, c => c.Value);
        var meters = HotSpotSettings.CellMeters(settings[ConfigurationKeys.HotSpotCellMeters]);
        var days = HotSpotSettings.WindowDays(settings[ConfigurationKeys.HotSpotWindowDays]);
        var minimum = HotSpotSettings.MinimumCount(settings[ConfigurationKeys.HotSpotMinimumCount]);

        // Each stored value is one the setting takes: an unusable one would read as the default.
        Assert.Equal(("400", "90", "3"), (meters.ToString(), days.ToString(), minimum.ToString()));
        // The history alone; the seeded weeks add more.
        Assert.True(Squares(meters, days, minimum) >= 3);
        Assert.Equal(0, Squares(ConfigurationKeys.DefaultHotSpotCellMeters, ConfigurationKeys.DefaultHotSpotWindowDays, ConfigurationKeys.DefaultHotSpotMinimumCount));

        static int Squares(int meters, int days, int minimum) => DemoHistory.Plan
            .Where(p => p.DaysAgo < days)
            .Select(p => DemoDataset.PointOf(p.Place))
            .GroupBy(p => HotSpotGrid.CellOf(p.Lat, p.Lng, meters, 33))
            .Count(g => g.Count() >= minimum);
    }

    [Fact]
    public void The_plan_is_the_same_on_every_run_and_names_its_officers_and_arrests()
    {
        // A plan drawn from the date would change the officers of record the seeded reports are checked against.
        Assert.Same(DemoHistory.Plan, DemoHistory.Plan);
        Assert.All(DemoHistory.Plan, p => Assert.Contains(p.Key, DemoOfficers.ForIncidents.Keys));
        Assert.All(DemoHistory.Plan.Where(p => p.Arrest is not null),
            p => Assert.Contains(DemoHistory.ArrestKeyOf(p.Key), DemoOfficers.ForArrests.Keys));
        Assert.Equal(
            DemoHistory.Plan.Count(p => p.Arrest is not null),
            DemoOfficers.ForArrests.Keys.Count(k => k.StartsWith("a-", StringComparison.Ordinal)));
        Assert.Contains(DemoHistory.Plan, p => p.Arrest is not null);
        Assert.Contains(DemoHistory.Plan, p => p.Outcome == DemoHistory.Outcome.Suspended);
        Assert.Contains(DemoHistory.Plan, p => p.Outcome == DemoHistory.Outcome.ScreenedOut);
    }

    [Fact]
    public async Task Writing_the_history_logs_no_failed_step()
    {
        await _host.HistoryWritten;

        var failures = _host.Logs.Warnings
            .Where(m => m.StartsWith("Demo dataset", StringComparison.Ordinal) || m.StartsWith("Demo seeding", StringComparison.Ordinal))
            .ToList();
        Assert.True(failures.Count == 0, "Demo seeding logged: " + string.Join(" | ", failures));
    }

    /// <summary>
    /// The app is open while the history is written, and the demo admin it is written as may sign in for the first time then: setting up
    /// the authenticator changes the account's security stamp, which used to sign the seeder out for good at the next minute's check,
    /// with the rest of the year unwritten. <see cref="HistoryHost"/> changes the stamp as soon as the seeder is signed in.
    /// </summary>
    [Fact]
    public async Task The_history_goes_on_when_its_admins_account_changes_meanwhile()
    {
        await _host.HistoryWritten;

        Assert.True(_host.AdminWentOn, "the admin's scope was signed in again after the account's stamp changed, and passes the check of an open circuit's user");
        Assert.True(_host.OfficerWentOn, "so was the scope of an officer the history is written as");
    }

    [Fact]
    public async Task The_history_reports_are_approved_and_closed_before_the_seeded_weeks_and_each_has_a_finished_case()
    {
        await _host.HistoryWritten;
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var history = await HistoryIncidentsAsync(db);

        Assert.Equal(Written, history.Count);
        Assert.Equal(history.Count, history.Select(i => i.IncidentNum).Distinct().Count());
        Assert.All(history, i =>
        {
            Assert.Equal(RecordStatus.Closed, i.Status);
            Assert.Equal(ReviewStatuses.Approved, i.ReviewStatus);
            // Past the seeded weeks' 28 days: the demo script's figures do not move.
            Assert.True(i.OccurredOn < DateTime.UtcNow.AddDays(-DemoHistory.NewestDaysAgo + 1), $"{i.IncidentNum} is too recent.");
            Assert.True(i.FirstOpenedAtUtc >= i.CreatedAt, $"{i.IncidentNum} was opened before it was written.");
            Assert.True(i.CreatedAt < DateTime.UtcNow.AddDays(-DemoHistory.NewestDaysAgo + 1), $"{i.IncidentNum} was written too recently.");
        });

        // Every case is finished, and none is dated the seeding day: the queues and the daily activity are the seeded weeks'.
        var ids = history.Select(i => i.Id).ToList();
        var cases = await db.Cases.IgnoreQueryFilters().AsNoTracking().Where(c => ids.Contains(c.IncidentId)).ToListAsync();
        Assert.Equal(history.Count, cases.Count);
        Assert.All(cases, c =>
        {
            Assert.True(c.Status is CaseStatus.Closed or CaseStatus.Suspended, $"A history case is {c.Status}.");
            Assert.True(c.OpenedAtUtc < DateTime.UtcNow.AddDays(-DemoHistory.NewestDaysAgo + 1), "A history case was opened recently.");
        });
    }

    /// <summary>The case lists read the rows, which were made while the cases were still dated the seeding day.</summary>
    [Fact]
    public async Task The_history_cases_have_their_own_dates_in_the_case_lists()
    {
        await _host.HistoryWritten;
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var ids = (await HistoryIncidentsAsync(db)).Select(i => i.Id).ToList();
        var cases = await db.Cases.IgnoreQueryFilters().AsNoTracking().Where(c => ids.Contains(c.IncidentId)).ToListAsync();
        var rows = await db.CaseReadModels.IgnoreQueryFilters().AsNoTracking().Where(r => ids.Contains(r.IncidentId)).ToDictionaryAsync(r => r.Id);

        Assert.Equal(Written, rows.Count);
        Assert.All(cases, c =>
        {
            var row = rows[c.Id];
            Assert.Equal(
                (c.OpenedAtUtc, c.AssignedAtUtc, c.ScreenedAtUtc, c.StatusChangedAtUtc, c.ClosedAtUtc),
                (row.OpenedAtUtc, row.AssignedAtUtc, row.ScreenedAtUtc, row.StatusChangedAtUtc, row.ClosedAtUtc));
        });
    }

    [Fact]
    public async Task The_history_adds_the_offenses_the_reports_count_and_the_arrests_its_plan_made()
    {
        await _host.HistoryWritten;
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var planned = DemoHistory.Plan.Take(Written).ToList();
        var history = await HistoryIncidentsAsync(db);
        var offenses = history.Sum(i => i.Offenses.Count);
        Assert.Equal(
            planned.Where(p => p.Kind.OffenseCodes.Length > 0).Sum(p => p.Kind.OffenseCodes.Length),
            offenses);

        var arrests = await db.Arrests.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.Status == RecordStatus.Closed && a.ArrestedAtUtc < DateTime.UtcNow.AddDays(-DemoHistory.NewestDaysAgo + 1))
            .CountAsync();
        Assert.Equal(planned.Count(p => p.Arrest is not null), arrests);

        // Everyone arrested in the history has left custody since: none of them is held past a limit (post-MVP item 5).
        var held = await db.ArrestCustodies.IgnoreQueryFilters().AsNoTracking()
            .Where(c => db.Arrests.IgnoreQueryFilters().Any(a => a.Id == c.ArrestId && a.ArrestedAtUtc < DateTime.UtcNow.AddDays(-DemoHistory.NewestDaysAgo + 1)))
            .ToListAsync();
        Assert.Equal(arrests, held.Count);
        Assert.All(held, c => Assert.NotNull(c.ReleasedAtUtc));

        // Nobody of it went to the county's jail, whose simulated system would be sent them (DemoCountyJail).
        var jails = await db.PicklistItems.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.PicklistType == PicklistTypes.BookingFacility).ToDictionaryAsync(p => p.Id, p => p.Value);
        var went = held.Where(c => c.FacilityId is not null).Select(c => jails[c.FacilityId!.Value]).ToList();
        Assert.True(went.Count > 1);
        Assert.DoesNotContain(DemoDataset.CountyJail, went);
    }

    [Fact]
    public async Task An_organization_victim_at_a_seeded_organization_links_it_and_no_other_history_victim_links_a_name()
    {
        // Roadmap 1.13 PR 6 (D17): a history report's business or government victim at the premises of a seeded organization
        // links that organization.
        await _host.HistoryWritten;
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var stores = DemoDataset.PlaceOrganizations.Values.ToList();
        var organizationAt = await db.Names.IgnoreQueryFilters().AsNoTracking()
            .Where(n => n.NameType == NameTypes.Business && stores.Contains(n.LastOrBusinessName) && n.PrimaryLocationId != null)
            .ToDictionaryAsync(n => n.PrimaryLocationId!.Value, n => n.Id);
        Assert.Equal(stores.Count, organizationAt.Count);

        var linked = 0;
        foreach (var incident in await HistoryIncidentsAsync(db))
        {
            foreach (var victim in incident.Victims)
            {
                var expected = NibrsCodes.OrganizationVictimTypes.Contains(victim.VictimType)
                               && incident.LocationId is { } at && organizationAt.TryGetValue(at, out var organization)
                    ? organization
                    : (Guid?)null;
                Assert.Equal(expected, victim.NameId);
                linked += expected is null ? 0 : 1;
            }
        }

        Assert.True(linked > 0, "No history report written here has an organization victim at a seeded organization.");
    }

    [Fact]
    public async Task The_first_NIBRS_month_stays_the_seeded_weeks_so_no_history_month_is_owed_to_the_state()
    {
        await _host.HistoryWritten;
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var start = await db.AgencyConfigurations.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.Key == ConfigurationKeys.NibrsSubmissionStartMonth && !c.IsDeleted)
            .Select(c => c.Value).SingleAsync();

        // The seeded weeks start 20 days back: never a month of the year before.
        Assert.True(string.CompareOrdinal(start, DateTime.UtcNow.AddDays(-35).ToString("yyyy-MM")) >= 0, $"The first NIBRS month is {start}.");
    }

    [Fact]
    public async Task Writing_the_history_again_adds_nothing()
    {
        await _host.HistoryWritten;
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var before = await db.Incidents.IgnoreQueryFilters().CountAsync();

        await DemoSeeder.SeedHistoryAsync(_host.Services, _host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DemoSeeder"), Written);

        Assert.Equal(before, await db.Incidents.IgnoreQueryFilters().CountAsync());
    }

    /// <summary>
    /// The history's incidents: not the seeded weeks' and written before them. (The records release seed's report, which no history
    /// plan made, is recent.)
    /// </summary>
    private static async Task<List<Incident>> HistoryIncidentsAsync(AppDbContext db)
    {
        var weeks = DemoDataset.SeededWeekIncidentNumbers;
        var cutoff = DateTime.UtcNow.AddDays(-DemoHistory.NewestDaysAgo + 1);
        return await db.Incidents.IgnoreQueryFilters().AsNoTracking()
            .Where(i => !weeks.Contains(i.IncidentNum) && i.CreatedAt < cutoff).ToListAsync();
    }

    /// <summary>
    /// The seeded host, with the oldest <see cref="Written"/> incidents of the history written once, while the demo admin's account
    /// changes as it does when an authenticator is set up.
    /// </summary>
    public sealed class HistoryHost : DemoDatasetSeedTests.SeededHost
    {
        private readonly Lazy<Task> _history;
        private readonly SignedInUsers _signedIn = new();

        public HistoryHost() => _history = new Lazy<Task>(WriteAsync);

        public Task HistoryWritten => _history.Value;

        /// <summary>Whether the admin's scope was signed in with the changed account while the history was written, and passed the provider's own check, the one it runs every minute, then.</summary>
        public bool AdminWentOn { get; private set; }

        /// <summary>The same of the first officer's scope.</summary>
        public bool OfficerWentOn { get; private set; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(_signedIn);
                services.Replace(ServiceDescriptor.Scoped<AuthenticationStateProvider, WatchedProvider>());
            });
        }

        private async Task WriteAsync()
        {
            var logger = Services.GetRequiredService<ILoggerFactory>().CreateLogger("DemoSeeder"); // Starts the host, which seeds the weeks.
            var admin = _signedIn.NextAsync((_, _) => true);
            var officer = _signedIn.NextAsync((_, user) => admin.IsCompleted && !SameUser(user, admin.Result.User));
            // On another thread: the in-memory database never makes the history wait, so it would run to its end here first.
            var writing = Task.Run(() => DemoSeeder.SeedHistoryAsync(Services, logger, Written, renewSignIn: TimeSpan.FromMilliseconds(100)));

            var wentOn = await Task.WhenAll(GoesOnAsync(admin, writing), GoesOnAsync(officer, writing));
            (AdminWentOn, OfficerWentOn) = (wentOn[0], wentOn[1]);
            await writing;
        }

        /// <summary>
        /// Changes the stamp of the account a scope has just been signed in as. Either the scope is signed in again as the account now
        /// stands, and passes the check, or the history ends without that.
        /// </summary>
        private async Task<bool> GoesOnAsync(Task<(WatchedProvider Provider, ClaimsPrincipal User)> signedIn, Task writing)
        {
            if (await Task.WhenAny(signedIn, writing) != signedIn)
                return false;
            var (provider, user) = await signedIn;

            string changed;
            using (var scope = Services.CreateScope())
            {
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var account = (await users.GetUserAsync(user))!;
                await users.UpdateSecurityStampAsync(account);
                changed = await users.GetSecurityStampAsync(account);
            }

            var again = _signedIn.NextAsync((scopes, now) => scopes == provider && now.HasClaim(c => c.Value == changed));
            return await Task.WhenAny(again, writing) == again && await provider.CheckAsync((await again).User);
        }

        private static bool SameUser(ClaimsPrincipal a, ClaimsPrincipal b) =>
            a.FindFirstValue(ClaimTypes.NameIdentifier) == b.FindFirstValue(ClaimTypes.NameIdentifier);
    }

    /// <summary>Tells who was signed in to a scope by the host, as it happens.</summary>
    private sealed class SignedInUsers
    {
        private readonly List<(Func<WatchedProvider, ClaimsPrincipal, bool> When, TaskCompletionSource<(WatchedProvider Provider, ClaimsPrincipal User)> Seen)> _waiting = [];

        public Task<(WatchedProvider Provider, ClaimsPrincipal User)> NextAsync(Func<WatchedProvider, ClaimsPrincipal, bool> when)
        {
            var seen = new TaskCompletionSource<(WatchedProvider, ClaimsPrincipal)>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_waiting)
                _waiting.Add((when, seen));
            return seen.Task;
        }

        public void Add(WatchedProvider provider, ClaimsPrincipal user)
        {
            lock (_waiting)
                foreach (var waiting in _waiting.Where(w => w.When(provider, user)))
                    waiting.Seen.TrySetResult((provider, user));
        }
    }

    /// <summary>A scope's provider that holds the user it is given, reports it, and runs the real one's check when asked.</summary>
    private sealed class WatchedProvider(SignedInUsers signedIn, ILoggerFactory loggers, IServiceScopeFactory scopes, CircuitClientAddress circuit)
        : AuthenticationStateProvider, IHostEnvironmentAuthenticationStateProvider
    {
        private Task<AuthenticationState> _state = Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity())));

        public override Task<AuthenticationState> GetAuthenticationStateAsync() => _state;

        public void SetAuthenticationState(Task<AuthenticationState> authenticationStateTask)
        {
            _state = authenticationStateTask;
            if (authenticationStateTask is { IsCompletedSuccessfully: true, Result.User: { Identity.IsAuthenticated: true } user })
                signedIn.Add(this, user);
        }

        public async Task<bool> CheckAsync(ClaimsPrincipal user)
        {
            using var provider = new RevalidatingIdentityAuthenticationStateProvider(loggers, scopes, circuit);
            return await CircuitCheck.PassesAsync(provider, user);
        }
    }
}
