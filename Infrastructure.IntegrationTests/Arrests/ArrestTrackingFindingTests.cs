using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Arrests.Tracking;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Queries.GetClientSettings;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Restrictions;
using Modules.Records.Application.Search;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Arrests;

/// <summary>
/// Post-MVP item 5, PR 2: which arrests are said to lack the state's tracking number, on the list, its export and the arrest, and
/// by when it is due; and an arrest found in the search box by its booking number, TRN or SID. Dates are fixed.
/// </summary>
public sealed class ArrestTrackingFindingTests : MasterIndexHarness
{
    private const string Trn = "123456789X";
    private static readonly DateTime ArrestedAt = new(2026, 6, 15, 23, 30, 0);

    private int _charges;

    // The client settings name the agency; its name is no part of these tests.
    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IAgencyNameLookup, NoAgencyNames>();

    private sealed class NoAgencyNames : IAgencyNameLookup
    {
        public Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }

    private async Task<Guid> ArrestAsync(string number, OffenseLevel? level, bool? familyViolence = null, (string Level, string? Class)? legacy = null)
    {
        var nameId = await CreateNameAsync("FOUND" + number[^4..], "PAT", new DateTime(1980, 1, 1));
        await using var db = CreateDb();
        var arrest = new Arrest(JurisdictionId, Acting.AgencyId, nameId, ArrestedAt, number, null);
        db.Arrests.Add(arrest);
        if (level is not null || legacy is not null)
        {
            var charge = Charge.FromDpsList(JurisdictionId, Acting.AgencyId, $"9998{_charges++:0000}", $"OFFENSE {number}", "PC", "42.01",
                level ?? OffenseLevel.ClassAMisdemeanor, 1, new DateOnly(2020, 1, 1));
            db.Charges.Add(charge);
            db.ArrestChargeLinks.Add(new ArrestChargeLink(JurisdictionId, arrest.Id, charge.Id, UserA, 1, familyViolence: familyViolence));
            if (legacy is { } old)
            {
                await db.SaveChangesAsync();
                await db.Charges.Where(c => c.Id == charge.Id).ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.OffenseLevel, (OffenseLevel?)null)
                    .SetProperty(c => c.ChargeLevel, old.Level)
                    .SetProperty(c => c.StateClass, old.Class));
                return arrest.Id;
            }
        }
        await db.SaveChangesAsync();
        return arrest.Id;
    }

    private Task SaveNumbersAsync(Guid arrestId, string? trn = Trn, string? sid = null, string? booking = null) =>
        Send(new SaveArrestTrackingCommand(arrestId, null, booking, trn, sid));

    private async Task<bool> LacksAsync(Guid arrestId)
    {
        var arrest = (await Send(new GetArrestByIdQuery(arrestId)))!;
        var listed = (await Send(new GetArrestsPageQuery(TrackingMissing: true))).Items;
        // The arrest, its numbers, the list's tag and its filter never disagree.
        Assert.Equal(arrest.TrackingMissing, (await Send(new GetArrestTrackingQuery(arrestId)))!.MissingDueOn is not null);
        Assert.Equal(arrest.TrackingMissing, listed.Any(a => a.Id == arrestId));
        Assert.All(listed, a => Assert.True(a.TrackingMissing));
        Assert.Equal(arrest.TrackingMissing, (await Send(new GetArrestsPageQuery())).Items.Single(a => a.Id == arrestId).TrackingMissing);
        return arrest.TrackingMissing;
    }

    private async Task SettingAsync(string key, string value)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, key, value));
        await db.SaveChangesAsync();
    }

    [Theory]
    [InlineData(OffenseLevel.CapitalFelony, null, true)]
    [InlineData(OffenseLevel.FelonyUnspecified, false, true)]
    [InlineData(OffenseLevel.ClassAMisdemeanor, null, true)]
    [InlineData(OffenseLevel.ClassBMisdemeanor, null, true)]
    // Its class is not fixed, so nothing says that it is fine-only.
    [InlineData(OffenseLevel.MisdemeanorUnspecified, null, true)]
    [InlineData(OffenseLevel.ClassCMisdemeanor, null, false)]
    [InlineData(OffenseLevel.ClassCMisdemeanor, false, false)]
    [InlineData(OffenseLevel.ClassCMisdemeanor, true, true)]
    [InlineData(null, null, false)]
    public async Task An_arrest_lacks_a_tracking_number_when_the_agency_reports_one_of_its_charges(OffenseLevel? level, bool? familyViolence, bool lacks)
    {
        var arrestId = await ArrestAsync("A26-1101", level, familyViolence);

        Assert.Equal(lacks, await LacksAsync(arrestId));

        // A booking number alone is not it.
        await Send(new SaveArrestTrackingCommand(arrestId, null, "118", null, null));
        Assert.Equal(lacks, await LacksAsync(arrestId));
        var version = (await Send(new GetArrestTrackingQuery(arrestId)))!.Version;
        await Send(new SaveArrestTrackingCommand(arrestId, version, "118", Trn, null));
        Assert.False(await LacksAsync(arrestId));
    }

    [Theory]
    [InlineData("Felony", null, true)]
    [InlineData("Misdemeanor", null, true)]
    [InlineData("Misdemeanor", "Class B", true)]
    [InlineData("Misdemeanor", "Class C", false)]
    public async Task A_charge_from_before_levels_were_recorded_is_read_by_its_old_words(string level, string? stateClass, bool lacks) =>
        Assert.Equal(lacks, await LacksAsync(await ArrestAsync("A26-1102", null, legacy: (level, stateClass))));

    [Fact]
    public async Task It_is_due_the_seventh_day_after_the_arrest_or_sooner_where_the_agency_says_so()
    {
        var arrestId = await ArrestAsync("A26-1103", OffenseLevel.ClassBMisdemeanor);
        Assert.Equal(new DateOnly(2026, 6, 22), (await Send(new GetArrestTrackingQuery(arrestId)))!.MissingDueOn);

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ArrestReportDays, "3"));
        Assert.Equal(new DateOnly(2026, 6, 18), (await Send(new GetArrestTrackingQuery(arrestId)))!.MissingDueOn);
        // Texas law gives seven days, so the agency may not take eight.
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ArrestReportDays, "8")));

        // An archived arrest takes no numbers, so it is not asked for one.
        await using (var db = CreateDb())
        {
            await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, RecordStatus.Archived));
            await db.ArrestReadModels.Where(a => a.Id == arrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, "Archived"));
        }
        Assert.False(await LacksAsync(arrestId));
    }

    [Fact]
    public async Task An_agency_of_another_state_is_told_of_none_until_it_sets_the_days()
    {
        await SettingAsync(ConfigurationKeys.AgencyState, "OK");
        var arrestId = await ArrestAsync("A26-1104", OffenseLevel.FelonyUnspecified);

        Assert.False(await LacksAsync(arrestId));
        Assert.False((await Send(new GetClientSettingsQuery())).ArrestNumberAsked);

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ArrestReportDays, "10"));
        Assert.True(await LacksAsync(arrestId));
        Assert.True((await Send(new GetClientSettingsQuery())).ArrestNumberAsked);
        Assert.Equal(new DateOnly(2026, 6, 25), (await Send(new GetArrestTrackingQuery(arrestId)))!.MissingDueOn);
    }

    [Fact]
    public async Task The_filter_and_its_export_leave_out_another_agencys_arrests_and_those_the_reader_may_not_see()
    {
        var mine = await ArrestAsync("A26-1105", OffenseLevel.ClassBMisdemeanor);
        var sensitive = await ArrestAsync("A26-1106", OffenseLevel.ClassBMisdemeanor);
        await ArrestAsync("A26-1107", OffenseLevel.ClassCMisdemeanor);
        ActAs(UserB, AgencyB);
        await ArrestAsync("A26-1108", OffenseLevel.ClassBMisdemeanor);
        ActAs(UserA, AgencyA);
        ActWith(Permissions.All.ToHashSet());
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, sensitive, RestrictionCategories.Sensitive, "Informant."));

        ActAs(UserB, AgencyA);
        ActWith(Permissions.All.Except([Permissions.RestrictedSensitive, Permissions.RecordRestrict]).ToHashSet());
        Assert.Equal(mine, Assert.Single((await Send(new GetArrestsPageQuery(TrackingMissing: true))).Items).Id);
        var csv = System.Text.Encoding.UTF8.GetString((await Send(new ExportArrestListCommand(new GetArrestsPageQuery(TrackingMissing: true)))).Content);
        Assert.Contains("A26-1105", csv);
        foreach (var other in (string[])["A26-1106", "A26-1107", "A26-1108"])
            Assert.DoesNotContain(other, csv);
    }

    // ---- The search box ----

    private async Task<IReadOnlyList<SearchResultItemDto>> SearchAsync(string term) =>
        (await Send(new SearchAllQuery(term, SearchKinds.Arrest))).Groups.SingleOrDefault()?.Items ?? [];

    [Theory]
    [InlineData("26-00118", "Booking number")]
    [InlineData("26 00118", "Booking number")]
    [InlineData("2600118", "Booking number")]
    [InlineData("123456789X", "Tracking number (TRN)")]
    [InlineData("123-456-789x", "Tracking number (TRN)")]
    [InlineData("05123456", "State ID number (SID)")]
    [InlineData("5123456", "State ID number (SID)")]
    [InlineData("TX 0512 3456", "State ID number (SID)")]
    public async Task An_arrest_is_found_by_its_whole_booking_number_TRN_or_SID_however_it_is_spaced(string term, string matchedOn)
    {
        var arrestId = await ArrestAsync("A-ONE1", OffenseLevel.ClassBMisdemeanor);
        await SaveNumbersAsync(arrestId, sid: "5123456", booking: "26-00118");
        await SaveNumbersAsync(await ArrestAsync("A-TWO2", OffenseLevel.ClassBMisdemeanor), trn: null, sid: "5123457", booking: "26-00119");

        var found = Assert.Single(await SearchAsync(term));

        Assert.Equal((arrestId, "A-ONE1", matchedOn), (found.RecordId, found.Title, found.MatchedOn));
    }

    [Theory]
    [InlineData("26-0011")]
    [InlineData("12345678")]
    [InlineData("512345")]
    [InlineData("A001")]
    public async Task Part_of_a_number_finds_nothing(string term)
    {
        await SaveNumbersAsync(await ArrestAsync("B-ONE1", OffenseLevel.ClassBMisdemeanor), sid: "5123456", booking: "26-00118");

        Assert.Empty(await SearchAsync(term));
    }

    [Fact]
    public async Task An_arrest_the_reader_may_not_see_is_not_found_by_its_numbers()
    {
        var arrestId = await ArrestAsync("C-ONE1", OffenseLevel.ClassBMisdemeanor);
        await SaveNumbersAsync(arrestId, sid: "5123456", booking: "26-00118");
        string[] terms = ["26-00118", Trn, "05123456"];

        ActAs(UserB, AgencyB);
        foreach (var term in terms)
            Assert.Empty(await SearchAsync(term));

        ActAs(UserA, AgencyA);
        ActWith(Permissions.All.ToHashSet());
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, arrestId, RestrictionCategories.Sensitive, "Informant."));
        ActAs(UserB, AgencyA);
        ActWith(Permissions.All.Except([Permissions.RestrictedSensitive, Permissions.RecordRestrict]).ToHashSet());
        foreach (var term in terms)
            Assert.Empty(await SearchAsync(term));
        ActWith(Permissions.All.ToHashSet());
        foreach (var term in terms)
            Assert.Single(await SearchAsync(term));
    }

    [Fact]
    public async Task The_audit_log_keeps_a_SID_that_found_an_arrest_only_as_a_token_and_a_booking_number_as_typed()
    {
        await SaveNumbersAsync(await ArrestAsync("D-ONE1", OffenseLevel.ClassBMisdemeanor), sid: "5123456", booking: "26-00118");

        await SearchAsync("TX 05123456");
        await SearchAsync("26-00118");
        // A page past the last shows no row, and its term is the same number.
        await Send(new SearchAllQuery("TX 05123456", SearchKinds.Arrest, PageNumber: 2));

        await using var db = CreateDb();
        var criteria = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.RequestName == nameof(SearchAllQuery)).OrderBy(r => r.OccurredOnUtc).Select(r => r.Payload).ToListAsync();
        Assert.Equal(3, criteria.Count);
        Assert.DoesNotContain("5123456", criteria[0]);
        Assert.Contains(nameof(SearchAllQuery.StateIdToken), criteria[0]);
        Assert.Contains("26-00118", criteria[1]);
        Assert.DoesNotContain("5123456", criteria[2]);
    }
}
