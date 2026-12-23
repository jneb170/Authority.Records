using System.Text;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Queries.GetClientSettings;
using Modules.Records.Application.Picklists.Queries.GetPicklistItems;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Arrests;

/// <summary>
/// Post-MVP item 5, PR 3: what became of an arrested person, saved and read back; the clocks that run from the arrest; and the list's
/// two filters, which never disagree with them. The clock is the test's, and dates are fixed.
/// </summary>
public sealed class ArrestCustodyFlowTests : MasterIndexHarness
{
    private static readonly TimeZoneInfo Central = AgencyTimeZone.FromConfigValue("America/Chicago");
    // 11:30 PM on 14 June 2026, US Central.
    private static readonly DateTime ArrestedAt = new(2026, 6, 15, 4, 30, 0, DateTimeKind.Utc);
    private static readonly SaveArrestCustodyCommand Jailed = new(Guid.Empty, null, ArrestCustodyAnswers.Jail);

    private readonly SetClock _clock = new() { Now = ArrestedAt.AddHours(1) };
    private int _arrests;

    private sealed class SetClock : TimeProvider
    {
        public DateTime Now { get; set; }
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    private sealed class NoAgencyNames : IAgencyNameLookup
    {
        public Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<TimeProvider>(_ => _clock);
        services.AddSingleton<IAgencyNameLookup, NoAgencyNames>();
    }

    /// <param name="noInstant">As a row the #134 backfill has not reached: its instant is not worked out yet.</param>
    private async Task<Guid> ArrestAsync(
        OffenseLevel? level = null, string? type = null, bool noInstant = false, bool timeUnknown = false, DateTime? arrestedAtUtc = null, DateTime? born = null)
    {
        var number = $"A26-{++_arrests:0000}";
        var nameId = await CreateNameAsync($"HELD{_arrests}", "PAT", born ?? new DateTime(1980, 1, 1));
        var typeId = type is null ? (Guid?)null : await RoleAsync(PicklistTypes.ArrestType, type);
        var at = AgencyLocalTime.FromUtc(arrestedAtUtc ?? ArrestedAt, Central);
        if (timeUnknown)
            at = AgencyLocalTime.FromLocal(at.Local.Date, Central);
        await using var db = CreateDb();
        var arrest = new Arrest(JurisdictionId, Acting.AgencyId, nameId, at, timeUnknown, number, null, arrestTypeId: typeId);
        db.Arrests.Add(arrest);
        if (level is { } offense)
        {
            var charge = Charge.FromDpsList(JurisdictionId, Acting.AgencyId, $"9997{_arrests:0000}", $"OFFENSE {number}", "PC", "42.01", offense, 1, new DateOnly(2020, 1, 1));
            db.Charges.Add(charge);
            db.ArrestChargeLinks.Add(new ArrestChargeLink(JurisdictionId, arrest.Id, charge.Id, UserA, 1));
        }
        await db.SaveChangesAsync();
        if (noInstant)
            await db.Arrests.Where(a => a.Id == arrest.Id).ExecuteUpdateAsync(s => s
                .SetProperty(a => a.ArrestedAtUtc, (DateTime?)null).SetProperty(a => a.TimeZoneId, (string?)null));
        return arrest.Id;
    }

    private static CustodyTime At(DateTime utc) => new(AgencyLocalTime.FromUtc(utc, Central).Local);

    private async Task<ArrestCustodyDto> SaveAsync(Guid arrestId, SaveArrestCustodyCommand what)
    {
        await Send(what with { ArrestId = arrestId, ExpectedVersion = (await ReadAsync(arrestId)).Version });
        return await ReadAsync(arrestId);
    }

    private async Task<ArrestCustodyDto> ReadAsync(Guid arrestId) => (await Send(new GetArrestCustodyQuery(arrestId)))!;

    private async Task<string?> StateAsync(Guid arrestId, string kind) => (await ReadAsync(arrestId)).Clocks.SingleOrDefault(c => c.Kind == kind)?.State;

    private async Task<HashSet<Guid>> DueAsync() => (await Send(new GetArrestsPageQuery(MagistrateDue: true, PageSize: 100))).Items.Select(a => a.Id).ToHashSet();

    private async Task<HashSet<Guid>> PastAsync() => (await Send(new GetArrestsPageQuery(PastCustodyLimit: true, PageSize: 100))).Items.Select(a => a.Id).ToHashSet();

    private Task SettingAsync(string key, string value) => Send(new SetAgencyConfigurationCommand(key, value));

    private async Task<(bool Any, bool Magistrate)> LimitsSetAsync()
    {
        var client = await Send(new GetClientSettingsQuery());
        return (client.ArrestLimitsSet, client.ArrestMagistrateLimitSet);
    }

    private async Task StateIsAsync(string state)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.AgencyState, state));
        await db.SaveChangesAsync();
    }

    // ---- The record ----

    [Fact]
    public async Task A_custody_record_is_saved_and_read_back_in_the_arrests_zone_with_no_lock_and_after_approval()
    {
        var arrestId = await ArrestAsync();
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Status, RecordStatus.Closed).SetProperty(a => a.IsFinalized, true));
        _clock.Now = ArrestedAt.AddHours(20);
        Guid country = await RoleAsync(PicklistTypes.Country, "MX"), method = await RoleAsync(PicklistTypes.CustodyReleaseMethod, "SuretyBond");
        var jail = new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.BookingFacility, "County", "Example County Jail", 0, isSystemDefault: false);
        await using (var db = CreateDb())
        {
            db.PicklistItems.Add(jail);
            await db.SaveChangesAsync();
        }

        var empty = await ReadAsync(arrestId);
        Assert.Equal((null, null, "America/Chicago"), (empty.Answer, empty.Version, empty.TimeZoneId));
        Assert.Equal(ArrestCustodyAnswers.All.Select(a => a.Code), empty.Answers.Select(a => a.Code));
        Assert.StartsWith("https://travel.state.gov/", empty.ConsularNotice.Url);

        var saved = await SaveAsync(arrestId, Jailed with
        {
            FacilityId = jail.Id,
            BookedAt = At(ArrestedAt.AddMinutes(50)),
            MagistrateAt = At(ArrestedAt.AddHours(9)),
            MagistrateName = "Hon. R. Ortiz",
            ProbableCauseAt = At(ArrestedAt.AddHours(9)),
            ReleasedAt = At(ArrestedAt.AddHours(12)),
            ReleaseMethodId = method,
            AffidavitWritten = true,
            ForeignNational = true,
            CountryId = country,
            ConsularRightsAt = At(ArrestedAt.AddHours(1)),
            ConsulateToldAt = At(ArrestedAt.AddHours(10)),
            EntryTimeZoneId = empty.TimeZoneId,
        });

        Assert.Equal((ArrestCustodyAnswers.Jail, jail.Id, method, country, true, true),
            (saved.Answer, saved.FacilityId, saved.ReleaseMethodId, saved.CountryId, saved.AffidavitWritten, saved.ForeignNational));
        Assert.Equal((new DateTime(2026, 6, 15, 0, 20, 0), "CDT", ArrestedAt.AddMinutes(50)), (saved.BookedAt!.At, saved.BookedAt.Zone, saved.BookedAt.AtUtc));
        Assert.Equal(["met", "met"], saved.Clocks.Select(c => c.State));
        Assert.NotNull(saved.Version);

        // Saved again as it was read, it is the same record.
        Assert.Equal(saved.Version, (await SaveAsync(arrestId, Jailed with
        {
            FacilityId = jail.Id, BookedAt = new(saved.BookedAt.At), MagistrateAt = new(saved.MagistrateAt!.At), MagistrateName = saved.MagistrateName,
            ProbableCauseAt = new(saved.ProbableCauseAt!.At), ReleasedAt = new(saved.ReleasedAt!.At), ReleaseMethodId = method, AffidavitWritten = true,
            ForeignNational = true, CountryId = country, ConsularRightsAt = new(saved.ConsularRightsAt!.At), ConsulateToldAt = new(saved.ConsulateToldAt!.At),
        })).Version);
        // A save from the record as it was before is not written over this one.
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(Jailed with { ArrestId = arrestId }));
        // No answer clears it all.
        Assert.Null((await SaveAsync(arrestId, new SaveArrestCustodyCommand(arrestId, null, null))).CountryId);
        Assert.False((await Send(new GetArrestByIdQuery(arrestId)))!.IsLocked);
    }

    [Fact]
    public async Task What_a_save_may_not_say_is_refused_and_an_archived_arrest_takes_none()
    {
        var arrestId = await ArrestAsync();
        var elsewhere = Guid.NewGuid();
        async Task<string?> RefusedAsync(SaveArrestCustodyCommand what) =>
            (await Assert.ThrowsAsync<DomainException>(() => Send(what with { ArrestId = arrestId }))).Code;

        // Another list's item, and one of no list.
        Assert.Equal("arrest.custody.facility", await RefusedAsync(Jailed with { FacilityId = await RoleAsync(PicklistTypes.Country, "MX") }));
        Assert.Equal("arrest.custody.release-method", await RefusedAsync(Jailed with { ReleaseMethodId = elsewhere, ReleasedAt = At(ArrestedAt.AddMinutes(30)) }));
        Assert.Equal("arrest.custody.country", await RefusedAsync(Jailed with { ForeignNational = true, CountryId = elsewhere }));
        Assert.Equal("arrest.custody.facility", await RefusedAsync(new(arrestId, null, ArrestCustodyAnswers.CitedAndReleased, FacilityId: await JailOfAsync(AgencyA))));
        Assert.Equal("arrest.custody.facility", await RefusedAsync(Jailed with { FacilityId = await JailOfAsync(AgencyB) }));
        Assert.Equal("arrest.custody.booked-at", await RefusedAsync(Jailed with { BookedAt = At(ArrestedAt.AddHours(-1)) }));
        Assert.Equal("arrest.custody.booked-at", await RefusedAsync(Jailed with { BookedAt = At(ArrestedAt.AddHours(2)) }));
        await using (var db = CreateDb())
            Assert.False(await db.ArrestCustodies.IgnoreQueryFilters().AnyAsync());

        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, RecordStatus.Archived));
        Assert.Equal(SaveArrestCustodyHandler.ArchivedCode, await RefusedAsync(Jailed));

        ActAs(UserB, AgencyB);
        Assert.Null(await Send(new GetArrestCustodyQuery(arrestId)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(Jailed with { ArrestId = arrestId }));
    }

    private async Task<Guid> JailOfAsync(Guid agencyId)
    {
        var jail = new PicklistItem(JurisdictionId, agencyId, PicklistTypes.BookingFacility, $"Jail{Guid.NewGuid():N}", "Jail", 0, isSystemDefault: false);
        await using var db = CreateDb();
        db.PicklistItems.Add(jail);
        await db.SaveChangesAsync();
        return jail.Id;
    }

    [Fact]
    public async Task The_audit_log_tells_where_the_person_went_before_and_now_and_never_their_country()
    {
        var arrestId = await ArrestAsync();
        var country = await RoleAsync(PicklistTypes.Country, "MX");
        await SaveAsync(arrestId, new(arrestId, null, ArrestCustodyAnswers.Hospital, PlaceName: "Medical City"));
        await SaveAsync(arrestId, Jailed with { ForeignNational = true, CountryId = country });
        await SaveAsync(arrestId, Jailed with { ForeignNational = true, CountryId = country, AffidavitWritten = true });

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(r => r.AggregateId == arrestId || r.RestrictedRecordId == arrestId)
            .OrderBy(r => r.OccurredOnUtc).ToListAsync();
        Assert.Equal(
            [
                "Where the arrested person went: \"Held at a hospital\" (before: not recorded). Custody record changed: Hospital or agency.",
                "Where the arrested person went: \"Taken to jail\" (before: \"Held at a hospital\"). Custody record changed: Hospital or agency, Nationality and consulate.",
                "Custody record changed: Probable cause affidavit.",
            ],
            rows.Where(r => r.ActionType == "CustodyUpdated").Select(r => r.Message));
        Assert.All(rows, r => Assert.DoesNotContain(country.ToString(), $"{r.Message} {r.Payload}", StringComparison.OrdinalIgnoreCase));
        var outbox = await db.OutboxMessages.IgnoreQueryFilters().AsNoTracking().Select(m => m.Content).Where(m => m.Contains("CustodyId")).ToListAsync();
        Assert.Equal(3, outbox.Count);
        Assert.All(outbox, m => Assert.DoesNotContain(country.ToString(), m, StringComparison.OrdinalIgnoreCase));
    }

    // ---- The clocks and the filters ----

    /// <summary>
    /// Every kind of arrest the rules tell apart, read at each limit and a minute after it: the list's filters give exactly the arrests
    /// whose own page says the magistrate is due or a limit is past.
    /// </summary>
    [Fact]
    public async Task The_filters_find_exactly_the_arrests_whose_clocks_say_so()
    {
        SaveArrestCustodyCommand hospital = new(Guid.Empty, null, ArrestCustodyAnswers.Hospital);
        var arrests = new List<Guid>();
        async Task AddAsync(Guid arrestId, SaveArrestCustodyCommand? record)
        {
            arrests.Add(arrestId);
            if (record is not null)
                await SaveAsync(arrestId, record);
        }

        _clock.Now = ArrestedAt.AddHours(17);
        foreach (var noInstant in new[] { false, true })
            foreach (var level in new OffenseLevel?[] { null, OffenseLevel.ClassBMisdemeanor, OffenseLevel.StateJailFelony })
                foreach (var type in new[] { null, "OnView", "Warrant", "Summons" })
                {
                    await AddAsync(await ArrestAsync(level, type, noInstant), null);
                    await AddAsync(await ArrestAsync(level, type, noInstant), Jailed);
                }
        foreach (var level in new OffenseLevel?[] { null, OffenseLevel.FelonyUnspecified })
        {
            await AddAsync(await ArrestAsync(level), hospital);
            await AddAsync(await ArrestAsync(level), hospital with { MedicalReleaseAt = At(ArrestedAt.AddHours(10)) });
            await AddAsync(await ArrestAsync(level), Jailed with { MedicalReleaseAt = At(ArrestedAt.AddHours(16)) });
            // A magistrate saw them, with no finding: before the hospital let them go, at that minute, after it, and with no word of that.
            foreach (var answer in new[] { hospital, Jailed })
                foreach (var seen in new[] { 9, 10, 12 })
                    await AddAsync(await ArrestAsync(level), answer with { MedicalReleaseAt = At(ArrestedAt.AddHours(10)), MagistrateAt = At(ArrestedAt.AddHours(seen)) });
            await AddAsync(await ArrestAsync(level), hospital with { MagistrateAt = At(ArrestedAt.AddHours(5)) });
            await AddAsync(await ArrestAsync(level), Jailed with { ProbableCauseAt = At(ArrestedAt.AddDays(-20)) });
            await AddAsync(await ArrestAsync(level), Jailed with { ProbableCauseAt = At(ArrestedAt.AddHours(3)) });
            await AddAsync(await ArrestAsync(level), Jailed with { MagistrateAt = At(ArrestedAt.AddHours(3)) });
            await AddAsync(await ArrestAsync(level), Jailed with { MagistrateAt = At(ArrestedAt.AddHours(3)), ProbableCauseAt = At(ArrestedAt.AddHours(3)) });
            await AddAsync(await ArrestAsync(level, "Warrant"), Jailed with { MagistrateAt = At(ArrestedAt.AddHours(3)) });
            await AddAsync(await ArrestAsync(level), Jailed with { ReleasedAt = At(ArrestedAt.AddHours(3)) });
            await AddAsync(await ArrestAsync(level, timeUnknown: true), Jailed);
        }
        await AddAsync(await ArrestAsync(), new(Guid.Empty, null, ArrestCustodyAnswers.CitedAndReleased));
        await AddAsync(await ArrestAsync(), new(Guid.Empty, null, ArrestCustodyAnswers.OtherAgency));

        foreach (var hours in new[] { 17.9, 18, 24, 24.02, 48, 48.02, 66, 167.9, 168.1 })
        {
            _clock.Now = ArrestedAt.AddHours(hours);
            HashSet<Guid> due = await DueAsync(), past = await PastAsync();
            for (var i = 0; i < arrests.Count; i++)
            {
                var clocks = (await ReadAsync(arrests[i])).Clocks;
                Assert.True(clocks.Any(c => c is { Kind: "magistrate", State: "due" or "past" }) == due.Contains(arrests[i]), $"due, arrest {i + 1} at {hours}");
                Assert.True(clocks.Any(c => c.State == "past") == past.Contains(arrests[i]), $"past, arrest {i + 1} at {hours}");
            }
            // The first of them in jail, with no charge and no type: a misdemeanor's 24 hours.
            Assert.Equal(hours > 24, past.Contains(arrests[1]));
        }
    }

    [Fact]
    public async Task The_magistrate_filter_follows_an_arrest_through_its_limit_and_lets_it_go_when_a_magistrate_saw_the_person()
    {
        var arrestId = await ArrestAsync(type: "Warrant");
        await SaveAsync(arrestId, Jailed);

        _clock.Now = ArrestedAt.AddHours(24).AddSeconds(-1);
        Assert.Empty(await DueAsync());
        _clock.Now = ArrestedAt.AddHours(24);
        Assert.Equal([arrestId], await DueAsync());
        _clock.Now = ArrestedAt.AddHours(48);
        Assert.Empty(await PastAsync());
        _clock.Now = ArrestedAt.AddHours(48).AddSeconds(1);
        Assert.Equal([arrestId], await PastAsync());
        Assert.Equal([arrestId], await DueAsync());

        await SaveAsync(arrestId, Jailed with { MagistrateAt = At(ArrestedAt.AddHours(30)) });
        Assert.Empty(await DueAsync());
        Assert.Empty(await PastAsync());
        Assert.Equal("met", await StateAsync(arrestId, "magistrate"));
    }

    [Fact]
    public async Task A_person_a_magistrate_saw_without_finding_probable_cause_is_still_found_past_the_release_limit()
    {
        var arrestId = await ArrestAsync(OffenseLevel.ClassBMisdemeanor, "OnView");
        _clock.Now = ArrestedAt.AddHours(30);
        await SaveAsync(arrestId, Jailed with { MagistrateAt = At(ArrestedAt.AddHours(10)) });
        Assert.Equal(("met", "past"), (await StateAsync(arrestId, "magistrate"), await StateAsync(arrestId, "release")));
        Assert.Equal([arrestId], await PastAsync());
        Assert.Empty(await DueAsync());

        await SaveAsync(arrestId, Jailed with { MagistrateAt = At(ArrestedAt.AddHours(10)), ProbableCauseAt = At(ArrestedAt.AddHours(10)) });
        Assert.Equal("met", await StateAsync(arrestId, "release"));
        Assert.Empty(await PastAsync());
    }

    [Fact]
    public async Task In_Texas_the_clocks_cite_the_law_and_the_agency_may_be_stricter_but_not_looser()
    {
        var arrestId = await ArrestAsync(OffenseLevel.ClassAMisdemeanor);
        await SaveAsync(arrestId, Jailed);

        var clocks = (await ReadAsync(arrestId)).Clocks;
        Assert.Equal([("magistrate", (int?)48), ("release", 24)], clocks.Select(c => (c.Kind, c.LimitHours)));
        Assert.Contains("14.06(a)", clocks[0].Law);
        Assert.Contains("17.033", clocks[1].Law);
        Assert.Equal((new DateTime(2026, 6, 16, 23, 30, 0), "CDT"), (clocks[0].DueAt!.At, clocks[0].DueAt!.Zone));
        Assert.Equal((true, true), await LimitsSetAsync());

        await SettingAsync(ConfigurationKeys.ArrestMagistrateHours, "36");
        var stricter = (await ReadAsync(arrestId)).Clocks[0];
        Assert.Equal((36, true), (stricter.LimitHours, stricter.Law!.EndsWith("48 hours", StringComparison.Ordinal)));
        foreach (var (key, looser) in new[]
            {
                (ConfigurationKeys.ArrestMagistrateHours, "49"), (ConfigurationKeys.ArrestMisdemeanorReleaseHours, "25"), (ConfigurationKeys.ArrestFelonyReleaseHours, "49"),
            })
            await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => SettingAsync(key, looser));
    }

    [Fact]
    public async Task An_agency_of_another_state_sees_the_hours_gone_with_no_limit_and_no_law_until_it_sets_one()
    {
        await StateIsAsync("OK");
        var arrestId = await ArrestAsync(OffenseLevel.ClassAMisdemeanor);
        var hospital = await ArrestAsync(OffenseLevel.ClassAMisdemeanor);
        await SaveAsync(arrestId, Jailed);
        await SaveAsync(hospital, new(hospital, null, ArrestCustodyAnswers.Hospital));
        var early = await ArrestAsync(OffenseLevel.ClassAMisdemeanor);
        var earlyFinding = await SaveAsync(early, Jailed with { ProbableCauseAt = At(ArrestedAt.AddDays(-20)) });
        Assert.StartsWith("Probable cause is recorded as found before the arrest", earlyFinding.Warning);
        Assert.DoesNotContain("limit", earlyFinding.Warning);

        _clock.Now = ArrestedAt.AddHours(200);
        var clock = Assert.Single((await ReadAsync(arrestId)).Clocks);
        Assert.Equal(("magistrate", "running", null, null, null, ArrestedAt), (clock.Kind, clock.State, clock.LimitHours, clock.DueAt, clock.Law, clock.StartedAt!.AtUtc));
        Assert.Empty(await DueAsync());
        Assert.Empty(await PastAsync());
        Assert.Equal((false, false), await LimitsSetAsync());

        // Its own limit, which here may be longer than Texas's, cites no law and counts a hospital stay as any other time.
        await SettingAsync(ConfigurationKeys.ArrestMisdemeanorReleaseHours, "72");
        Assert.Equal(new HashSet<Guid> { arrestId, hospital }, await PastAsync());
        Assert.Empty(await DueAsync());
        var release = (await ReadAsync(hospital)).Clocks.Single(c => c.Kind == "release");
        Assert.Equal(("past", 72, null), (release.State, release.LimitHours, release.Law));
        Assert.Contains("no release limit runs", (await ReadAsync(early)).Warning);
        // A release limit alone leaves nothing for the "Magistrate due" filter to find, so it is not offered.
        Assert.Equal((true, false), await LimitsSetAsync());
    }

    [Fact]
    public async Task The_agencys_warning_hours_and_warrant_types_are_followed_on_the_page_and_in_the_list()
    {
        Guid onView = await ArrestAsync(OffenseLevel.ClassAMisdemeanor, "OnView"), turnedIn = await ArrestAsync(OffenseLevel.ClassAMisdemeanor, "TurnedSelfIn"),
            warrant = await ArrestAsync(OffenseLevel.ClassAMisdemeanor, "Warrant");
        foreach (var arrestId in new[] { onView, turnedIn, warrant })
            await SaveAsync(arrestId, Jailed);
        await SettingAsync(ConfigurationKeys.ArrestMagistrateWarningHours, "40");
        await SettingAsync(ConfigurationKeys.ArrestReleaseWarningHours, "14");
        await SettingAsync(ConfigurationKeys.ArrestWarrantTypes, "TurnedSelfIn");

        _clock.Now = ArrestedAt.AddHours(9);
        Assert.Equal(new HashSet<Guid> { onView, turnedIn, warrant }, await DueAsync());
        Assert.Equal(("due", "running"), (await StateAsync(onView, "magistrate"), await StateAsync(onView, "release")));
        _clock.Now = ArrestedAt.AddHours(10);
        Assert.Equal("due", await StateAsync(onView, "release"));
        _clock.Now = ArrestedAt.AddHours(25);
        Assert.Equal(new HashSet<Guid> { onView, warrant }, await PastAsync());
        Assert.Equal((null, "past"), (await StateAsync(turnedIn, "release"), await StateAsync(warrant, "release")));

        // An arrest on view is one without a warrant: the law's limit is not switched off by naming it.
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => SettingAsync(ConfigurationKeys.ArrestWarrantTypes, "OnView; Warrant"));
    }

    [Fact]
    public async Task A_person_held_on_another_agencys_warrant_is_counted_though_that_agency_reports_the_arrest()
    {
        var arrestId = await ArrestAsync(type: "WarrantOtherAgency");
        var theirs = await ArrestAsync(type: "OtherAgency");
        await SettingAsync(ConfigurationKeys.NibrsArrestTypeMap, "OnView=O; Warrant=T; WarrantOtherAgency=X; Summons=S; OtherAgency=X");

        _clock.Now = ArrestedAt.AddHours(50);
        Assert.Equal([arrestId], await PastAsync());
        Assert.Equal("past", await StateAsync(arrestId, "magistrate"));
        Assert.Empty((await ReadAsync(theirs)).Clocks);
    }

    /// <summary>A charge from before the levels has only its old words.</summary>
    [Fact]
    public async Task A_felony_known_only_by_the_charges_old_words_is_held_to_the_felonys_limit()
    {
        var felony = await ArrestAsync(OffenseLevel.FelonyUnspecified);
        var misdemeanor = await ArrestAsync(OffenseLevel.MisdemeanorUnspecified);
        await using (var db = CreateDb())
            await db.Charges.ExecuteUpdateAsync(s => s.SetProperty(c => c.OffenseLevel, (OffenseLevel?)null));
        foreach (var arrestId in new[] { felony, misdemeanor })
            await SaveAsync(arrestId, Jailed);

        _clock.Now = ArrestedAt.AddHours(30);
        Assert.Equal([misdemeanor], await PastAsync());
        Assert.Equal([48, 24], new[] { await ReadAsync(felony), await ReadAsync(misdemeanor) }.Select(r => r.Clocks.Single(c => c.Kind == "release").LimitHours!.Value));
    }

    [Fact]
    public async Task An_agency_that_has_arrest_types_keeps_them_as_they_are()
    {
        await using (var db = CreateDb())
        {
            db.PicklistItems.Add(new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.ArrestType, "Custodial", "Custodial arrest", 0, isSystemDefault: true));
            await db.SaveChangesAsync();
        }
        foreach (var activeOnly in new[] { true, false })
            Assert.Equal([("Custodial", true)], (await Send(new GetPicklistItemsQuery(PicklistTypes.ArrestType, activeOnly))).Select(i => (i.Value, i.IsActive)));
    }

    [Fact]
    public async Task An_arrest_whose_time_is_not_known_counts_from_the_start_of_its_day_and_says_so()
    {
        var arrestId = await ArrestAsync(timeUnknown: true);
        await SaveAsync(arrestId, Jailed);

        var clock = (await ReadAsync(arrestId)).Clocks[0];
        Assert.Equal((true, new DateTime(2026, 6, 14)), (clock.FromDayStart, clock.StartedAt!.At));
        // A release limit that counts from a hospital's release counts from a known time.
        var released = (await SaveAsync(arrestId, Jailed with { MedicalReleaseAt = At(ArrestedAt.AddMinutes(20)) })).Clocks;
        Assert.Equal([("magistrate", true), ("release", false)], released.Select(c => (c.Kind, c.FromDayStart)));
        // Booked at a time that day, which is after its start.
        Assert.NotNull((await SaveAsync(arrestId, Jailed with { BookedAt = new CustodyTime(new DateTime(2026, 6, 14, 1, 0, 0)) })).BookedAt);
    }

    [Fact]
    public async Task A_juveniles_arrest_an_archived_one_and_an_old_unanswered_one_are_not_counted()
    {
        var held = await ArrestAsync();
        var juvenile = await ArrestAsync(born: new DateTime(2012, 1, 1));
        var archived = await ArrestAsync();
        var old = await ArrestAsync(arrestedAtUtc: ArrestedAt.AddDays(-30));
        var oldAnswered = await ArrestAsync(arrestedAtUtc: ArrestedAt.AddDays(-30));
        foreach (var answered in new[] { held, juvenile, archived, oldAnswered })
            await SaveAsync(answered, Jailed);
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == archived).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, RecordStatus.Archived));
        ActWith(Permissions.All.ToHashSet());

        _clock.Now = ArrestedAt.AddHours(60);
        Assert.Equal(new HashSet<Guid> { held, oldAnswered }, await PastAsync());
        Assert.Equal(new HashSet<Guid> { held, oldAnswered }, await DueAsync());
        foreach (var other in new[] { juvenile, archived, old })
            Assert.Empty((await ReadAsync(other)).Clocks);
    }

    [Fact]
    public async Task The_filters_and_their_export_leave_out_another_agencys_arrests_and_those_the_reader_may_not_see()
    {
        var mine = await ArrestAsync();
        var sensitive = await ArrestAsync();
        ActAs(UserB, AgencyB);
        await ArrestAsync();
        ActAs(UserA, AgencyA);
        ActWith(Permissions.All.ToHashSet());
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, sensitive, RestrictionCategories.Sensitive, "Informant."));
        _clock.Now = ArrestedAt.AddHours(60);
        Assert.Equal(new HashSet<Guid> { mine, sensitive }, await PastAsync());

        ActAs(UserB, AgencyA);
        ActWith(Permissions.All.Except([Permissions.RestrictedSensitive, Permissions.RecordRestrict]).ToHashSet());
        Assert.Equal([mine], await PastAsync());
        Assert.Equal([mine], await DueAsync());
        Assert.Null(await Send(new GetArrestCustodyQuery(sensitive)));
        foreach (var filter in new GetArrestsPageQuery[] { new(MagistrateDue: true), new(PastCustodyLimit: true) })
        {
            var csv = Encoding.UTF8.GetString((await Send(new ExportArrestListCommand(filter))).Content);
            Assert.Contains("A26-0001", csv);
            Assert.DoesNotContain("A26-0002", csv);
            Assert.DoesNotContain("A26-0003", csv);
        }
    }

    [Theory]
    [InlineData("Summons", ArrestCustodyAnswers.Jail, true)]
    [InlineData("Summons", ArrestCustodyAnswers.CitedAndReleased, false)]
    [InlineData("OnView", ArrestCustodyAnswers.CitedAndReleased, true)]
    [InlineData("Warrant", ArrestCustodyAnswers.Hospital, false)]
    [InlineData("OtherAgency", ArrestCustodyAnswers.CitedAndReleased, false)]
    [InlineData(null, ArrestCustodyAnswers.CitedAndReleased, false)]
    public async Task An_answer_that_disagrees_with_the_arrests_type_is_warned_about_and_saved(string? type, string answer, bool warned)
    {
        var arrestId = await ArrestAsync(type: type);
        var saved = await SaveAsync(arrestId, new(arrestId, null, answer));
        Assert.Equal((answer, warned), (saved.Answer, saved.Warning is not null));
    }

    [Theory]
    [InlineData("TurnedSelfIn", true)]
    [InlineData("Warrant", false)]
    [InlineData(null, true)]
    public async Task Probable_cause_found_before_the_arrest_ends_the_release_limit_and_is_warned_about_where_the_type_says_no_warrant(string? type, bool warned)
    {
        var arrestId = await ArrestAsync(OffenseLevel.ClassAMisdemeanor, type);
        _clock.Now = ArrestedAt.AddHours(30);
        await SaveAsync(arrestId, Jailed with { MagistrateAt = At(ArrestedAt.AddHours(10)) });
        Assert.Equal(type != "Warrant", (await PastAsync()).Contains(arrestId));

        var saved = await SaveAsync(arrestId, Jailed with { MagistrateAt = At(ArrestedAt.AddHours(10)), ProbableCauseAt = At(ArrestedAt.AddDays(-20)) });

        Assert.Equal(warned, saved.Warning?.StartsWith("Probable cause is recorded as found before the arrest", StringComparison.Ordinal) ?? false);
        Assert.Equal(type == "Warrant" ? null : "met", await StateAsync(arrestId, "release"));
        Assert.Empty(await PastAsync());
    }

    [Fact]
    public async Task The_answer_says_whether_the_defendant_is_in_custody_at_a_filing()
    {
        var arrestId = await ArrestAsync();
        Assert.Null((await ReadAsync(arrestId)).AtFiling);
        Assert.Equal(CaseFilings.InCustody, (await SaveAsync(arrestId, Jailed)).AtFiling);
        Assert.Null((await SaveAsync(arrestId, Jailed with { ReleasedAt = At(ArrestedAt.AddMinutes(30)) })).AtFiling);
    }

    // ---- The print ----

    [Fact]
    public async Task The_arrest_report_prints_what_is_recorded_and_no_line_for_what_is_not()
    {
        var arrestId = await ArrestAsync();
        async Task<Dictionary<string, string?>> PrintedAsync() => (await Send(new PrintArrestReportCommand(arrestId))).Sections[0].Blocks
            .OfType<ReportFields>().SelectMany(f => f.Fields).ToDictionary(f => f.Label, f => f.Value);
        Assert.DoesNotContain("Where the person went", await PrintedAsync());

        await SaveAsync(arrestId, Jailed with
        {
            BookedAt = At(ArrestedAt.AddMinutes(50)), ForeignNational = true, CountryId = await RoleAsync(PicklistTypes.Country, "MX"),
            ConsularRightsAt = At(ArrestedAt.AddMinutes(55)),
        });

        var printed = await PrintedAsync();
        Assert.Equal(("Taken to jail", "06/15/2026 00:20 CDT", "Mexico", "Yes"),
            (printed["Where the person went"], printed["Booked at"], printed["Country"], printed["Foreign national"]));
        foreach (var unsaid in new[] { "Jail", "Seen by a magistrate", "Released at", "Consulate told" })
            Assert.DoesNotContain(unsaid, printed);
    }
}
