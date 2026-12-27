using FluentValidation;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.RestoreArrest;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Commands.UpdateCitationDetails;
using Modules.Records.Application.Incidents.Commands.CorrectIncidentNumber;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.RecordNumbering;

/// <summary>
/// The list of numbers in use (roadmap 3.10, <c>Documents/specs/3.10-record-numbers.md</c>) through the real pipeline: a second use of an arrest's, a citation's or an
/// incident's number is refused, an automatic number goes past the ones in use, and the numbers two records already shared are kept and listed. The PostgreSQL side, two
/// saves at once among it, is in <c>PostgresRecordNumberTests</c>.
/// </summary>
public sealed class RecordNumberTests : MasterIndexHarness
{
    // 9 PM on 31 December 2030 in the agency's zone, and already 2031 in UTC.
    private static readonly DateTimeOffset NewYearsEve = new(2031, 1, 1, 3, 0, 0, TimeSpan.Zero);
    private static readonly DateTime When = new(2026, 7, 14, 22, 40, 0);
    private readonly Clock _clock = new() { Now = new DateTimeOffset(2030, 6, 15, 18, 0, 0, TimeSpan.Zero) };

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<TimeProvider>(_clock);
        services.AddScoped<IncidentFactory>();
    }

    // ---- A typed number ----

    [Theory]
    [InlineData("26-A7")]
    [InlineData("26-a7")]
    [InlineData(" 26-A7\t")]
    [InlineData("26-A7\u00A0")]
    public async Task A_second_arrest_or_citation_with_a_number_is_refused_at_its_field_in_any_case_and_with_blanks_around_it(string typed)
    {
        await ArrestAsync("26-A7");
        await CitationAsync("26-A7");

        var arrest = await Assert.ThrowsAsync<ValidationException>(() => ArrestAsync(typed));
        var citation = await Assert.ThrowsAsync<ValidationException>(() => CitationAsync(typed));

        var (onArrest, onCitation) = (Assert.Single(arrest.Errors), Assert.Single(citation.Errors));
        Assert.Equal(("ArrestNum", $"Another arrest in your agency already has the number {typed.Trim()}."), (onArrest.PropertyName, onArrest.ErrorMessage));
        Assert.Equal(("CitationNum", $"Another citation in your agency already has the number {typed.Trim()}."), (onCitation.PropertyName, onCitation.ErrorMessage));
        // Refused before anything was written.
        await using var db = CreateDb();
        Assert.Equal((1, 1), (await db.Arrests.CountAsync(), await db.Citations.CountAsync()));
    }

    [Fact]
    public async Task A_number_that_only_looks_like_anothers_is_refused_and_one_a_record_already_has_is_left_alone()
    {
        const string alike = "26-A7\u200b";
        await ArrestAsync("26-A7");
        var id = await ArrestAsync("26-A8");

        Assert.Contains("doesn't show", Assert.Single((await Assert.ThrowsAsync<ValidationException>(() => ArrestAsync(alike))).Errors).ErrorMessage);
        Assert.Equal("ArrestNum", Assert.Single((await Assert.ThrowsAsync<ValidationException>(() => SaveArrestAsync(id, alike))).Errors).PropertyName);
        Assert.Equal("CitationNum", Assert.Single((await Assert.ThrowsAsync<ValidationException>(() => CitationAsync(alike))).Errors).PropertyName);

        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.ArrestNum, alike));
        await SaveArrestAsync(id, alike);
    }

    [Fact]
    public async Task A_second_incident_with_a_number_is_refused_at_its_field()
    {
        await IncidentAsync("26-00301");

        var refused = await Assert.ThrowsAsync<ValidationException>(() => IncidentAsync("26-00301"));

        Assert.Equal("Details.IncidentNum", Assert.Single(refused.Errors).PropertyName);
    }

    [Fact]
    public async Task Another_agencys_record_and_a_record_of_another_type_may_have_the_number()
    {
        await ArrestAsync("26-1");
        await CitationAsync("26-1");
        await IncidentAsync("26-1");
        ActAs(UserB, AgencyB);
        await ArrestAsync("26-1");

        await using var db = CreateDb();
        Assert.Equal(4, await db.RecordNumbersInUse.IgnoreQueryFilters().CountAsync(n => n.Number == "26-1" && n.Occurrence == 1));
    }

    [Fact]
    public async Task A_deleted_arrest_keeps_its_number_and_can_be_restored()
    {
        var id = await ArrestAsync("26-1");
        await Send(new SoftDeleteArrestCommand(id));

        await Assert.ThrowsAsync<ValidationException>(() => ArrestAsync("26-1"));

        await Send(new RestoreArrestCommand(id));
        Assert.Equal("26-1", await ArrestNumberAsync(id));
    }

    [Fact]
    public async Task A_save_that_gives_an_arrest_or_a_citation_anothers_number_is_refused_and_its_own_in_other_letters_is_not()
    {
        await ArrestAsync("26-A1");
        await CitationAsync("C-A1");
        var arrest = await ArrestAsync("26-A2");
        var citation = await CitationAsync("C-A2");

        var onArrest = await Assert.ThrowsAsync<ValidationException>(() => SaveArrestAsync(arrest, "26-a1"));
        var onCitation = await Assert.ThrowsAsync<ValidationException>(() => SaveCitationAsync(citation, "c-a1"));
        var onDetails = await Assert.ThrowsAsync<ValidationException>(() => Send(Versioned(new UpdateCitationDetailsCommand(citation, null, "Speeding", When, null, "c-a1"))));
        Assert.Equal(["ArrestNum", "CitationNum", "CitationNum"], new[] { onArrest, onCitation, onDetails }.Select(e => Assert.Single(e.Errors).PropertyName));

        await SaveArrestAsync(arrest, "26-a2");
        await SaveCitationAsync(citation, "c-a2");
        Assert.Equal("26-a2", await ArrestNumberAsync(arrest));
        Assert.Equal("c-a2", await CitationNumberAsync(citation));
    }

    [Fact]
    public async Task A_page_that_is_out_of_date_is_told_that_before_its_number_is_checked()
    {
        await ArrestAsync("26-V1");
        await CitationAsync("C-V1");
        var arrest = await ArrestAsync("26-V2");
        var citation = await CitationAsync("C-V2");
        await using var db = CreateDb();
        var stored = await db.Arrests.AsNoTracking().SingleAsync(a => a.Id == arrest);

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(
            Versioned(new SaveArrestPageCommand(arrest, stored.NameId!.Value, stored.ArrestedAt, stored.ArrestTypeId, "26-V1")) with { ExpectedVersion = Guid.NewGuid() }));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(
            Versioned(new SaveCitationPageCommand(citation, null, "Speeding", When, null, "C-V1")) with { ExpectedVersion = Guid.NewGuid() }));
    }

    [Fact]
    public async Task A_number_is_free_again_once_its_record_has_another_or_none()
    {
        var changed = await ArrestAsync("26-1");
        var cleared = await ArrestAsync("26-2");

        await SaveArrestAsync(changed, "26-3");
        await SaveArrestAsync(cleared, "");

        await ArrestAsync("26-1");
        await ArrestAsync("26-2");
        Assert.Equal(["26-1", "26-2", "26-3"], await ListedAsync(InvolvementOwnerTypes.Arrest));
    }

    [Fact]
    public async Task What_no_handler_checked_the_database_refuses_with_the_same_words()
    {
        var name = await CreateNameAsync("DOYLE", "SAM");
        await ArrestAsync("26-1", name);
        await using var db = CreateDb();
        db.Arrests.Add(new Modules.Records.Domain.Factories.ArrestFactory().Create(JurisdictionId, AgencyA, name, When, "26-1", null));

        var refused = await Assert.ThrowsAsync<DomainException>(() => db.SaveChangesAsync());

        Assert.Equal(("arrest.number.taken", "Another arrest in your agency already has the number 26-1."), (refused.Code, refused.Message));
        Assert.IsAssignableFrom<DbUpdateException>(refused.InnerException);
    }

    // ---- An automatic number ----

    [Fact]
    public async Task A_report_number_typed_or_corrected_to_the_next_automatic_one_is_skipped()
    {
        Assert.Equal("2030-000001", await IncidentNumberAsync(await IncidentAsync("")));
        await IncidentAsync("2030-000002");
        var mistyped = await IncidentAsync("2030-0003");
        await Send(new CorrectIncidentNumberCommand(mistyped, "2030-000003", "Two zeros missing."));

        Assert.Equal("2030-000004", await IncidentNumberAsync(await IncidentAsync("")));
        Assert.Equal("2030-000005", await IncidentNumberAsync(await IncidentAsync("")));
    }

    [Fact]
    public async Task An_automatic_arrest_and_citation_number_goes_past_a_long_run_of_numbers_in_use()
    {
        await FormatAsync(ConfigurationKeys.ArrestFormat, "yy-Axxx");
        await FormatAsync(ConfigurationKeys.CitationFormat, "yy-Cxxx");
        var name = await CreateNameAsync("DOYLE", "SAM");
        await using (var db = CreateDb())
        {
            // The list alone is asked, so its rows stand for the records; the last but one is free.
            foreach (var number in Enumerable.Range(1, 125).Where(n => n != 124))
            {
                db.RecordNumbersInUse.Add(new RecordNumberInUse(JurisdictionId, AgencyA, InvolvementOwnerTypes.Arrest, Guid.NewGuid(), $"30-A{number:000}"));
                db.RecordNumbersInUse.Add(new RecordNumberInUse(JurisdictionId, AgencyA, InvolvementOwnerTypes.Citation, Guid.NewGuid(), $"30-C{number:000}"));
            }
            await db.SaveChangesAsync();
        }

        Assert.Equal(["30-A124", "30-A126"], [await ArrestNumberAsync(await ArrestAsync("", name)), await ArrestNumberAsync(await ArrestAsync("", name))]);
        Assert.Equal(["30-C124", "30-C126"], [await CitationNumberAsync(await CitationAsync("")), await CitationNumberAsync(await CitationAsync(""))]);
        await using var after = CreateDb();
        Assert.All(await after.AgencySequenceCounters.IgnoreQueryFilters().ToListAsync(), c => Assert.Equal(126, c.NextValue));
    }

    [Fact]
    public async Task An_automatic_number_has_the_agencys_own_date()
    {
        _clock.Now = NewYearsEve;
        await FormatAsync(ConfigurationKeys.ArrestFormat, "yyyymmdd-xxx");

        Assert.Equal("2030-000001", await IncidentNumberAsync(await IncidentAsync("")));
        Assert.Equal("20301231-001", await ArrestNumberAsync(await ArrestAsync("")));
        _clock.Now = NewYearsEve.AddHours(3);
        Assert.Equal("2031-000001", await IncidentNumberAsync(await IncidentAsync("")));
        Assert.Equal("20310101-001", await ArrestNumberAsync(await ArrestAsync("")));
    }

    [Fact]
    public async Task A_format_with_no_sequence_is_refused_and_takes_nothing()
    {
        await FormatAsync(ConfigurationKeys.CitationFormat, "yyyy-C");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => CitationAsync(""));

        Assert.Contains("\"yyyy-C\" has no sequence", refused.Message);
        await using var db = CreateDb();
        Assert.False(await db.AgencySequenceCounters.IgnoreQueryFilters().AnyAsync());
    }

    // ---- Numbers shared since before the list ----

    [Fact]
    public async Task Numbers_shared_before_the_list_was_made_are_kept_and_no_third_record_gets_them()
    {
        var (first, second, third) = await SharedAsync(" 26-S1", "26-s1", "26-S1");

        Assert.Equal([(first, 1), (second, 2), (third, 3)], await OccurrencesAsync("26-S1"));
        Assert.Equal([" 26-S1", "26-s1", "26-S1"], [await ArrestNumberAsync(first), await ArrestNumberAsync(second), await ArrestNumberAsync(third)]);
        // Again at the next start: nothing changes.
        Assert.Equal(2, await SyncAsync());
        Assert.Equal([(first, 1), (second, 2), (third, 3)], await OccurrencesAsync("26-S1"));

        await Assert.ThrowsAsync<ValidationException>(() => ArrestAsync("26-S1"));
        // One of them can still be saved with the number it has.
        await SaveArrestAsync(second, "26-s1");
        Assert.Equal([(first, 1), (second, 2), (third, 3)], await OccurrencesAsync("26-S1"));
    }

    [Fact]
    public async Task A_shared_number_passes_to_the_next_record_when_the_one_that_holds_it_gets_another()
    {
        var (first, second, third) = await SharedAsync("26-S1", "26-S1", "26-S1");

        await SaveArrestAsync(first, "26-S2");
        Assert.Equal([(second, 1), (third, 3)], await OccurrencesAsync("26-S1"));
        await SaveArrestAsync(third, "26-S3");
        Assert.Equal([(second, 1)], await OccurrencesAsync("26-S1"));
        await Assert.ThrowsAsync<ValidationException>(() => ArrestAsync("26-S1"));

        await SaveArrestAsync(second, "");
        Assert.Empty(await OccurrencesAsync("26-S1"));
        await ArrestAsync("26-S1");
    }

    [Fact]
    public async Task A_start_puts_right_what_was_written_without_the_list()
    {
        var renumbered = await ArrestAsync("26-1");
        var cleared = await ArrestAsync("26-2");
        var removed = await ArrestAsync("26-3");
        var kept = await ArrestAsync("26-4");
        var missing = await CitationAsync("26-1");
        await using (var db = CreateDb())
        {
            // As the previous image, or a court order's own statements, would leave them. Now two arrests have 26-4.
            await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == renumbered).ExecuteUpdateAsync(s => s.SetProperty(a => a.ArrestNum, " 26-4 "));
            await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == cleared).ExecuteUpdateAsync(s => s.SetProperty(a => a.ArrestNum, "  "));
            await db.Set<RecordNumberInUse>().IgnoreQueryFilters().Where(n => n.RecordId == missing).ExecuteDeleteAsync();
            db.Add(new RecordNumberInUse(JurisdictionId, AgencyA, InvolvementOwnerTypes.Citation, Guid.NewGuid(), "26-9"));
            await db.SaveChangesAsync();
        }

        Assert.Equal(1, await SyncAsync());

        Assert.Equal([(kept, 1), (renumbered, 2)], await OccurrencesAsync("26-4"));
        Assert.Equal(["26-3", "26-4", "26-4"], await ListedAsync(InvolvementOwnerTypes.Arrest));
        Assert.Equal(["26-1"], await ListedAsync(InvolvementOwnerTypes.Citation));
        Assert.Equal(removed, Assert.Single(await OccurrencesAsync("26-3")).Record);

        // The record that held a shared number goes, its row with it, and the next start gives the number to the other.
        await using (var db = CreateDb())
            await db.Set<RecordNumberInUse>().IgnoreQueryFilters().Where(n => n.RecordId == kept).ExecuteDeleteAsync();
        await using (var db = CreateDb())
            await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == kept).ExecuteUpdateAsync(s => s.SetProperty(a => a.ArrestNum, ""));
        Assert.Equal(0, await SyncAsync());
        Assert.Equal([(renumbered, 1)], await OccurrencesAsync("26-4"));
    }

    // ---- Support ----

    /// <summary>Three arrests that had one number before there was a list, the oldest first, and the start that made the list.</summary>
    private async Task<(Guid First, Guid Second, Guid Third)> SharedAsync(string first, string second, string third)
    {
        Guid[] ids = [await ArrestAsync("26-X1"), await ArrestAsync("26-X2"), await ArrestAsync("26-X3")];
        string[] numbers = [first, second, third];
        await using (var db = CreateDb())
        {
            for (var i = 0; i < 3; i++)
            {
                var (id, number, created) = (ids[i], numbers[i], new DateTime(2026, 1, 1 + i, 0, 0, 0, DateTimeKind.Utc));
                await db.Arrests.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.ArrestNum, number).SetProperty(a => a.CreatedAt, created));
            }
            await db.Set<RecordNumberInUse>().IgnoreQueryFilters().ExecuteDeleteAsync();
        }
        Assert.Equal(2, await SyncAsync());
        return (ids[0], ids[1], ids[2]);
    }

    private async Task<int> SyncAsync()
    {
        await using var db = CreateDb();
        return await RecordNumberList.SyncAsync(db, CancellationToken.None);
    }

    private async Task<List<(Guid Record, int Occurrence)>> OccurrencesAsync(string number)
    {
        await using var db = CreateDb();
        return (await db.RecordNumbersInUse.IgnoreQueryFilters().AsNoTracking().Where(n => n.RecordType == InvolvementOwnerTypes.Arrest && n.Number == number)
            .OrderBy(n => n.Occurrence).ToListAsync()).Select(n => (n.RecordId, n.Occurrence)).ToList();
    }

    private async Task<List<string>> ListedAsync(string recordType)
    {
        await using var db = CreateDb();
        return await db.RecordNumbersInUse.IgnoreQueryFilters().Where(n => n.RecordType == recordType).Select(n => n.Number).OrderBy(n => n).ToListAsync();
    }

    private async Task FormatAsync(string key, string format)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, key, format));
        await db.SaveChangesAsync();
    }

    private async Task<Guid> ArrestAsync(string number, Guid? name = null)
    {
        var record = await Send(new CreateArrestCommand(name ?? await CreateNameAsync("DOYLE", "SAM"), When, [], number));
        await using var db = CreateDb();
        return await db.Arrests.Where(a => a.RecordNumber == record).Select(a => a.Id).SingleAsync();
    }

    private async Task<Guid> CitationAsync(string number)
    {
        var record = await Send(new CreateCitationCommand("Speeding", When, [], number));
        await using var db = CreateDb();
        return await db.Citations.Where(c => c.RecordNumber == record).Select(c => c.Id).SingleAsync();
    }

    private async Task<Guid> IncidentAsync(string number)
    {
        var record = await Send(new CreateIncidentCommand(new IncidentDetails { IncidentNum = number, Description = "Numbered", LocalNum = string.Empty }));
        await using var db = CreateDb();
        return await db.Incidents.Where(i => i.RecordNumber == record).Select(i => i.Id).SingleAsync();
    }

    private async Task SaveArrestAsync(Guid id, string number)
    {
        await using var db = CreateDb();
        var arrest = await db.Arrests.AsNoTracking().SingleAsync(a => a.Id == id);
        await Send(Versioned(new SaveArrestPageCommand(id, arrest.NameId!.Value, arrest.ArrestedAt, arrest.ArrestTypeId, number)));
    }

    private Task SaveCitationAsync(Guid id, string number) =>
        Send(Versioned(new SaveCitationPageCommand(id, null, "Speeding", When, null, number)));

    private async Task<string> ArrestNumberAsync(Guid id)
    {
        await using var db = CreateDb();
        return (await db.Arrests.AsNoTracking().SingleAsync(a => a.Id == id)).ArrestNum;
    }

    private async Task<string> CitationNumberAsync(Guid id)
    {
        await using var db = CreateDb();
        return (await db.Citations.AsNoTracking().SingleAsync(c => c.Id == id)).CitationNum;
    }

    private async Task<string> IncidentNumberAsync(Guid id)
    {
        await using var db = CreateDb();
        return (await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == id)).IncidentNum;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
