using System.Net;
using System.Text;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// What a records request costs over HTTP (Documents/specs/3.4-letters-and-fees.md, part "Fees") against the real host: an
/// estimate worked out, sent as its letter, answered, a deposit asked for and received, the final charge told, paid, waived
/// and refunded, and the month's payments as a file; the refusals (403 by role and for a switched-off module, 404 outside
/// the agency or under another request, 409 for an old version, 400 and 422 with their codes); and an audit trail that holds
/// the amounts and nothing somebody typed. The amounts are worked by hand in <c>ReleaseFeesTests</c>.
/// </summary>
public sealed class ReleaseFeeApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task An_estimate_goes_out_as_its_letter_and_the_charge_is_paid_reduced_and_exported()
    {
        var agency = await AgencyAsync();
        var clerkAccount = await host.CreateUserAsync(RoleNames.Records, agency);
        using var clerk = await host.SignedInAsync(clerkAccount);
        var requester = $"Quentin Requesterly {Unique()}";
        var id = await LogAsync(clerk, requester);
        var path = $"/api/v1/release-requests/{id}";
        var request = await JsonAsync(await clerk.GetAsync(path));
        var number = request.GetProperty("number").GetString();
        Assert.True(request.GetProperty("fees").GetProperty("ratesConfirmed").GetBoolean());

        // Started: worked out at the agency's rates, each amount in cents. 1,100 pages, an hour of labor and its overhead: $128.00.
        var note = $"Mailed to {Unique()}";
        var started = await clerk.PostAsync($"{path}/fees", new
        {
            kind = "Estimate", lines = new object[] { new { kind = "StandardPage", quantity = 1100 }, new { kind = "Labor", quantity = 4, purpose = "LocateAndCopy", note } },
        });
        var estimate = await JsonAsync(started, HttpStatusCode.Created);
        Assert.Equal(path, started.Headers.Location?.OriginalString);
        Assert.Equal((128_00, $"{number}-C1", true), (estimate.GetProperty("totalCents").GetInt64(), estimate.GetProperty("number").GetString(), estimate.GetProperty("needsLetter").GetBoolean()));
        Assert.Equal([(110_00L, "$0.10 a page"), (15_00L, "$15.00 an hour"), (3_00L, "20 percent")],
            estimate.GetProperty("lines").EnumerateArray().Select(l => (l.GetProperty("amountCents").GetInt64(), l.GetProperty("rateText").GetString()!)));
        var feePath = $"{path}/fees/{estimate.GetProperty("id").GetGuid()}";

        // Over $40 it is not told plainly, and an old version saves nothing.
        var told = await clerk.PostAsync($"{feePath}/told", new { sentOn = AgencyToday(), method = "Email", expectedVersion = Version(estimate) });
        Assert.Equal("release.fees.letter", Problem.Code(await Problem.ReadAsync(told, HttpStatusCode.UnprocessableEntity)));
        var saved = await JsonAsync(await clerk.PutAsync(feePath, new { lines = new[] { new { kind = "StandardPage", quantity = 1200 } }, lessCostlyWay = "Read them here.", expectedVersion = Version(estimate) }));
        estimate = Statement(saved, 1);
        Assert.Equal(120_00, estimate.GetProperty("totalCents").GetInt64());
        var stale = await clerk.PutAsync(feePath, new { lines = new[] { new { kind = "StandardPage", quantity = 5 } }, expectedVersion = Guid.NewGuid() });
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(stale, HttpStatusCode.Conflict)));

        // The letter carries it, with the lines in its preview, and marking the letter sent marks the estimate sent.
        var letterStarted = await clerk.PostAsync($"{feePath}/letter", new { expectedVersion = Version(estimate) });
        var letterPath = $"{path}/letters/{(await JsonAsync(letterStarted, HttpStatusCode.Created)).GetProperty("id").GetGuid()}";
        Assert.Equal(letterPath, letterStarted.Headers.Location?.OriginalString);
        var letter = await JsonAsync(await clerk.GetAsync(letterPath));
        Assert.Equal("$120.00", letter.GetProperty("preview").GetProperty("fees").GetProperty("total").GetString());
        var final = await JsonAsync(await clerk.PostAsync($"{letterPath}/final",
            new { textChecked = true, expectedVersion = Version(letter), textFingerprint = letter.GetProperty("textFingerprint").GetString() }));
        Assert.Equal(HttpStatusCode.OK, (await clerk.PostAsync($"{letterPath}/sent", new { sentOn = AgencyToday(), method = "Email", expectedVersion = Version(final) })).StatusCode);
        estimate = Statement(await JsonAsync(await clerk.GetAsync(path)), 1);
        Assert.Equal(("Sent", true), (estimate.GetProperty("status").GetString(), estimate.GetProperty("itemized").GetBoolean()));

        // Accepted, a deposit asked for and received: each answers the request as it is now.
        var answered = await JsonAsync(await clerk.PostAsync($"{feePath}/answer", new { answer = "Accepted", answeredOn = AgencyToday(), expectedVersion = Version(estimate) }));
        Assert.Equal("Accepted the estimated charges", Statement(answered, 1).GetProperty("answerLabel").GetString());
        var asked = await JsonAsync(await clerk.PostAsync($"{feePath}/deposit", new { amountCents = 60_00, askedOn = AgencyToday(), expectedVersion = Version(Statement(answered, 1)) }));
        Assert.True(Statement(asked, 1).GetProperty("allowed").GetProperty("recordDeposit").GetBoolean());
        var payer = $"Ana Payer {Unique()}";
        var deposited = await JsonAsync(await clerk.PostAsync($"{path}/payments", new
        {
            kind = "Deposit", statementId = estimate.GetProperty("id").GetGuid(), amountCents = 60_00, paidOn = AgencyToday(), method = "Check", receiptNumber = "R-1", payerName = payer,
            expectedVersion = await RequestVersionAsync(clerk, path),
        }));
        Assert.Equal(60_00, deposited.GetProperty("fees").GetProperty("receivedCents").GetInt64());

        // The final charge, told, then reduced in the public interest, and what was paid too much given back.
        var charge = await JsonAsync(await clerk.PostAsync($"{path}/fees", new { kind = "FinalCharge", lines = new[] { new { kind = "StandardPage", quantity = 1200 } } }), HttpStatusCode.Created);
        var chargePath = $"{path}/fees/{charge.GetProperty("id").GetGuid()}";
        var toldNow = await JsonAsync(await clerk.PostAsync($"{chargePath}/told", new { sentOn = AgencyToday(), method = "InPerson", expectedVersion = Version(charge) }));
        Assert.Equal(60_00, toldNow.GetProperty("fees").GetProperty("balanceCents").GetInt64());
        var reason = $"For the safety meeting {Unique()}";
        var reduced = await JsonAsync(await clerk.PostAsync($"{chargePath}/waive", new { ground = "PublicInterest", toCents = 50_00, reason, expectedVersion = Version(Statement(toldNow, 2)) }));
        Assert.Equal(-10_00, reduced.GetProperty("fees").GetProperty("balanceCents").GetInt64());
        var refunded = await JsonAsync(await clerk.PostAsync($"{path}/payments", new { kind = "Refund", amountCents = 10_00, paidOn = AgencyToday(), method = "Check", expectedVersion = await RequestVersionAsync(clerk, path) }));
        Assert.Equal(0, refunded.GetProperty("fees").GetProperty("balanceCents").GetInt64());
        var refund = refunded.GetProperty("fees").GetProperty("payments").EnumerateArray().Single(p => p.GetProperty("kind").GetString() == "Refund").GetProperty("id").GetGuid();
        var reversed = await JsonAsync(await clerk.PostAsync($"{path}/payments/{refund}/reverse", new { reason }));
        Assert.Equal(-10_00, reversed.GetProperty("fees").GetProperty("balanceCents").GetInt64());

        // The month's payments for the finance office: a file, logged, with no name in it.
        var file = await clerk.PostAsync("/api/v1/release/payments/export", new { year = AgencyToday().Year, month = AgencyToday().Month });
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("text/csv", file.Content.Headers.ContentType?.MediaType);
        var csv = Encoding.UTF8.GetString(await file.Content.ReadAsByteArrayAsync());
        Assert.Contains($"{number},Deposit,Check,R-1,60.00,60.00,", csv, StringComparison.Ordinal);
        Assert.Contains($"{number},Refund,Check,,10.00,0.00,", csv, StringComparison.Ordinal);
        Assert.Equal(1, await host.RecordOutputCountAsync(agency, RecordOutputs.ReleasePaymentList));
        foreach (var hidden in new[] { requester, payer, reason })
            Assert.DoesNotContain(hidden, csv, StringComparison.Ordinal);

        // The trail's entries say the amounts, and nothing the clerk typed, which is among their old and new values alone.
        var rows = await host.AuditRowsForAsync(clerkAccount.UserId);
        Assert.Contains(rows, r => r.Message == $"Records request {number}: deposit asked for: $60.00, statement C1.");
        Assert.Contains(rows, r => r.Message == $"Records request {number}: charge waived or reduced: $120.00 to $50.00, statement C2.");
        Assert.Single(rows, r => r.RequestName == "ExportReleasePaymentsCommand" && r.Outcome == AuditOutcomes.Succeeded && r.AggregateId == id);
        foreach (var typed in new[] { requester, payer, reason, note, "Read them here" })
            Assert.Equal(0, await host.AuditRowsSayingAsync(typed));
        // Without its random end, which can read as a phone number and is a code then.
        Assert.True(await host.AuditRowsContainingAsync("\"New\":\"For the safety meeting ") > 0);
    }

    [Fact]
    public async Task Refusals_follow_the_api_conventions()
    {
        var agency = await AgencyAsync();
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var analyst = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Analyst, agency));
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, await AgencyAsync()));
        var id = await LogAsync(clerk);
        var other = await LogAsync(clerk);
        var path = $"/api/v1/release-requests/{id}";
        object pages = new { kind = "Estimate", lines = new[] { new { kind = "StandardPage", quantity = 100 } } };
        var estimate = await JsonAsync(await clerk.PostAsync($"{path}/fees", pages), HttpStatusCode.Created);
        var statementId = estimate.GetProperty("id").GetGuid();
        var charge = await JsonAsync(await clerk.PostAsync($"{path}/fees", new { kind = "FinalCharge", lines = new[] { new { kind = "StandardPage", quantity = 100 } } }), HttpStatusCode.Created);
        var paid = await JsonAsync(await clerk.PostAsync($"{path}/payments", new { kind = "Payment", amountCents = 10_00, paidOn = AgencyToday(), method = "Cash", expectedVersion = await RequestVersionAsync(clerk, path) }));
        var paymentId = Assert.Single(paid.GetProperty("fees").GetProperty("payments").EnumerateArray()).GetProperty("id").GetGuid();
        var today = AgencyToday();
        var version = Version(estimate);

        // Every route, with a body that would be served: 403 without the permission, 404 in another agency.
        (string Route, object Body)[] steps =
        [
            ($"{path}/fees", pages),
            ($"{path}/fees/{statementId}/told", new { sentOn = today, method = "Email", expectedVersion = version }),
            ($"{path}/fees/{statementId}/letter", new { expectedVersion = version }),
            ($"{path}/fees/{statementId}/answer", new { answer = "Accepted", answeredOn = today, expectedVersion = version }),
            ($"{path}/fees/{statementId}/deposit", new { amountCents = 1_00, askedOn = today, expectedVersion = version }),
            ($"{path}/fees/earlier-unpaid", new { amountCents = 150_00, reason = "R-2026-000001", askedOn = today, statementsAccepted = true, expectedVersion = await RequestVersionAsync(clerk, path) }),
            ($"{path}/fees/{charge.GetProperty("id").GetGuid()}/waive", new { ground = "PublicInterest", toCents = 0, reason = "x", expectedVersion = Version(charge) }),
            ($"{path}/fees/{statementId}/changed-request", new { description = "Less", receivedVia = "Email", expectedVersion = await RequestVersionAsync(clerk, path) }),
            ($"{path}/payments", new { kind = "Payment", amountCents = 1_00, paidOn = today, method = "Cash", expectedVersion = await RequestVersionAsync(clerk, path) }),
            ($"{path}/payments/{paymentId}/reverse", new { reason = "x" }),
            ($"{path}/fees/{statementId}/discard", new { expectedVersion = version }),
        ];
        foreach (var (route, body) in steps)
        {
            Assert.True(HttpStatusCode.Forbidden == (await officer.PostAsync(route, body)).StatusCode, route);
            Assert.True(HttpStatusCode.NotFound == (await elsewhere.PostAsync(route, body)).StatusCode, route);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.PutAsync($"{path}/fees/{statementId}", new { lines = Array.Empty<object>() })).StatusCode);

        // Waiving a charge and reversing a payment are the issuer's: a supervisor writes requests and holds neither.
        foreach (var (route, body) in steps.Where(s => s.Route.EndsWith("/waive", StringComparison.Ordinal) || s.Route.EndsWith("/reverse", StringComparison.Ordinal)))
            Assert.Equal(HttpStatusCode.Forbidden, (await supervisor.PostAsync(route, body)).StatusCode);
        // The month's file needs both: an analyst exports records and does not read the request log; an officer does neither.
        object month = new { year = today.Year, month = today.Month };
        Assert.Equal(HttpStatusCode.Forbidden, (await analyst.PostAsync("/api/v1/release/payments/export", month)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync("/api/v1/release/payments/export", month)).StatusCode);
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await clerk.PostAsync("/api/v1/release/payments/export", new { year = today.Year, month = 13 }), HttpStatusCode.BadRequest)));

        // Another request's statement or payment is not there. One a body names is a 422: the route's request is.
        Assert.Equal(HttpStatusCode.NotFound, (await clerk.PostAsync($"/api/v1/release-requests/{other}/fees/{statementId}/letter", new { expectedVersion = version })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clerk.PostAsync($"/api/v1/release-requests/{other}/payments/{paymentId}/reverse", new { reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await clerk.PostAsync($"/api/v1/release-requests/{other}/payments",
            new { kind = "Deposit", statementId, amountCents = 1_00, paidOn = today, method = "Cash", expectedVersion = await RequestVersionAsync(clerk, $"/api/v1/release-requests/{other}") })).StatusCode);

        // A body without its date, version, lines or amount owed.
        async Task<string?> CodeAsync(string route, object body, HttpStatusCode status = HttpStatusCode.BadRequest) =>
            Problem.Code(await Problem.ReadAsync(await clerk.PostAsync(route, body), status));
        Assert.Equal("validation", await CodeAsync($"{path}/fees/{statementId}/told", new { method = "Email", expectedVersion = version }));
        Assert.Equal("validation", await CodeAsync($"{path}/fees/{statementId}/told", new { sentOn = today, method = "Email" }));
        Assert.Equal("validation", await CodeAsync($"{path}/fees", new { kind = "Estimate" }));
        Assert.Equal("validation", await CodeAsync($"{path}/fees", new { kind = "EarlierUnpaid", lines = new[] { new { kind = "Dvd", quantity = 1 } } }));
        Assert.Equal("validation", await CodeAsync($"{path}/payments", new { kind = "Payment", amountCents = 1_00, method = "Cash" }));
        Assert.Equal("bad-request", await CodeAsync($"{path}/fees/{charge.GetProperty("id").GetGuid()}/waive",
            new { ground = "PublicInterest", reason = "x", expectedVersion = Version(charge) })); // toCents left out waives nothing
        Assert.Equal("release.payment.card-number", await CodeAsync($"{path}/payments",
            new { kind = "Payment", amountCents = 1_00, paidOn = today, method = "CardAtCounter", receiptNumber = "4111 1111 1111 1111", expectedVersion = await RequestVersionAsync(clerk, path) }, HttpStatusCode.UnprocessableEntity));
        Assert.Equal("release.deposit.not-allowed", await CodeAsync($"{path}/fees/earlier-unpaid",
            new { amountCents = 150_00, reason = "R-2026-000001", askedOn = today, expectedVersion = await RequestVersionAsync(clerk, path) }, HttpStatusCode.UnprocessableEntity)); // not ticked

        // Thrown away, and gone from the request.
        var discarded = await JsonAsync(await clerk.PostAsync($"{path}/fees/{statementId}/discard", new { expectedVersion = version }));
        Assert.DoesNotContain(discarded.GetProperty("fees").GetProperty("statements").EnumerateArray(), s => s.GetProperty("id").GetGuid() == statementId);
    }

    [Fact]
    public async Task No_estimate_before_the_rates_are_confirmed_and_nothing_while_the_module_is_off()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var path = $"/api/v1/release-requests/{await LogAsync(clerk)}";
        object pages = new { kind = "Estimate", lines = new[] { new { kind = "StandardPage", quantity = 100 } } };

        var early = await clerk.PostAsync($"{path}/fees", pages);
        Assert.Equal("release.fees.rates-unconfirmed", Problem.Code(await Problem.ReadAsync(early, HttpStatusCode.UnprocessableEntity)));
        Assert.False((await JsonAsync(await clerk.GetAsync(path))).GetProperty("fees").GetProperty("ratesConfirmed").GetBoolean());

        Assert.Equal(HttpStatusCode.OK,
            (await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Release}", new { enabled = false, expectedVersion = 0 })).StatusCode);
        foreach (var (route, body) in new (string, object)[]
                 {
                     ($"{path}/fees", pages), ($"{path}/payments", new { kind = "Payment", amountCents = 1_00, paidOn = AgencyToday(), method = "Cash" }),
                     ("/api/v1/release/payments/export", new { year = 2026, month = 12 }),
                 })
            Assert.Equal("module-switched-off", Problem.Code(await Problem.ReadAsync(await clerk.PostAsync(route, body), HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task A_request_changed_in_answer_to_a_deposit_is_logged_at_its_own_address()
    {
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, await AgencyAsync()));
        var path = $"/api/v1/release-requests/{await LogAsync(clerk)}";
        var asked = await JsonAsync(await clerk.PostAsync($"{path}/fees/earlier-unpaid",
            new { amountCents = 150_00, reason = "R-2026-000001 and R-2026-000002", askedOn = AgencyToday(), statementsAccepted = true, expectedVersion = await RequestVersionAsync(clerk, path) }));
        // A deposit for earlier unpaid amounts is one "authorized by this section" too (552.263(c), (e-1)): changed in answer to it, the
        // request is a new one, once.
        var changedPath = $"{path}/fees/{Statement(asked, 1).GetProperty("id").GetGuid()}/changed-request";
        Assert.True(Statement(asked, 1).GetProperty("allowed").GetProperty("logChangedRequest").GetBoolean());
        await JsonAsync(await clerk.PostAsync(changedPath, new { description = "Only the first report", receivedVia = "Email", expectedVersion = await RequestVersionAsync(clerk, path) }), HttpStatusCode.Created);
        var refused = await clerk.PostAsync(changedPath, new { description = "Only the second report", receivedVia = "Email", expectedVersion = await RequestVersionAsync(clerk, path) });
        Assert.Equal("release.fees.changed-request", Problem.Code(await Problem.ReadAsync(refused, HttpStatusCode.UnprocessableEntity)));

        path = $"/api/v1/release-requests/{await LogAsync(clerk)}";
        var estimate = await JsonAsync(await clerk.PostAsync($"{path}/fees", new { kind = "Estimate", lines = new[] { new { kind = "StandardPage", quantity = 1200 } } }), HttpStatusCode.Created);
        var feePath = $"{path}/fees/{estimate.GetProperty("id").GetGuid()}";
        var letterPath = $"{path}/letters/{(await JsonAsync(await clerk.PostAsync($"{feePath}/letter", new { expectedVersion = Version(estimate) }), HttpStatusCode.Created)).GetProperty("id").GetGuid()}";
        var letter = await JsonAsync(await clerk.GetAsync(letterPath));
        var final = await JsonAsync(await clerk.PostAsync($"{letterPath}/final",
            new { textChecked = true, expectedVersion = Version(letter), textFingerprint = letter.GetProperty("textFingerprint").GetString() }));
        await JsonAsync(await clerk.PostAsync($"{letterPath}/sent", new { sentOn = AgencyToday(), method = "Email", expectedVersion = Version(final) }));
        var sent = Statement(await JsonAsync(await clerk.GetAsync(path)), 1);
        await JsonAsync(await clerk.PostAsync($"{feePath}/deposit", new { amountCents = 60_00, askedOn = AgencyToday(), expectedVersion = Version(sent) }));

        var changed = await clerk.PostAsync($"{feePath}/changed-request", new { description = "Only the first report", receivedVia = "Email", expectedVersion = await RequestVersionAsync(clerk, path) });
        var logged = await JsonAsync(changed, HttpStatusCode.Created);
        Assert.Equal($"/api/v1/release-requests/{logged.GetProperty("id").GetGuid()}", changed.Headers.Location?.OriginalString);
        Assert.Equal("Only the first report", (await JsonAsync(await clerk.GetAsync(changed.Headers.Location!.OriginalString))).GetProperty("description").GetString());
    }

    // ---------------------------------------------------------------------------------------------

    /// <summary>The request's own version: a payment and a new request made of a change are refused without it, or with an old one.</summary>
    private static async Task<string?> RequestVersionAsync(ApiClient clerk, string path) => Version(await JsonAsync(await clerk.GetAsync(path)));

    private static string Unique() => Guid.NewGuid().ToString("N")[..10];

    private static string? Version(JsonElement item) => item.GetProperty("version").GetString();

    /// <summary>The request's statement with this place: C1, C2.</summary>
    private static JsonElement Statement(JsonElement request, int place) =>
        request.GetProperty("fees").GetProperty("statements").EnumerateArray().Single(s => s.GetProperty("number").GetString()!.EndsWith($"-C{place}", StringComparison.Ordinal));

    /// <summary>An agency that confirmed the state's own rates and has more than 15 full-time employees.</summary>
    private async Task<Guid> AgencyAsync()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReleaseFeeRates, ReleaseFeeRules.Texas.StateRates.ToString());
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReleaseLargeStaff, "Yes");
        return agency;
    }

    private static DateOnly AgencyToday() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));

    private static async Task<Guid> LogAsync(ApiClient client, string? requester = null) =>
        (await JsonAsync(await client.PostAsync("/api/v1/release-requests", new
        {
            requesterName = requester ?? $"Requester {Unique()}", requesterKind = "Public", receivedVia = "Email", description = "The report",
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
}
