using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The register searched by the record an order covers (roadmap 1.20 PR 10e; the owner's decision of 31 December 2026): what is found is what the order's own page shows, and
/// whatever keeps an order or a record from somebody has the answer of a number that is nobody's.
/// </summary>
public sealed class CourtOrderSearchTests : CourtOrderPersonForgottenHarness
{
    private Task<IReadOnlyList<CourtOrderListItemDto>> FindAsync(string type, long number) => Send(new SearchCourtOrdersByRecordQuery(type, number));

    private async Task<Guid[]> IdsAsync(string type, long number) => (await FindAsync(type, number)).Select(o => o.Id).ToArray();

    private async Task<long> NumberAsync(string type, Guid id)
    {
        await using var db = CreateDb();
        return type switch
        {
            CourtOrders.ArrestRecord => await db.Arrests.IgnoreQueryFilters().Where(x => x.Id == id).Select(x => x.RecordNumber).SingleAsync(),
            CourtOrders.CitationRecord => await db.Citations.IgnoreQueryFilters().Where(x => x.Id == id).Select(x => x.RecordNumber).SingleAsync(),
            CourtOrders.IncidentRecord => await db.Incidents.IgnoreQueryFilters().Where(x => x.Id == id).Select(x => x.RecordNumber).SingleAsync(),
            CourtOrders.NameRecord => await db.Names.IgnoreQueryFilters().Where(x => x.Id == id).Select(x => x.RecordNumber).SingleAsync(),
            _ => await db.FieldContacts.IgnoreQueryFilters().Where(x => x.Id == id).Select(x => x.RecordNumber).SingleAsync(),
        };
    }

    /// <summary>The trail's row of the search, whole but for what every row has of its own: its ids, its times and what seals it.</summary>
    private async Task<(AuditLogReadModel Row, string Said)> RowOfAsync(Func<Task> search)
    {
        async Task<List<AuditLogReadModel>> AllAsync()
        {
            await using var db = CreateDb();
            return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => a.RequestName == nameof(SearchCourtOrdersByRecordQuery)).ToListAsync();
        }
        var before = (await AllAsync()).Select(a => a.Id).ToHashSet();
        await search();
        var row = Assert.Single(await AllAsync(), a => !before.Contains(a.Id));
        return (row, JsonSerializer.Serialize(new
        {
            row.EventType, row.Severity, row.JurisdictionId, row.AgencyId, row.AggregateId, row.AggregateVersion, row.RecordType, row.ActionType, row.UserId, row.Message, row.Payload,
            row.Category, row.Outcome, row.Source, row.RecordNumber, row.SubjectCount, row.RestrictedRecordId, row.ResponseBytes,
            Subjects = row.Subjects.Select(s => new { s.Ordinal, s.RecordType, s.RecordId, s.RecordNumber }).ToList(),
        }));
    }

    [Fact]
    public async Task The_orders_on_a_record_are_found_by_its_type_and_number_the_newest_first_and_as_the_queue_lists_them()
    {
        var r = await ArrestAsync();
        var citation = await CitationAsync(r.NameId, "CT-26-SR1", r.IncidentNumber);
        var contact = await ContactAsync(r.NameId);
        var other = await QuietArrestAsync("AR-26-SR2", "Vexley", "Orson");
        var first = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.CitationRecord, citation), (CourtOrders.NameRecord, r.NameId));
        var second = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasJuvenileSealing);
        foreach (var (type, id) in new[] { (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.FieldContactRecord, contact) })
            await Send(new AddCourtOrderScopeLineCommand(second, null, type, id, CourtOrders.Seal, Instruction: "Adviser: as the order says."));
        await OrderAsync((CourtOrders.ArrestRecord, other.ArrestId));

        Assert.Equal([second, first], await IdsAsync(CourtOrders.ArrestRecord, r.ArrestRecordNumber));
        Assert.Equal([first], await IdsAsync(CourtOrders.CitationRecord, await NumberAsync(CourtOrders.CitationRecord, citation)));
        Assert.Equal([first], await IdsAsync(CourtOrders.NameRecord, await NumberAsync(CourtOrders.NameRecord, r.NameId)));
        Assert.Equal([second], await IdsAsync(CourtOrders.IncidentRecord, r.IncidentNumber));
        Assert.Equal([second], await IdsAsync(CourtOrders.FieldContactRecord, await NumberAsync(CourtOrders.FieldContactRecord, contact)));
        // A number is its own type's: no other record that happens to have it is found.
        Assert.Empty(await IdsAsync(CourtOrders.IncidentRecord, other.IncidentNumber));

        var queued = (await Send(new GetCourtOrdersQuery())).Items.Where(o => o.Id == first || o.Id == second).OrderByDescending(o => o.Number).ToList();
        Assert.Equal(JsonSerializer.Serialize(queued), JsonSerializer.Serialize(await FindAsync(CourtOrders.ArrestRecord, r.ArrestRecordNumber)));
    }

    /// <summary>A case has no number, and a warrant is on no order's scope.</summary>
    [Theory]
    [InlineData(CourtOrders.CaseRecord, 1)]
    [InlineData(CourtOrders.WarrantRecord, 1)]
    [InlineData("Vehicle", 1)]
    [InlineData(CourtOrders.ArrestRecord, 0)]
    public async Task A_type_without_a_number_on_an_order_or_no_number_is_refused(string type, long number) =>
        await Assert.ThrowsAsync<ValidationException>(() => FindAsync(type, number));

    /// <summary>
    /// Nothing tells these apart, in the answer or in the trail: a number that is nobody's, a record that a court sealed, one that an order destroyed, one on an order that only a
    /// custodian of records finds, and one on a line that is kept from the caller because of whose name is behind a pseudonym.
    /// </summary>
    [Fact]
    public async Task Whatever_is_kept_from_the_caller_has_the_answer_of_a_number_that_is_nobodys()
    {
        var closed = await QuietArrestAsync("AR-26-SR3");
        var exempted = await QuietArrestAsync("AR-26-SR4", "Vexley", "Orson");
        await CarryOutAsync(await SealingAsync(
            (CourtOrders.ArrestRecord, closed.ArrestId, CourtOrders.Seal), (CourtOrders.ArrestRecord, exempted.ArrestId, CourtOrders.Exempt)));
        var shared = await SharedReportAsync();
        await EarlierAsync(CourtOrders.Restrict, shared, (CourtOrders.ArrestRecord, shared.ArrestId), (CourtOrders.IncidentRecord, shared.IncidentId));
        // Last: SQLite gives the number of a row that is gone to the next one.
        var gone = await QuietArrestAsync("AR-26-SR5", "Brackenbury", "Thaddeus");
        await DestroyedAsync(gone.ArrestId);
        (string Type, long Number)[] asked =
        [
            (CourtOrders.ArrestRecord, 987_654), (CourtOrders.ArrestRecord, closed.ArrestRecordNumber), (CourtOrders.ArrestRecord, gone.ArrestRecordNumber),
            (CourtOrders.ArrestRecord, exempted.ArrestRecordNumber), (CourtOrders.IncidentRecord, shared.IncidentNumber),
        ];

        ActAs(UserB, AgencyA);
        ActWith(NoCustodian.Except([Permissions.RecordsPseudonym]).ToHashSet());
        var answers = new List<(string Found, string Said)>();
        foreach (var (type, number) in asked)
        {
            var found = "";
            var (_, said) = await RowOfAsync(async () => found = JsonSerializer.Serialize(await FindAsync(type, number)));
            answers.Add((found, said));
        }
        Assert.Equal("[]", answers[0].Found);
        Assert.All(answers, a => Assert.Equal(answers[0], a));
        Assert.DoesNotContain("987654", answers[0].Said, StringComparison.Ordinal);

        // Whoever may know finds each but the one that is destroyed: the order's own line keeps its number, and is not looked at.
        AsCustodian();
        Assert.Single(await IdsAsync(CourtOrders.ArrestRecord, closed.ArrestRecordNumber));
        Assert.Single(await IdsAsync(CourtOrders.ArrestRecord, exempted.ArrestRecordNumber));
        Assert.Single(await IdsAsync(CourtOrders.IncidentRecord, shared.IncidentNumber));
        Assert.Empty(await IdsAsync(CourtOrders.ArrestRecord, gone.ArrestRecordNumber));
    }

    [Theory]
    [InlineData(Permissions.ArrestRead)]
    [InlineData(Permissions.RestrictedNondisclosure)]
    public async Task A_record_that_the_caller_cannot_open_is_nobodys_number_too(string missing)
    {
        var r = await QuietArrestAsync("AR-26-SR6");
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NondisclosureAccess, NondisclosureAccesses.PermissionOnly));
        await CarryOutAsync(await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId)));
        Assert.Single(await IdsAsync(CourtOrders.ArrestRecord, r.ArrestRecordNumber));

        ActWith(Clerk.Except([missing]).ToHashSet());
        Assert.Empty(await IdsAsync(CourtOrders.ArrestRecord, r.ArrestRecordNumber));
    }

    [Fact]
    public async Task Only_a_reader_of_the_register_searches_it()
    {
        ActWith(Clerk.Except([Permissions.CourtOrderRead]).ToHashSet());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => FindAsync(CourtOrders.ArrestRecord, 1));
    }

    /// <summary>Beside the orders that were found, the number would say which record an order is about: no other row of the trail does (D25).</summary>
    [Fact]
    public async Task The_trail_has_the_orders_that_were_found_and_not_what_was_asked()
    {
        var r = await QuietArrestAsync("AR-26-SR7");
        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.RecordNumber, 870_341));

        var (row, said) = await RowOfAsync(async () => Assert.Single(await FindAsync(CourtOrders.ArrestRecord, 870_341)));

        Assert.Equal(AuditSubjects.CourtOrder, row.RecordType);
        Assert.Equal([orderId], Named(row));
        Assert.Equal(1, row.SubjectCount);
        Assert.DoesNotContain("870341", said, StringComparison.Ordinal);
        Assert.DoesNotContain(r.ArrestId.ToString(), said, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"" + CourtOrders.ArrestRecord, said, StringComparison.Ordinal);
    }

    /// <summary>What the search is for: a court's later paper arrives, and the register has forgotten whom the order was about.</summary>
    [Theory]
    [InlineData(CourtOrders.Restrict)]
    [InlineData(CourtOrders.Seal)]
    public async Task An_order_that_forgot_its_person_is_found_by_the_record_it_still_closes(string effect)
    {
        var r = await SharedReportAsync();
        var earlier = await EarlierAsync(effect, r, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        var arrest = (await OrderInDbAsync(earlier)).ScopeLines.Single(l => l.RecordId == r.ArrestId).RecordNumber ?? throw new InvalidOperationException("The line kept no number.");
        await TakenOutAsync(r);
        await AssertForgottenAsync(earlier, r.IncidentId);

        Assert.Contains(earlier, await IdsAsync(CourtOrders.IncidentRecord, r.IncidentNumber));
        // Its arrest was destroyed, and neither order says what number it had.
        Assert.Empty(await IdsAsync(CourtOrders.ArrestRecord, arrest));
    }

    /// <summary>An order that ended and was reduced does not say on its page which report it took the person out of (D28), so that report does not lead to it.</summary>
    [Fact]
    public async Task A_report_that_an_order_took_somebody_out_of_leads_to_it_until_it_ended()
    {
        var r = await SharedReportAsync();
        var orderId = await TakenOutAsync(r);
        Assert.Equal([orderId], await IdsAsync(CourtOrders.IncidentRecord, r.IncidentNumber));
        Assert.NotNull((await GetAsync(orderId)).ScopeLines.Single(l => l.RecordType == CourtOrders.IncidentRecord).RecordId);

        await EndAsync(orderId);

        Assert.True((await OrderInDbAsync(orderId)).IsReduced);
        Assert.Null((await GetAsync(orderId)).ScopeLines.Single(l => l.RecordType == CourtOrders.IncidentRecord).RecordId);
        Assert.Empty(await IdsAsync(CourtOrders.IncidentRecord, r.IncidentNumber));
    }

    [Fact]
    public async Task A_merged_name_is_found_by_either_number_and_a_deleted_arrest_as_the_page_shows_it()
    {
        var r = await QuietArrestAsync("AR-26-SR8");
        var alike = await CreateNameAsync("Quillfeather", "Marlow", new DateTime(1990, 4, 12));
        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.NameRecord, r.NameId));
        var (kept, retired) = (await NumberAsync(CourtOrders.NameRecord, alike), await NumberAsync(CourtOrders.NameRecord, r.NameId));
        Assert.Empty(await IdsAsync(CourtOrders.NameRecord, kept));

        await MergeAsync(alike, r.NameId);

        Assert.Equal([orderId], await IdsAsync(CourtOrders.NameRecord, kept));
        Assert.Equal([orderId], await IdsAsync(CourtOrders.NameRecord, retired));

        await Send(new SoftDeleteArrestCommand(r.ArrestId));
        Assert.True((await GetAsync(orderId)).ScopeLines.Single(l => l.RecordType == CourtOrders.ArrestRecord).Readable);
        Assert.Equal([orderId], await IdsAsync(CourtOrders.ArrestRecord, r.ArrestRecordNumber));
    }
}
