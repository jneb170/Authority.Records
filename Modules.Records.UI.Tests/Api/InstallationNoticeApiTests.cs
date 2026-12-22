using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.InstallationNotices.Commands;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The maintenance notice for every agency (roadmap 1.6, D32; CJIS CM-3) over the real host: Super alone sets it, and every signed-in
/// user of every agency reads it until its time. There is one for the host, so each test starts by taking it away.
/// </summary>
public sealed class InstallationNoticeApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>, IAsyncLifetime
{
    private const string Route = "/api/v1/installation/maintenance-notice";
    private const string Setting = Route + "/setting";
    private const string Message = "A new version tonight; save your work.";

    private static DateTimeOffset InHours(int hours) => DateTimeOffset.UtcNow.AddHours(hours);

    public async Task InitializeAsync()
    {
        if (await Store.FindAsync() is { } left)
            await Store.ClearAsync(left.Version);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private IInstallationNoticeStore Store => host.Services.GetRequiredService<IInstallationNoticeStore>();
    private async Task<TestAccount> SuperAsync() => await host.CreateUserAsync(RoleNames.Super, Guid.Empty);
    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
    }

    [Fact]
    public async Task Super_sets_a_notice_and_the_users_of_every_agency_read_it_until_its_time()
    {
        using var super = await host.SignedInAsync(await SuperAsync());
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA));
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, ApiTestHost.AgencyB));
        // A jurisdiction's administrator with no agency to work in reads it too.
        using var administrator = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.Empty));
        foreach (var user in new[] { officer, elsewhere, administrator })
            Assert.Equal(HttpStatusCode.NoContent, (await user.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await super.GetAsync(Setting)).StatusCode);

        var at = InHours(30);
        var set = await ReadAsync(await super.PutAsync(Setting, new { message = $"  {Message} ", atUtc = at, expectedVersion = (Guid?)null }));
        Assert.Equal(Message, set.GetProperty("message").GetString());
        Assert.InRange(at - set.GetProperty("atUtc").GetDateTimeOffset(), TimeSpan.Zero, TimeSpan.FromMinutes(1)); // kept to the minute
        Assert.False(string.IsNullOrEmpty(set.GetProperty("setBy").GetString()));

        foreach (var user in new[] { officer, elsewhere, administrator })
        {
            var shown = await ReadAsync(await user.GetAsync(Route));
            // Its message and time, and not who set it, when, or its version.
            Assert.Equal(["atUtc", "message"], shown.EnumerateObject().Select(p => p.Name).Order());
            Assert.Equal(Message, shown.GetProperty("message").GetString());
            Assert.Equal(set.GetProperty("atUtc").GetString(), shown.GetProperty("atUtc").GetString());
            Assert.EndsWith("Z", shown.GetProperty("atUtc").GetString(), StringComparison.Ordinal);
        }

        // Its time comes: nobody is shown it, and Super still sees what was set.
        var version = set.GetProperty("version").GetGuid();
        await Store.SetAsync(Message, DateTime.UtcNow.AddMinutes(-1), Guid.NewGuid(), DateTime.UtcNow.AddDays(-2), version);
        foreach (var user in new[] { officer, elsewhere, administrator })
            Assert.Equal(HttpStatusCode.NoContent, (await user.GetAsync(Route)).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(await super.GetAsync(Setting))).GetProperty("setBy").ValueKind); // an account that is gone
    }

    [Theory]
    [InlineData(RoleNames.Admin)]
    [InlineData(RoleNames.Officer)]
    public async Task Nobody_else_sets_takes_away_or_reads_the_setting(string role)
    {
        var there = await Store.SetAsync(Message, DateTime.UtcNow.AddHours(30), Guid.NewGuid(), DateTime.UtcNow, expectedVersion: null);
        // An administrator of the whole jurisdiction is still not Super.
        using var user = await host.SignedInAsync(await host.CreateUserAsync(role, role == RoleNames.Admin ? Guid.Empty : ApiTestHost.AgencyA));

        foreach (var refused in new[]
                 {
                     await user.GetAsync(Setting),
                     await user.PutAsync(Setting, new { message = "Mine", atUtc = InHours(30), expectedVersion = there.Version }),
                     await user.DeleteAsync($"{Setting}?expectedVersion={there.Version}"),
                 })
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(there.Version, (await Store.FindAsync())!.Version);

        using var visitor = host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync(Route)).StatusCode);
    }

    [Fact]
    public async Task A_notice_is_never_replaced_or_taken_away_by_someone_who_has_not_seen_it()
    {
        using var super = await host.SignedInAsync(await SuperAsync());
        var body = new { message = Message, atUtc = InHours(30), expectedVersion = (Guid?)null };
        var first = (await ReadAsync(await super.PutAsync(Setting, body))).GetProperty("version").GetGuid();

        // A second first notice, a stale version, and an unknown one.
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(
            await super.PutAsync(Setting, body with { message = "Another" }), HttpStatusCode.Conflict)));
        var second = (await ReadAsync(await super.PutAsync(Setting, new { message = "Another", atUtc = InHours(30), expectedVersion = first })))
            .GetProperty("version").GetGuid();
        Assert.NotEqual(first, second);
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(
            await super.PutAsync(Setting, new { message = "A third", atUtc = InHours(30), expectedVersion = first }), HttpStatusCode.Conflict)));
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(
            await super.DeleteAsync($"{Setting}?expectedVersion={first}"), HttpStatusCode.Conflict)));
        Assert.Equal("Another", (await Store.FindAsync())!.Message);

        Assert.Equal(HttpStatusCode.NoContent, (await super.DeleteAsync($"{Setting}?expectedVersion={second}")).StatusCode);
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(
            await super.DeleteAsync($"{Setting}?expectedVersion={second}"), HttpStatusCode.Conflict)));
        Assert.Null(await Store.FindAsync());
    }

    [Fact]
    public async Task The_same_notice_again_keeps_when_it_was_set_and_any_change_starts_it_again()
    {
        var at = new DateTime(2099, 1, 10, 4, 0, 0, DateTimeKind.Utc);
        var setAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var there = await Store.SetAsync(Message, at, Guid.NewGuid(), setAt, expectedVersion: null);
        using var super = await host.SignedInAsync(await SuperAsync());

        var same = await ReadAsync(await super.PutAsync(Setting, new { message = Message, atUtc = at, expectedVersion = there.Version }));
        Assert.Equal(there.Version, same.GetProperty("version").GetGuid());
        Assert.Equal(setAt, same.GetProperty("setAtUtc").GetDateTime().ToUniversalTime());

        // What a client may send that the form cannot give back, seconds and another line end, is not kept: it would make the form's
        // unchanged notice a change.
        var first = await ReadAsync(await super.PutAsync(Setting, new { message = "Two\r\nlines.", atUtc = at.AddSeconds(30), expectedVersion = there.Version }));
        Assert.Equal((at, "Two\nlines."), (first.GetProperty("atUtc").GetDateTime().ToUniversalTime(), first.GetProperty("message").GetString()));
        var again = await ReadAsync(await super.PutAsync(Setting, new { message = "Two\nlines.", atUtc = at, expectedVersion = first.GetProperty("version").GetGuid() }));
        Assert.Equal(first.GetProperty("setAtUtc").GetString(), again.GetProperty("setAtUtc").GetString());

        var changed = await ReadAsync(await super.PutAsync(Setting, new { message = Message, atUtc = at.AddHours(1), expectedVersion = first.GetProperty("version").GetGuid() }));
        Assert.True(changed.GetProperty("setAtUtc").GetDateTime().ToUniversalTime() > setAt.AddDays(1));
    }

    [Fact]
    public async Task What_cannot_be_shown_is_refused_and_a_request_that_leaves_out_the_version_is_not_a_first_notice()
    {
        using var super = await host.SignedInAsync(await SuperAsync());
        async Task<JsonElement> Refused(object body) => await Problem.ReadAsync(await super.PutAsync(Setting, body), HttpStatusCode.BadRequest);

        var past = await Refused(new { message = Message, atUtc = InHours(-1), expectedVersion = (Guid?)null });
        Assert.Equal("validation", Problem.Code(past));
        Assert.Contains("still to come", past.GetProperty("errors").GetProperty("AtUtc")[0].GetString(), StringComparison.Ordinal);
        var blank = await Refused(new { message = " ", atUtc = InHours(1), expectedVersion = (Guid?)null });
        Assert.True(blank.GetProperty("errors").TryGetProperty("Message", out _));
        await Refused(new { message = Message, atUtc = InHours(1) });
        // With no Z or offset it would be read on the server's own clock.
        await Refused(new { message = Message, atUtc = InHours(30).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture), expectedVersion = (Guid?)null });
        Assert.Null(await Store.FindAsync());
    }

    [Fact]
    public async Task Setting_and_taking_away_are_audited_as_the_request_and_as_the_change()
    {
        var account = await SuperAsync();
        using var super = await host.SignedInAsync(account);
        var version = (await ReadAsync(await super.PutAsync(Setting, new { message = Message, atUtc = InHours(30), expectedVersion = (Guid?)null })))
            .GetProperty("version").GetGuid();
        await super.DeleteAsync($"{Setting}?expectedVersion={version}");

        var rows = await host.AuditRowsOfAsync(account.UserId);
        Assert.Equal([nameof(SetInstallationNoticeCommand), nameof(ClearInstallationNoticeCommand)],
            rows.Where(r => r.Category == AuditCategories.Of(AuditKind.Admin)).Select(r => r.RequestName));
        var changes = rows.Where(r => r.ActionType == AccountActions.InstallationNoticeChanged).ToList();
        Assert.Equal(2, changes.Count);
        Assert.All(changes, r => Assert.Equal(AuditCategories.Account, r.Category));
        Assert.All(changes, r => Assert.Null(r.AgencyId)); // no agency's: Super's log holds it
        Assert.Contains(Message, changes[0].Payload, StringComparison.Ordinal);
    }
}
