using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Citations;
using Modules.Records.Application.Citations.Queries.GetCitationPrintNotices;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Configurations.Commands.GenerateArrestNum;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Incidents;
using Modules.Records.Application.Involvements;
using Modules.Records.Application.Locations.Queries.GetLocationMapSettings;
using Modules.Records.Application.Organization;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Vehicles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Configurations;

/// <summary>
/// The one reader of an agency's settings (<see cref="AgencySettings"/>, roadmap 3.11, D10) against the real
/// <c>AppDbContext</c>, with its jurisdiction and deleted-row filters: what a plain read and an "any jurisdiction" read
/// see, and that the records areas' readers built on it answer each agency of a region from its own settings.
/// </summary>
public sealed class AgencySettingsReaderTests : IDisposable
{
    private static readonly Guid Region = Guid.NewGuid();
    private static readonly Guid OtherRegion = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly DbContextOptions<SqliteTestAppDbContext> _options;

    public AgencySettingsReaderTests()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<SqliteTestAppDbContext>().UseSqlite(_connection).Options;
        using var context = ContextIn(Region);
        context.Database.EnsureCreated();
    }

    // ---- What a read sees ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_read_of_an_agency_of_the_same_jurisdiction_sees_its_rows_and_no_reset_or_other_agencys_row(bool anyJurisdiction)
    {
        var agency = Guid.NewGuid();
        await StoreAsync(Region, agency, (ConfigurationKeys.CaseStalledAfterDays, "9"), (ConfigurationKeys.ExportMaxRows, "2500"));
        await StoreAsync(Region, Guid.NewGuid(), (ConfigurationKeys.CaseStalledAfterDays, "8"), (ConfigurationKeys.CaseIntakeMode, "Manual"));
        await ResetAsync(Region, agency, ConfigurationKeys.ExportMaxRows);

        foreach (var settings in await ReadBothWaysAsync(Region, agency, anyJurisdiction))
        {
            Assert.Equal([ConfigurationKeys.CaseStalledAfterDays], settings.StoredRows.Select(s => s.Key));
            Assert.Equal(9, settings.EffectiveInt(ConfigurationKeys.CaseStalledAfterDays));
            Assert.Equal(ConfigurationKeys.DefaultExportMaxRows, settings.EffectiveInt(ConfigurationKeys.ExportMaxRows));
        }
    }

    [Fact]
    public async Task Only_an_any_jurisdiction_read_sees_an_agency_of_another_jurisdiction_and_never_a_reset_row()
    {
        var agency = Guid.NewGuid();
        await StoreAsync(OtherRegion, agency,
            (ConfigurationKeys.AgencyState, "NV"), (ConfigurationKeys.CaseStalledAfterDays, "9"), (ConfigurationKeys.ExportMaxRows, "2500"));
        await ResetAsync(OtherRegion, agency, ConfigurationKeys.ExportMaxRows);

        // To its own region the agency is unknown: nothing stored, so every setting is at its default.
        foreach (var settings in await ReadBothWaysAsync(Region, agency, anyJurisdiction: false))
        {
            Assert.Empty(settings.StoredRows);
            Assert.Equal(ConfigurationKeys.DefaultAgencyState, settings.State.Code);
            Assert.Equal(ConfigurationKeys.DefaultCaseStalledAfterDays, settings.EffectiveInt(ConfigurationKeys.CaseStalledAfterDays));
        }

        foreach (var settings in await ReadBothWaysAsync(Region, agency, anyJurisdiction: true))
        {
            Assert.Equal([ConfigurationKeys.AgencyState, ConfigurationKeys.CaseStalledAfterDays], settings.StoredRows.Select(s => s.Key).Order());
            Assert.Equal("NV", settings.State.Code);
            Assert.Equal(9, settings.EffectiveInt(ConfigurationKeys.CaseStalledAfterDays));
            Assert.Equal(ConfigurationKeys.DefaultExportMaxRows, settings.EffectiveInt(ConfigurationKeys.ExportMaxRows));
        }
    }

    /// <summary>
    /// The answers kept in a cache for every user of an agency (whether reference reads are recorded, whether units narrow
    /// what is seen, who sees a record under an order of nondisclosure, and the zone that decides an assignment's "today") must
    /// not depend on whose request loaded them: a user of another jurisdiction (a Super user has none) gets the agency's own setting, and a reset one is the default again.
    /// </summary>
    [Fact]
    public async Task The_cached_answers_read_the_agencys_own_setting_whoever_asks()
    {
        var agency = Guid.NewGuid();
        await StoreAsync(OtherRegion, agency,
            (ConfigurationKeys.AuditRecordReferenceReads, "true"), (ConfigurationKeys.OrganizationScope, OrganizationScopes.Units),
            (ConfigurationKeys.NondisclosureAccess, NondisclosureAccesses.PermissionOnly), (ConfigurationKeys.TimeZoneId, "America/Los_Angeles"));

        Assert.True(await RecordsReferenceReadsAsync(agency));
        Assert.True(Organization().NondisclosureByPermissionOnly(agency));
        Assert.True(Organization().ScopesByUnit(agency));
        // 11 PM on the 14th on the Pacific coast, 1 AM on the 15th on Central time, the default.
        Assert.Equal(new DateOnly(2026, 1, 14), Organization().TodayIn(agency));

        await ResetAsync(OtherRegion, agency, ConfigurationKeys.AuditRecordReferenceReads);
        await ResetAsync(OtherRegion, agency, ConfigurationKeys.OrganizationScope);
        await ResetAsync(OtherRegion, agency, ConfigurationKeys.NondisclosureAccess);
        await ResetAsync(OtherRegion, agency, ConfigurationKeys.TimeZoneId);

        Assert.False(await RecordsReferenceReadsAsync(agency));
        Assert.False(Organization().ScopesByUnit(agency));
        Assert.False(Organization().NondisclosureByPermissionOnly(agency));
        Assert.Equal(new DateOnly(2026, 1, 15), Organization().TodayIn(agency));
    }

    // ---- Agencies of one region that use their settings differently ----

    /// <summary>
    /// Three agencies sharing one region's database, set up as three kinds of customer set themselves up. A small Texas town
    /// that never opened the settings page runs on the defaults; a Texas border city keeps Mountain time (stored years ago
    /// under its Windows name), a 12-hour clock, its own numbers, required fields and wording, and lets only its
    /// administrators take over a lock; a Nevada city has the region's software but none of Texas's law. Each reader answers
    /// each of them from its own rows.
    /// </summary>
    [Fact]
    public async Task Each_agency_of_a_region_is_answered_from_its_own_settings()
    {
        var town = Guid.NewGuid();
        var borderCity = Guid.NewGuid();
        var nevadaCity = Guid.NewGuid();
        await StoreAsync(Region, town, (ConfigurationKeys.AgencyState, "TX"), (ConfigurationKeys.TimeZoneId, "America/Chicago"));
        await StoreAsync(Region, borderCity,
            (ConfigurationKeys.AgencyState, "TX"), (ConfigurationKeys.TimeZoneId, "Mountain Standard Time"),
            (ConfigurationKeys.TimeDisplayFormat, TimeDisplayFormats.Hour12), (ConfigurationKeys.AmbiguousLocalTime, AmbiguousLocalTimeModes.AssumeStandard),
            (ConfigurationKeys.MapStartCoordinates, "31.7619, -106.4850"), (ConfigurationKeys.LockTimeoutSeconds, "900"),
            (ConfigurationKeys.CitationMinimumDaysToAppearance, "21"), (ConfigurationKeys.CitationFineAlternativesNotice, " Ask the court about payment plans. "),
            (ConfigurationKeys.CaseStalledAfterDays, "14"), (ConfigurationKeys.CaseClosureApproval, CaseClosureApprovalModes.SelfApproval),
            (ConfigurationKeys.PrintHeaderText, " Border City Police "), (ConfigurationKeys.ExportMaxRows, "2500"),
            (ConfigurationKeys.ArrestFormat, "BC-yy-xxxxx"), (ConfigurationKeys.IncidentRequiredFields, "Charge, location"),
            (ConfigurationKeys.LockTakeoverRoles, "admin"),
            (ConfigurationKeys.CitationComplaintPhone, " (915) 555-0100 "), (ConfigurationKeys.CitationComplaintEmail, "complaints@example.org"));
        // Rows copied from a Texas agency: its notice and complaint contacts do not carry over, and the shorter appearance period stands, since
        // Nevada sets no floor.
        await StoreAsync(Region, nevadaCity,
            (ConfigurationKeys.AgencyState, "NV"), (ConfigurationKeys.TimeZoneId, "America/Los_Angeles"),
            (ConfigurationKeys.CitationMinimumDaysToAppearance, "5"), (ConfigurationKeys.CitationFineAlternativesNotice, "A Texas notice."),
            (ConfigurationKeys.CitationComplaintPhone, "(972) 555-0100"));

        var small = await ReadAsync(town);
        Assert.Equal(("TX", 17), (small.State.State.Code, small.State.AdultCriminalAge));
        Assert.Equal(new DateTime(2026, 1, 15, 14, 5, 0), small.LocalOfTwentyOhFiveUtc);
        Assert.Equal("01/15/2026 14:05 CST", small.PrintedTime);
        Assert.Equal(LocalTimeEntryPolicy.Default, small.EntryPolicy);
        Assert.Equal((LocationMapSettingsDto.DefaultLatitude, LocationMapSettingsDto.DefaultLongitude), small.MapStart);
        Assert.Equal(TimeSpan.FromSeconds(ConfigurationKeys.DefaultLockTimeoutSeconds), small.LockTimeout);
        Assert.Equal(ConfigurationKeys.TexasMinimumCitationDaysToAppearance, small.DaysToAppearance);
        Assert.Equal(StateProfile.TexasCitationFineAlternativesNotice, small.Notices.FineAlternatives);
        Assert.NotNull(small.Notices.FirearmAdmonishment);
        Assert.Equal((null, null, null), (small.Notices.ComplaintPhone, small.Notices.ComplaintMailingAddress, small.Notices.ComplaintEmail));
        Assert.Equal((ConfigurationKeys.DefaultCaseStalledAfterDays, false), (small.StalledAfterDays, small.AllowsSelfApproval));
        Assert.Equal(("Police records", ConfigurationKeys.DefaultExportMaxRows), (small.PrintHeader, small.ExportMaxRows));
        Assert.Equal("AR-2026-000001", small.ArrestNumber);
        Assert.Equal(IncidentReportRequirements.DefaultFor(StateProfile.Texas), small.RequiredFields);
        Assert.Equal(LockTakeoverRoles.Default, small.TakeoverRoles);

        var border = await ReadAsync(borderCity);
        Assert.Equal(("TX", 17), (border.State.State.Code, border.State.AdultCriminalAge));
        Assert.Equal(new DateTime(2026, 1, 15, 13, 5, 0), border.LocalOfTwentyOhFiveUtc);
        Assert.Equal("01/15/2026 1:05 PM MST", border.PrintedTime);
        Assert.Equal(
            new LocalTimeEntryPolicy(AmbiguousLocalTimeModes.AssumeStandard, NonexistentLocalTimeModes.Default, TimeDisplayFormats.Hour12), border.EntryPolicy);
        Assert.Equal((31.7619, -106.485), border.MapStart);
        Assert.Equal(TimeSpan.FromMinutes(15), border.LockTimeout);
        Assert.Equal(21, border.DaysToAppearance);
        Assert.Equal("Ask the court about payment plans.", border.Notices.FineAlternatives);
        Assert.Equal(
            ("(915) 555-0100", null, "complaints@example.org"),
            (border.Notices.ComplaintPhone, border.Notices.ComplaintMailingAddress, border.Notices.ComplaintEmail));
        Assert.Equal((14, true), (border.StalledAfterDays, border.AllowsSelfApproval));
        Assert.Equal(("Border City Police", 2500), (border.PrintHeader, border.ExportMaxRows));
        Assert.Equal("BC-26-00001", border.ArrestNumber);
        Assert.Equal([IncidentReportRequirements.Location, IncidentReportRequirements.Charge], border.RequiredFields.OrderByDescending(f => f));
        Assert.Equal([RoleNames.Admin], border.TakeoverRoles);

        var nevada = await ReadAsync(nevadaCity);
        Assert.Equal(("NV", 18, (string?)null), (nevada.State.State.Code, nevada.State.AdultCriminalAge, nevada.State.DisclosureLaw));
        Assert.Equal(new DateTime(2026, 1, 15, 12, 5, 0), nevada.LocalOfTwentyOhFiveUtc);
        Assert.Equal("01/15/2026 12:05 PST", nevada.PrintedTime);
        Assert.Equal(5, nevada.DaysToAppearance);
        Assert.Equal(CitationPrintNoticesDto.None, nevada.Notices);
        Assert.Equal((ConfigurationKeys.DefaultCaseStalledAfterDays, false), (nevada.StalledAfterDays, nevada.AllowsSelfApproval));
        Assert.Equal(("Police records", ConfigurationKeys.DefaultExportMaxRows), (nevada.PrintHeader, nevada.ExportMaxRows));
        Assert.Equal("AR-2026-000001", nevada.ArrestNumber);
        Assert.Equal(IncidentReportRequirements.Default, nevada.RequiredFields);
        Assert.Equal(LockTakeoverRoles.Default, nevada.TakeoverRoles);
    }

    /// <summary>
    /// "Today", which no report entry's or vehicle's date may pass, is the agency's own. The two zones are 26 hours apart, so
    /// their dates differ at every hour the test can run.
    /// </summary>
    [Fact]
    public async Task No_date_may_pass_today_in_the_agencys_own_zone()
    {
        var ahead = Guid.NewGuid();
        var behind = Guid.NewGuid();
        await StoreAsync(Region, ahead, (ConfigurationKeys.TimeZoneId, "Pacific/Kiritimati"));
        await StoreAsync(Region, behind, (ConfigurationKeys.TimeZoneId, "Etc/GMT+12"));
        await using var db = ContextIn(Region);

        var today = await VehicleRules.AgencyTodayAsync(db, ahead, CancellationToken.None);
        Assert.True(await VehicleRules.AgencyTodayAsync(db, behind, CancellationToken.None) < today);

        await EnsureReportDateAsync(ahead);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => EnsureReportDateAsync(behind));
        Assert.Equal("The date cannot be in the future.", refused.Message);

        Task EnsureReportDateAsync(Guid agency) =>
            InvolvementRules.EnsureReportDateAsync(db, agency, InvolvementOwnerTypes.Arrest, Guid.NewGuid(), today, CancellationToken.None);
    }

    private sealed record Answers(
        AgencyStateSettings State, DateTime LocalOfTwentyOhFiveUtc, string PrintedTime, LocalTimeEntryPolicy EntryPolicy,
        (double, double) MapStart, TimeSpan LockTimeout, int DaysToAppearance, CitationPrintNoticesDto Notices,
        int StalledAfterDays, bool AllowsSelfApproval, string PrintHeader, int ExportMaxRows, string ArrestNumber,
        IReadOnlyList<string> RequiredFields, IReadOnlyList<string> TakeoverRoles);

    private async Task<Answers> ReadAsync(Guid agency)
    {
        var ct = CancellationToken.None;
        var instant = new DateTimeOffset(2026, 1, 15, 20, 5, 0, TimeSpan.Zero);
        await using var db = ContextIn(Region);
        var tenant = new TestTenantProvider(Region, agency);
        var contexts = new Contexts(() => ContextIn(Region));
        var zones = new AgencyTimeZoneProvider(contexts);
        var map = await new GetLocationMapSettingsHandler(db, tenant, new NoJurisdictionConfiguration()).Handle(new GetLocationMapSettingsQuery(), ct);
        // The time readers alone are asked of the printer, which take none of the services left out.
        var printer = new ReportPrinter(db, tenant, new TestCurrentUser(), zones, new NoNames(), null!, null!);
        await printer.LoadAsync(ct);
        return new Answers(
            await AgencyStateSettings.GetAsync(db, agency, ct),
            AgencyTimeZone.ToAgencyTime(instant.UtcDateTime, zones.GetTimeZone(agency)),
            printer.Time(instant.UtcDateTime),
            new LocalTimeEntryPolicyProvider(contexts).GetPolicy(agency),
            (map.StartLatitude, map.StartLongitude),
            await LockTimeoutResolver.ResolveAsync(db, agency, ct),
            (await CitationIssueReadiness.LoadPolicyAsync(db, agency, ct)).MinimumDaysToAppearance,
            await new GetCitationPrintNoticesHandler(db, tenant).Handle(new GetCitationPrintNoticesQuery(), ct),
            await CaseCommandSupport.GetStalledAfterDaysAsync(db, agency, ct),
            await CaseCommandSupport.AllowsSelfApprovalAsync(db, agency, ct),
            printer.Settings.HeaderText,
            (await PrintSettings.ExportSettingsAsync(db, agency, ct)).MaxRows,
            await new GenerateArrestNumHandler(db, tenant, new FixedTime(instant)).Handle(new GenerateArrestNumCommand(), ct),
            await IncidentReportReadiness.GetRequiredAsync(db, agency, ct),
            await LockTakeoverRoles.ResolveAsync(db, agency, ct));
    }

    // ---- Support ----

    private async Task<AgencySettings[]> ReadBothWaysAsync(Guid asUserOf, Guid agency, bool anyJurisdiction)
    {
        await using var db = ContextIn(asUserOf);
        return
        [
            await AgencySettings.ReadAsync(db, agency, anyJurisdiction, CancellationToken.None),
            AgencySettings.Read(db, agency, anyJurisdiction),
            .. anyJurisdiction ? (AgencySettings[])[] : [await AgencySettings.ReadAsync(db, agency, CancellationToken.None), AgencySettings.Read(db, agency)],
        ];
    }

    private async Task<bool> RecordsReferenceReadsAsync(Guid agency) =>
        await new AuditReferenceReads(new Contexts(() => ContextIn(Region)), new AuditReferenceReadCache()).RecordedForAsync(agency, CancellationToken.None);

    /// <summary>An organization reader with nothing cached yet, asked by a user of <see cref="Region"/>.</summary>
    private UserOrganizationResolver Organization() =>
        new(new Contexts(() => ContextIn(Region)), new AgencyOrganizationCache(TimeProvider.System), new FixedTime(new DateTimeOffset(2026, 1, 15, 7, 0, 0, TimeSpan.Zero)));

    private async Task StoreAsync(Guid jurisdiction, Guid agency, params (string Key, string Value)[] rows)
    {
        await using var db = ContextIn(jurisdiction);
        db.AgencyConfigurations.AddRange(rows.Select(r => new AgencyConfiguration(jurisdiction, agency, r.Key, r.Value)));
        await db.SaveChangesAsync();
    }

    private async Task ResetAsync(Guid jurisdiction, Guid agency, string key)
    {
        await using var db = ContextIn(jurisdiction);
        (await db.AgencyConfigurations.SingleAsync(c => c.AgencyId == agency && c.Key == key)).SoftDelete(User);
        await db.SaveChangesAsync();
    }

    private SqliteTestAppDbContext ContextIn(Guid jurisdiction) => new(_options, new UserOf(jurisdiction), new TestDomainEventDispatcher());

    public void Dispose() => _connection.Dispose();

    private sealed class UserOf(Guid jurisdiction) : ITenantProvider
    {
        public Guid GetJurisdictionId() => jurisdiction;
        public Guid GetAgencyId() => Guid.Empty;
        public Guid GetUserId() => User;
        public void SetJurisdictionId(Guid id) { }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Contexts(Func<SqliteTestAppDbContext> create) : IApplicationDbContextFactory
    {
        public ApplicationDbContextLease Create() => new(create(), ownsContext: true);
    }

    private sealed class NoJurisdictionConfiguration : IJurisdictionConfigurationRepository
    {
        public Task<JurisdictionConfiguration?> GetByJurisdictionIdAsync(Guid jurisdictionId, CancellationToken cancellationToken) =>
            Task.FromResult<JurisdictionConfiguration?>(null);
    }

    private sealed class NoNames : ICaseAssigneeDirectory
    {
        public Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CaseAssigneeDto>>([]);
        public Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }
}
