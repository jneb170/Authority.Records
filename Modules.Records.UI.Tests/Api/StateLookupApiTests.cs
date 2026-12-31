using System.Net;
using System.Text.Json;
using Infrastructure.IntegrationTests.Lookups;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Lookups;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Api;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// State and national lookups over HTTP (roadmap 1G.1 PR 18a) against the real host, with a switch the test speaks for: an operator recorded, a connection named and put live, a
/// lookup run and its answers read, dropped when the person signs out or changes agency; and each refusal with its code. Nothing here reaches an outside system.
/// </summary>
public sealed class StateLookupApiTests(StateLookupApiTests.Host host) : IClassFixture<StateLookupApiTests.Host>
{
    private const string Lookups = "/api/v1/lookups";
    private const string Connections = "/api/v1/interfaces/connections";

    public sealed class Host : ApiTestHost
    {
        public ScriptedSwitch Switch { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<IInterfaceConnector>(Switch));
        }
    }

    private static object Ask(Guid id, string plate = "KZR 4471") =>
        new { id, kind = "Vehicle", asked = new { plateNumber = plate, plateState = "TX" }, reason = "Stop on Main" };

    private static long Version(JsonElement of) => of.GetProperty("version").GetInt64();

    /// <summary>An agency connected to the switch, with <paramref name="officer"/> an operator of it.</summary>
    private async Task ConnectAsync(Guid agency, TestAccount officer)
    {
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.AgencyOri, "TX0430100");
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var made = await JsonAsync(await admin.PostAsync(Connections, new { connectorKey = ScriptedSwitch.ConnectorKey, name = "State switch" }), HttpStatusCode.Created);
        var id = made.GetProperty("id").GetGuid();
        Assert.Equal("StateSwitch", made.GetProperty("connector").GetProperty("systemKind").GetString());
        var named = await JsonAsync(await admin.PutAsync($"{Connections}/{id}/device-name", new { deviceName = "ar.test-01", expectedVersion = Version(made) }));
        Assert.Equal("AR.TEST-01", named.GetProperty("deviceName").GetString());
        var testing = await JsonAsync(await admin.PostAsync($"{Connections}/{id}/start-testing", new { expectedVersion = Version(named) }));
        Assert.Equal("Live", (await JsonAsync(await admin.PostAsync($"{Connections}/{id}/activate", new { expectedVersion = Version(testing) }))).GetProperty("status").GetString());

        using var keeper = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.RecordsSupervisor, agency));
        await JsonAsync(await keeper.PostAsync($"{Lookups}/operators", Operator(officer.UserId, "TX-" + Guid.NewGuid().ToString("N")[..8])));
    }

    private static object Operator(Guid user, string id) => new
    {
        userId = user, stateUserId = id, accessLevel = "InquiryOnly", criminalHistory = false,
        certificationEndsOn = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(1), trainingCompletedOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-30),
    };

    [Fact]
    public async Task A_lookup_is_run_its_answers_are_read_and_they_go_with_the_session()
    {
        var agency = Guid.NewGuid();
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        await ConnectAsync(agency, account);
        using var officer = await host.SignedInAsync(account);
        var setup = await JsonAsync(await officer.GetAsync($"{Lookups}/setup"));
        Assert.True(setup.GetProperty("connected").GetBoolean() && setup.GetProperty("simulated").GetBoolean() && setup.GetProperty("reasonRequired").GetBoolean());
        Assert.Equal("None", setup.GetProperty("refusal").GetString());

        var id = Guid.NewGuid();
        var run = await officer.PostAsync(Lookups, Ask(id));
        Assert.Equal(id, (await JsonAsync(run)).GetProperty("id").GetGuid());
        Assert.True(run.Headers.CacheControl?.NoStore);
        host.Switch.Say(id, ScriptedSwitch.Hit(ScriptedSwitch.National, "ncic.vehicle", "STOLEN KZR4471", ("LIC", "KZR4471")),
            ScriptedSwitch.NoRecord(ScriptedSwitch.State, "tcic.stolen-vehicle"), ScriptedSwitch.NoRecord(ScriptedSwitch.Records, "tx.vehicle-registration"));

        // Each read waits for the next change, so this ends as the last answer comes.
        var answers = await JsonAsync(await officer.GetAsync($"{Lookups}/{id}"));
        while (answers.GetProperty("waiting").GetBoolean())
            answers = await JsonAsync(await officer.GetAsync($"{Lookups}/{id}?after={answers.GetProperty("version").GetInt32()}"));
        Assert.Equal(("Ended", "Vehicle"), (answers.GetProperty("outcome").GetString(), answers.GetProperty("kind").GetString()));
        var national = answers.GetProperty("sources")[0];
        var hit = national.GetProperty("answers")[0];
        Assert.Equal(("Answered", "Record", "NonRestricted", "STOLEN KZR4471"),
            (national.GetProperty("state").GetString(), hit.GetProperty("reading").GetString(), hit.GetProperty("class").GetString(), hit.GetProperty("text").GetString()));
        Assert.True(hit.GetProperty("needsConfirmation").GetBoolean());

        // Another session of the same person, and another person, are told no more than that.
        using (var second = await host.SignedInAsync(account))
            Assert.Equal(LookupEndedException.EndedCode, Problem.Code(await Problem.ReadAsync(await second.GetAsync($"{Lookups}/{id}"), HttpStatusCode.Gone)));
        using (var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency)))
            await Problem.ReadAsync(await colleague.GetAsync($"{Lookups}/{id}"), HttpStatusCode.NotFound);

        // Signing out lets go of them at once.
        var hold = host.Services.GetRequiredService<LookupHold>();
        Assert.False(hold.Find(id)!.Dropped);
        await officer.PostAsync("/api/v1/auth/sign-out", new { });
        Assert.True(hold.Find(id)!.Dropped);
        Assert.Equal(0, await host.AuditRowsContainingAsync("KZR4471"));
        Assert.Equal(0, await host.AuditRowsContainingAsync("KZR 4471"));
    }

    [Fact]
    public async Task One_person_keeps_no_more_reads_waiting_than_their_share_and_a_version_never_given_is_not_waited_for()
    {
        var agency = Guid.NewGuid();
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        await ConnectAsync(agency, account);
        using var officer = await host.SignedInAsync(account);
        var id = Guid.NewGuid();
        await JsonAsync(await officer.PostAsync(Lookups, Ask(id)));
        // The switch says nothing, so its version stands until the test has it speak.
        var version = (await JsonAsync(await officer.GetAsync($"{Lookups}/{id}?after=1000000"))).GetProperty("version").GetInt32();

        var reads = Enumerable.Range(0, StateLookupApiEndpoints.ReadsAtOncePerUser + 1).Select(_ => officer.GetAsync($"{Lookups}/{id}?after={version}")).ToList();
        var first = await Task.WhenAny(reads);
        Assert.Equal(ApiProblems.RateLimitedCode, Problem.Code(await Problem.ReadAsync(await first, HttpStatusCode.TooManyRequests)));

        host.Switch.Say(id, ScriptedSwitch.NoRecord(ScriptedSwitch.National, "ncic.vehicle"));
        foreach (var read in reads.Where(r => r != first))
            await JsonAsync(await read);
    }

    [Fact]
    public async Task Each_refusal_has_its_status_and_its_code()
    {
        var agency = Guid.NewGuid();
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(account);
        Assert.Equal(LookupRefusedException.NotAnOperatorCode, Problem.Code(await Problem.ReadAsync(await officer.PostAsync(Lookups, Ask(Guid.NewGuid())), HttpStatusCode.UnprocessableEntity)));
        using (var keeper = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.RecordsSupervisor, agency)))
            await JsonAsync(await keeper.PostAsync($"{Lookups}/operators", Operator(account.UserId, "TX-R1")));
        Assert.Equal(LookupRefusedException.NoOriCode, Problem.Code(await Problem.ReadAsync(await officer.PostAsync(Lookups, Ask(Guid.NewGuid())), HttpStatusCode.UnprocessableEntity)));
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.AgencyOri, "TX0430100");
        Assert.Equal(LookupRefusedException.SwitchDownCode, Problem.Code(await Problem.ReadAsync(await officer.PostAsync(Lookups, Ask(Guid.NewGuid())), HttpStatusCode.ServiceUnavailable)));

        // The field in error is named, without what was typed.
        var badly = await Problem.ReadAsync(await officer.PostAsync(Lookups, new { id = Guid.NewGuid(), kind = "Vehicle", asked = new { plateNumber = "KZR4471" }, reason = "why" }),
            HttpStatusCode.BadRequest);
        Assert.DoesNotContain("KZR4471", badly.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("plateState", badly.GetRawText(), StringComparison.OrdinalIgnoreCase);
        await Problem.ReadAsync(await officer.GetAsync($"{Lookups}/{Guid.NewGuid()}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Who_may_run_who_may_keep_the_operators_and_who_may_do_neither()
    {
        var agency = Guid.NewGuid();
        using (var anonymous = host.NewClient())
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Lookups}/setup")).StatusCode);
        foreach (var (role, runs, keeps) in new[]
                 {
                     (RoleNames.Officer, true, false), (RoleNames.Dispatcher, true, false), (RoleNames.RecordsSupervisor, true, true), (RoleNames.Admin, false, false),
                     (RoleNames.Command, false, false),
                 })
        {
            using var client = await host.SignedInAsync(await host.CreateUserAsync(role, agency));
            Assert.Equal((role, runs ? HttpStatusCode.OK : HttpStatusCode.Forbidden), (role, (await client.GetAsync($"{Lookups}/setup")).StatusCode));
            Assert.Equal((role, keeps ? HttpStatusCode.OK : HttpStatusCode.Forbidden), (role, (await client.GetAsync($"{Lookups}/operators")).StatusCode));
        }
    }

    [Fact]
    public async Task An_operators_record_is_kept_changed_and_ended()
    {
        var agency = Guid.NewGuid();
        var person = await host.CreateUserAsync(RoleNames.Officer, agency);
        var account = await host.CreateUserAsync(RoleNames.RecordsSupervisor, agency);
        using var keeper = await host.SignedInAsync(account);

        var made = await JsonAsync(await keeper.PostAsync($"{Lookups}/operators", Operator(person.UserId, "tx-9")));
        Assert.Equal(("TX-9", "Inquiry only", "None"),
            (made.GetProperty("stateUserId").GetString(), made.GetProperty("accessLevelLabel").GetString(), made.GetProperty("refusal").GetString()));
        var id = made.GetProperty("id").GetGuid();
        object Change(long version) => new
        {
            stateUserId = "TX-9", accessLevel = "Full", criminalHistory = false, certificationEndsOn = "2020-01-31", trainingCompletedOn = "2026-01-05", expectedVersion = version,
        };
        var changed = await JsonAsync(await keeper.PutAsync($"{Lookups}/operators/{id}", Change(Version(made))));
        Assert.True(changed.GetProperty("criminalHistory").GetBoolean());
        Assert.Equal("CertificationExpired", changed.GetProperty("refusal").GetString());
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(await keeper.PutAsync($"{Lookups}/operators/{id}", Change(Version(made))), HttpStatusCode.Conflict)));
        await Problem.ReadAsync(await keeper.PostAsync($"{Lookups}/operators", Operator(account.UserId, "TX-10")), HttpStatusCode.UnprocessableEntity);

        await JsonAsync(await keeper.PostAsync($"{Lookups}/operators/{id}/end", new { expectedVersion = Version(changed) }));
        Assert.Empty((await JsonAsync(await keeper.GetAsync($"{Lookups}/operators"))).EnumerateArray());
        Assert.Single((await JsonAsync(await keeper.GetAsync($"{Lookups}/operators?includeEnded=true"))).EnumerateArray());
        Assert.Equal(3, (await JsonAsync(await keeper.GetAsync($"{Lookups}/operators/{id}/history"))).GetArrayLength());
        Assert.Equal(0, await host.AuditRowsContainingAsync("TX-9"));
    }
}
