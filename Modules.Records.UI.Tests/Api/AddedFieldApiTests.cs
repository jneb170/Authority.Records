using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.AddedFields;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// An agency's own fields through the HTTP API (roadmap 4.11 PR 1): who may shape them (admin.config), that no agency but one they are
/// switched on for has them, whose they are, the refusals and their codes, and what the audit log says of them.
/// </summary>
public sealed class AddedFieldApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Route = "/api/v1/admin/added-fields";

    private static object Body(string name, string kind = "IpAddress", string? help = null, string? aboutRole = null, bool locked = false, bool restricted = false,
        bool required = false, bool prints = true, bool confirmBuiltInName = false, long? edition = null) =>
        new { recordType = "Incident", name, help, kind, aboutRole, locked, restricted, required, prints, confirmBuiltInName, edition };

    private static string Unique(string prefix) => $"{prefix} {Guid.NewGuid():N}"[..(prefix.Length + 9)];

    private static long Edition(JsonElement field) => field.GetProperty("edition").GetInt64();

    private static Guid Id(JsonElement field) => field.GetProperty("id").GetGuid();

    /// <summary>An administrator of an agency the fields are switched on for, as the demo's seeder does.</summary>
    private async Task<(ApiClient Client, TestAccount Account)> AdminAsync(Guid? agencyId = null)
    {
        await host.SetAgencySettingAsync(agencyId ?? ApiTestHost.AgencyA, ConfigurationKeys.AddedFieldsEnabled, AddedFieldsAvailability.On);
        var account = await host.CreateUserAsync(RoleNames.Admin, agencyId: agencyId ?? ApiTestHost.AgencyA);
        return (await host.SignedInAsync(account), account);
    }

    [Fact]
    public async Task An_administrator_adds_a_field_tries_it_switches_it_on_changes_orders_and_deletes_it()
    {
        var (admin, _) = await AdminAsync();
        using var client = admin;
        var name = Unique("Reporter's IP address");

        var added = await JsonAsync(await admin.PostAsync(Route, Body(name, help: "Where it came from", aboutRole: null)), HttpStatusCode.Created);
        Assert.Equal((name, "IpAddress", false), (added.GetProperty("name").GetString(), added.GetProperty("kind").GetString(), added.GetProperty("isActive").GetBoolean()));

        var checkedValue = await JsonAsync(await admin.PostAsync($"{Route}/check", new { kind = "IpAddress", value = "2001:DB8:0::1" }));
        Assert.Equal("2001:db8::1", checkedValue.GetProperty("stored").GetString());
        Assert.Equal(JsonValueKind.Null, checkedValue.GetProperty("problem").ValueKind);

        var on = await JsonAsync(await admin.PutAsync($"{Route}/{Id(added)}/active", new { isActive = true, edition = Edition(added) }));
        Assert.True(on.GetProperty("isActive").GetBoolean());
        var changed = await JsonAsync(await admin.PutAsync($"{Route}/{Id(added)}", Body(name, "Date", locked: true, edition: Edition(on))));
        Assert.Equal(("Date", true, true), (changed.GetProperty("kind").GetString(), changed.GetProperty("locked").GetBoolean(), changed.GetProperty("isActive").GetBoolean()));

        var second = await JsonAsync(await admin.PostAsync(Route, Body(Unique("Second"))), HttpStatusCode.Created);
        var listed = await JsonAsync(await admin.GetAsync(Route));
        Assert.Equal((40, 200), (listed.GetProperty("maxActive").GetInt32(), listed.GetProperty("maxFields").GetInt32()));
        Assert.Contains(listed.GetProperty("roles").EnumerateArray(), r => r.GetProperty("code").GetString() == "ReportingParty");
        var ids = listed.GetProperty("fields").EnumerateArray().Select(Id).ToList();
        Assert.Equal(Id(second), ids[^1]);
        ids.Remove(Id(second));
        ids.Insert(0, Id(second));
        var ordered = await JsonAsync(await admin.PutAsync($"{Route}/order", new { fieldIds = ids }));
        Assert.Equal(ids, ordered.GetProperty("fields").EnumerateArray().Select(Id));

        // Another place is a change too, so the edition before the move is out of date.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{Route}/{Id(added)}?edition={Edition(changed)}")).StatusCode);
        var moved = ordered.GetProperty("fields").EnumerateArray().Single(f => Id(f) == Id(added));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Route}/{Id(added)}?edition={Edition(moved)}")).StatusCode);
        Assert.DoesNotContain((await JsonAsync(await admin.GetAsync(Route))).GetProperty("fields").EnumerateArray(), f => Id(f) == Id(added));
    }

    [Fact]
    public async Task Without_admin_config_every_route_is_refused()
    {
        await host.SetAgencySettingAsync(ApiTestHost.AgencyA, ConfigurationKeys.AddedFieldsEnabled, AddedFieldsAvailability.On);
        // A Supervisor, as the demo's visitors are, keeps the agency's picklists and does not hold its settings.
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));

        await EveryRouteAsync(supervisor, async response => Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Forbidden))));
    }

    [Fact]
    public async Task Where_they_are_not_switched_on_every_route_answers_that_there_is_no_such_page()
    {
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency, code: "NOF");
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agencyId: agency));

        await EveryRouteAsync(admin, async response =>
            Assert.Equal(AddedFieldsAvailability.UnavailableCode, Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.NotFound))));
    }

    /// <summary>An administrator cannot switch them on: the setting is the application's own to write.</summary>
    [Fact]
    public async Task No_administrator_switches_them_on_through_the_settings()
    {
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency, code: "NOS");
        var account = await host.CreateUserAsync(RoleNames.Admin, agencyId: agency);

        await Assert.ThrowsAnyAsync<Exception>(() => host.SendAsAsync(account,
            new Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration.SetAgencyConfigurationCommand(ConfigurationKeys.AddedFieldsEnabled, "On")));

        using var admin = await host.SignedInAsync(account);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(Route)).StatusCode);
    }

    private static async Task EveryRouteAsync(ApiClient client, Func<HttpResponseMessage, Task> check)
    {
        var id = Guid.NewGuid();
        await check(await client.GetAsync(Route));
        await check(await client.PostAsync(Route, Body("A field")));
        await check(await client.PutAsync($"{Route}/{id}", Body("A field", edition: 1)));
        await check(await client.PutAsync($"{Route}/{id}/active", new { isActive = true, edition = 1 }));
        await check(await client.PutAsync($"{Route}/order", new { fieldIds = new[] { id } }));
        await check(await client.DeleteAsync($"{Route}/{id}?edition=1"));
        await check(await client.PostAsync($"{Route}/check", new { kind = "Number", value = "1" }));
    }

    [Fact]
    public async Task Another_agencys_administrator_neither_sees_nor_changes_a_field()
    {
        var (admin, _) = await AdminAsync();
        using var client = admin;
        var (other, _) = await AdminAsync(ApiTestHost.AgencyB);
        using var otherClient = other;
        var field = await JsonAsync(await admin.PostAsync(Route, Body(Unique("Ours"))), HttpStatusCode.Created);

        Assert.DoesNotContain((await JsonAsync(await other.GetAsync(Route))).GetProperty("fields").EnumerateArray(), f => Id(f) == Id(field));
        foreach (var refused in new[]
                 {
                     await other.PutAsync($"{Route}/{Id(field)}", Body("Theirs", edition: Edition(field))),
                     await other.PutAsync($"{Route}/{Id(field)}/active", new { isActive = true, edition = Edition(field) }),
                     await other.DeleteAsync($"{Route}/{Id(field)}?edition={Edition(field)}"),
                 })
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(refused, HttpStatusCode.NotFound)));
    }

    [Fact]
    public async Task Refusals_carry_their_code_and_their_field()
    {
        var (admin, _) = await AdminAsync();
        using var client = admin;
        var name = Unique("Portal report");
        var field = await JsonAsync(await admin.PostAsync(Route, Body(name)), HttpStatusCode.Created);

        await RefusedAsync("Name", await admin.PostAsync(Route, Body(name.ToUpperInvariant().Replace(" ", "  "))));
        await RefusedAsync("Kind", await admin.PostAsync(Route, Body(Unique("No kind"), kind: null!)));
        await RefusedAsync("AboutRole", await admin.PostAsync(Route, Body(Unique("No role"), aboutRole: "NoSuchRole")));
        await RefusedAsync("Required", await admin.PostAsync(Route, Body(Unique("Both"), locked: true, required: true)));
        await RefusedAsync("Edition", await admin.PutAsync($"{Route}/{Id(field)}", Body(name)));
        await RefusedAsync("Edition", await admin.DeleteAsync($"{Route}/{Id(field)}"));

        var builtIn = await Problem.ReadAsync(await admin.PostAsync(Route, Body("Case number")), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(SaveAddedFieldHandler.BuiltInNameCode, Problem.Code(builtIn));
        Assert.Contains("Incident number", builtIn.GetProperty("detail").GetString());

        await JsonAsync(await admin.PutAsync($"{Route}/{Id(field)}", Body(name, restricted: true, edition: Edition(field))));
        var stale = await Problem.ReadAsync(await admin.PutAsync($"{Route}/{Id(field)}", Body(name, edition: Edition(field))), HttpStatusCode.Conflict);
        Assert.Equal("concurrency", Problem.Code(stale));

        static async Task RefusedAsync(string property, HttpResponseMessage response)
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.BadRequest);
            Assert.Equal("validation", Problem.Code(problem));
            Assert.True(problem.GetProperty("errors").TryGetProperty(property, out _), problem.GetRawText());
        }
    }

    /// <summary>What decides who changes and sees a field is never left to a default: a client that forgets one is refused.</summary>
    [Theory]
    [InlineData("locked")]
    [InlineData("restricted")]
    [InlineData("required")]
    [InlineData("prints")]
    public async Task A_rule_left_out_is_refused(string left)
    {
        var (admin, _) = await AdminAsync();
        using var client = admin;
        var name = Unique("Left out");
        var body = new Dictionary<string, object?>
        {
            ["name"] = name, ["kind"] = "Number", ["locked"] = false, ["restricted"] = false, ["required"] = false, ["prints"] = true,
        };
        body.Remove(left);

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync(Route, body)).StatusCode);
        Assert.DoesNotContain((await JsonAsync(await admin.GetAsync(Route))).GetProperty("fields").EnumerateArray(), f => f.GetProperty("name").GetString() == name);
    }

    /// <summary>
    /// Where the agency records reference reads a check leaves a row, and a refused one leaves one everywhere: neither holds what was typed.
    /// </summary>
    [Fact]
    public async Task What_was_tried_in_a_preview_is_not_in_the_rows_of_its_checks()
    {
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency, code: "NOR");
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.AuditRecordReferenceReads, "true");
        var (admin, account) = await AdminAsync(agency);
        using var client = admin;
        const string tried = "198.51.100.88";

        await JsonAsync(await admin.PostAsync($"{Route}/check", new { kind = "IpAddress", value = tried }));
        await JsonAsync(await admin.PostAsync($"{Route}/check", new { kind = "Number", value = tried }));
        await Problem.ReadAsync(await admin.PostAsync($"{Route}/check", new { kind = "Number", value = tried + new string('9', 200) }), HttpStatusCode.BadRequest);

        var rows = (await host.AuditRowsForAsync(account.UserId)).Where(r => r.RequestName == nameof(CheckAddedFieldValueQuery)).ToList();
        Assert.Equal(3, rows.Count);
        Assert.Equal(0, await host.AuditRowsContainingAsync(tried));
    }

    [Fact]
    public async Task The_audit_log_names_the_field_and_what_changed_and_never_what_was_tried()
    {
        var (admin, account) = await AdminAsync();
        using var client = admin;
        var name = Unique("Portal report");
        const string tried = "198.51.100.77";

        var field = await JsonAsync(await admin.PostAsync(Route, Body(name)), HttpStatusCode.Created);
        await JsonAsync(await admin.PostAsync($"{Route}/check", new { kind = "IpAddress", value = tried }));
        await JsonAsync(await admin.PostAsync($"{Route}/check", new { kind = "Number", value = tried }));
        var changed = await JsonAsync(await admin.PutAsync($"{Route}/{Id(field)}", Body($"{name} 123-45-6789", help: "Help", restricted: true, edition: Edition(field))));
        var on = await JsonAsync(await admin.PutAsync($"{Route}/{Id(field)}/active", new { isActive = true, edition = Edition(changed) }));
        await admin.DeleteAsync($"{Route}/{Id(field)}?edition={Edition(on)}");

        Assert.Equal(0, await host.AuditRowsContainingAsync(tried));
        Assert.Equal(0, await host.AuditRowsContainingAsync("123-45-6789"));
        var rows = (await host.AuditRowsForAsync(account.UserId)).Where(r => r.RecordType == "AddedField").ToList();
        Assert.Contains(rows, r => r.Message == $"Added field \"{name}\" added, switched off (anyone can change it; anyone can see it; IP address; about the event; not required; prints).");
        var change = Assert.Single(rows, r => r.Message.Contains("changed:", StringComparison.Ordinal));
        Assert.Contains($"changed: anyone can see it, now restricted; renamed from \"{name}\"; help changed.", change.Message);
        Assert.Equal("Warning", change.Severity);
        Assert.Contains(rows, r => r.Message.EndsWith("switched on.", StringComparison.Ordinal));
        Assert.Contains(rows, r => r.Message.EndsWith("deleted.", StringComparison.Ordinal));
    }
}
