using System.Net;
using Modules.Records.Application.Abstractions;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Agency numbers over HTTP (roadmap 3.10): a second arrest or citation with a number in use is refused at the number's field, and <c>GET /record-numbers/duplicates</c> lists the
/// ones shared since before that, for the roles that may correct a report's number.
/// </summary>
public sealed class RecordNumberApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task A_clerk_lists_the_shared_numbers_and_giving_one_record_another_number_clears_its_line()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var nameId = await CreatePersonAsync(officer);
        var first = await CreateArrestAsync(officer, nameId);
        var second = await CreateArrestAsync(officer, nameId);
        await host.ShareArrestNumberAsync(first, second);

        var page = await JsonAsync(await clerk.GetAsync("/api/v1/record-numbers/duplicates?pageSize=10"));
        Assert.Equal((1, 1, 10), (page.GetProperty("totalCount").GetInt32(), page.GetProperty("pageNumber").GetInt32(), page.GetProperty("pageSize").GetInt32()));
        var shared = page.GetProperty("items")[0];
        Assert.Equal("Arrest", shared.GetProperty("recordType").GetString());
        Assert.Equal(2, shared.GetProperty("recordCount").GetInt32());
        var records = shared.GetProperty("records").EnumerateArray().ToList();
        Assert.Equal([first, second], records.Select(r => r.GetProperty("id").GetGuid()));
        Assert.Equal("2026-11-20", records[1].GetProperty("on").GetString());
        Assert.Equal("Draft", records[1].GetProperty("status").GetString());
        Assert.True(records[1].GetProperty("recordNumber").GetInt64() > 0);

        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{second}/lock")).StatusCode);
        await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{second}", new { nameId, arrestNum = "26-ONLY", arrestedAt = "2026-11-20T14:30:00" }));
        Assert.Equal(0, (await JsonAsync(await clerk.GetAsync("/api/v1/record-numbers/duplicates"))).GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task A_number_another_arrest_or_citation_has_is_400_on_its_field_in_any_letter_case()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var person = await CreatePersonAsync(officer);
        object Arrest(string number) => new { nameId = person, arrestedAt = "2026-11-20T14:30:00", arrestNum = number };
        object Citation(string number) => new { description = "Speeding", issueDate = "2026-11-20T14:30:00", citationNum = number };

        await JsonAsync(await officer.PostAsync("/api/v1/arrests", Arrest("26-API1")), HttpStatusCode.Created);
        var taken = await Problem.ReadAsync(await officer.PostAsync("/api/v1/arrests", Arrest("26-api1 ")), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(taken));
        Assert.Equal("Another arrest in your agency already has the number 26-api1.", taken.GetProperty("errors").GetProperty("ArrestNum")[0].GetString());

        // An arrest and a citation may have the same number; two citations may not.
        await JsonAsync(await officer.PostAsync("/api/v1/citations", Citation("26-API1")), HttpStatusCode.Created);
        taken = await Problem.ReadAsync(await officer.PostAsync("/api/v1/citations", Citation("26-API1")), HttpStatusCode.BadRequest);
        Assert.Equal("Another citation in your agency already has the number 26-API1.", taken.GetProperty("errors").GetProperty("CitationNum")[0].GetString());
    }

    [Fact]
    public async Task The_list_is_403_for_an_officer_and_a_page_past_the_limit_is_400()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));

        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await officer.GetAsync("/api/v1/record-numbers/duplicates"), HttpStatusCode.Forbidden)));
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(await clerk.GetAsync("/api/v1/record-numbers/duplicates?pageSize=5000"), HttpStatusCode.BadRequest)));
    }
}
