using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Names.Commands.SaveNameEmail;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// What a court order does to the past values of name records (roadmap 1.29, D15): none outlives its record, its detail row or the report that gave it,
/// and carrying the order out writes none. That every pointer of the store is followed is in <see cref="CourtOrderExecutorWalkTests"/>.
/// </summary>
public sealed class CourtOrderIndexFactTests : CourtOrderExecutorHarness
{
    private const string WasPhone = "806-555-0142", WasEmail = "quill@example.test";

    private async Task SetPhoneAsync(Guid nameId, string? phone)
    {
        await using var db = CreateDb();
        db.Entry(await db.Names.SingleAsync(n => n.Id == nameId)).Property(n => n.PrimaryPhone).CurrentValue = phone;
        await db.SaveChangesAsync();
    }

    private async Task<List<IndexFact>> FactsAsync()
    {
        await using var db = CreateDb();
        return await db.IndexFacts.AsNoTracking().OrderBy(f => f.RecordedAtUtc).ToListAsync();
    }

    [Fact]
    public async Task A_removed_person_leaves_no_past_value_whichever_agency_typed_over_it()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await SetPhoneAsync(r.NameId, WasPhone);
        // Another agency's correction of the shared record makes the value that it ended nothing of theirs.
        ActAs(UserB, AgencyB);
        await SetPhoneAsync(r.NameId, null);
        ActAs(UserA, AgencyA);
        Assert.Contains(await FactsAsync(), f => f.RecordedByAgencyId == AgencyB);
        // Their line of "My recent work" is theirs, and refuses the order before this store and after it alike (CheckOwnersAsync). It is not what is asked here.
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Set<UserRecordChange>().IgnoreQueryFilters().Where(c => c.AgencyId == AgencyB).ExecuteDeleteAsync());

        await CarryOutAsync(await ConfirmedAsync(
            (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.NameRecord, r.NameId)));

        Assert.Empty(await FactsAsync());
        Assert.Empty(await TracesAsync([WasPhone]));
    }

    [Fact]
    public async Task What_only_a_removed_report_gave_goes_with_it_from_a_detail_that_another_report_gave_since()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var witness = await CreateNameAsync("Harbour", "Odette", new DateTime(1971, 2, 3));
        var later = await CreateIncidentAsync();
        var email = await Send(new SaveNameEmailCommand(witness, null, WasEmail, InvolvementOwnerTypes.Arrest, r.ArrestId));
        await Send(new SaveNameEmailCommand(witness, email, "odette@example.test", InvolvementOwnerTypes.Incident, later));
        Assert.Equal([(Guid?)r.ArrestId, later], (await FactsAsync()).Select(f => f.SourceOwnerId));

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        var left = Assert.Single(await FactsAsync());
        Assert.Equal(((Guid?)later, "odette@example.test", (Guid?)email), (left.SourceOwnerId, left.Value, left.ItemId));
        Assert.Empty(await TracesAsync([WasEmail]));
    }

    [Fact]
    public async Task A_detail_that_goes_with_its_report_takes_its_past_values_along_and_nothing_says_that_it_went()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var witness = await CreateNameAsync("Harbour", "Odette", new DateTime(1971, 2, 3));
        await SetPhoneAsync(witness, WasPhone); // theirs to keep: no report gave it
        var email = await Send(new SaveNameEmailCommand(witness, null, WasEmail));
        await Send(new SaveNameEmailCommand(witness, email, "other@example.test", InvolvementOwnerTypes.Arrest, r.ArrestId));
        Assert.Equal(3, (await FactsAsync()).Count);

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        Assert.Equal("primary-phone", Assert.Single(await FactsAsync()).Field);
        Assert.Empty(await TracesAsync([WasEmail, "other@example.test"]));
    }
}
