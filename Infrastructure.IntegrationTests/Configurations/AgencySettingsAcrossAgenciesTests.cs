using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Locks;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Configurations;

/// <summary>
/// The bulk form of the settings reader (<see cref="AgencySettingsByAgency"/>, roadmap 3.11, D10) and what is built on it,
/// against the real <c>AppDbContext</c>: the sign-in limits, the password length, the lock sweep and the filing clock. The
/// agencies are the ones a hosted system really mixes: a town that changed nothing, a sheriff's office with stricter rules,
/// another region's city, and an agency nobody ever set up. The sign-in and the sweep run with nobody signed in, so their
/// tenant provider has no jurisdiction to give and any query that still asks for one fails.
/// </summary>
public sealed class AgencySettingsAcrossAgenciesTests : IDisposable
{
    private static readonly Guid Region = Guid.NewGuid();
    private static readonly Guid OtherRegion = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    private readonly Guid _town = Guid.NewGuid();
    private readonly Guid _sheriff = Guid.NewGuid();
    private readonly Guid _otherRegionsCity = Guid.NewGuid();
    private readonly Guid _neverSetUp = Guid.NewGuid();

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly DbContextOptions<SqliteTestAppDbContext> _options;
    private readonly ServiceProvider _nobodySignedIn;
    private readonly MovableClock _clock = new() { Now = new DateTimeOffset(2026, 12, 21, 14, 0, 0, TimeSpan.Zero) };

    public AgencySettingsAcrossAgenciesTests()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<SqliteTestAppDbContext>().UseSqlite(_connection).Options;
        using var context = ContextIn(Region);
        context.Database.EnsureCreated();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<ITenantProvider, NobodySignedIn>();
        services.AddScoped<IDomainEventDispatcher, TestDomainEventDispatcher>();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection));
        services.AddSingleton<LockCleanupService>();
        _nobodySignedIn = services.BuildServiceProvider();
    }

    // ---- The bulk read ----

    [Fact]
    public async Task A_read_of_every_agency_keeps_to_the_jurisdiction_unless_it_is_lifted()
    {
        await StoreAsync(Region, _town, (ConfigurationKeys.AgencyState, "TX"));
        await StoreAsync(Region, _sheriff, (ConfigurationKeys.AgencyState, "TX"), (ConfigurationKeys.PropertyStolenNotice, PropertyStolenNoticeModes.AgencyName));
        await StoreAsync(OtherRegion, _otherRegionsCity,
            (ConfigurationKeys.AgencyState, "NV"), (ConfigurationKeys.PropertyStolenNotice, PropertyStolenNoticeModes.AgencyName));

        await using var db = ContextIn(Region);
        var ours = await AgencySettings.ReadEveryAgencyAsync(db, [ConfigurationKeys.PropertyStolenNotice], anyJurisdiction: false, CancellationToken.None);
        var all = await AgencySettings.ReadEveryAgencyAsync(db, [ConfigurationKeys.PropertyStolenNotice], anyJurisdiction: true, CancellationToken.None);

        Assert.Equal(new[] { _town, _sheriff }.Order(), ours.AgencyIds.Order());
        Assert.Equal(PropertyStolenNoticeModes.AgencyName, ours.For(_sheriff).Effective(ConfigurationKeys.PropertyStolenNotice));
        // The other region's agency chose to be named, but not to this region: here it is an agency that stores nothing.
        Assert.Equal(PropertyStolenNoticeModes.None, ours.For(_otherRegionsCity).Effective(ConfigurationKeys.PropertyStolenNotice));

        Assert.Equal(new[] { _town, _sheriff, _otherRegionsCity }.Order(), all.AgencyIds.Order());
        Assert.Equal(PropertyStolenNoticeModes.AgencyName, all.For(_otherRegionsCity).Effective(ConfigurationKeys.PropertyStolenNotice));
        Assert.Equal("NV", all.For(_otherRegionsCity).State.Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_agency_that_stores_nothing_or_reset_its_value_has_the_defaults_of_its_own_state(bool anyJurisdiction)
    {
        var nevada = Guid.NewGuid();
        await StoreAsync(Region, _sheriff, (ConfigurationKeys.AgencyState, "TX"), (ConfigurationKeys.AdultCriminalAge, "19"));
        await StoreAsync(Region, nevada, (ConfigurationKeys.AgencyState, "NV"), (ConfigurationKeys.AdultCriminalAge, "20"));
        await ResetAsync(Region, nevada, ConfigurationKeys.AdultCriminalAge);

        await using var db = ContextIn(Region);
        foreach (var settings in new[]
                 {
                     await AgencySettings.ReadEveryAgencyAsync(db, [ConfigurationKeys.AdultCriminalAge], anyJurisdiction, CancellationToken.None),
                     await AgencySettings.ReadAgenciesAsync(db, [_sheriff, nevada, _neverSetUp], [ConfigurationKeys.AdultCriminalAge], anyJurisdiction, CancellationToken.None),
                 })
        {
            Assert.Equal(19, settings.For(_sheriff).EffectiveInt(ConfigurationKeys.AdultCriminalAge));
            // Nevada's age, not Texas's: the state comes with the settings asked for, though this caller did not name it.
            Assert.Equal(18, settings.For(nevada).EffectiveInt(ConfigurationKeys.AdultCriminalAge));
            Assert.Null(settings.For(nevada).StoredValue(ConfigurationKeys.AdultCriminalAge));
            Assert.Equal(17, settings.For(_neverSetUp).EffectiveInt(ConfigurationKeys.AdultCriminalAge));
            Assert.DoesNotContain(_neverSetUp, settings.AgencyIds);
        }
    }

    /// <summary>
    /// Every rule setting of the catalog that is the agency's alone, one added later included, is the same read in bulk as on
    /// its own: stored within its rules, stored as something no reader takes, and not stored, for an agency in each of two
    /// states. One the region may hold is refused in bulk (the next test).
    /// </summary>
    [Fact]
    public async Task Every_setting_reads_the_same_for_many_agencies_as_for_one()
    {
        var settings = SettingsCatalog.All.Where(d => d.Purpose == SettingPurpose.Rule && !d.Layers.HasFlag(SettingLayers.Region)).ToList();
        var agencies = new List<Guid>();
        foreach (var state in new[] { "TX", "NV" })
            foreach (var value in new Func<SettingDefinition, string?>[]
                     {
                         d => d.Maximum?.ToString() ?? d.AllowedValues.LastOrDefault()?.Code ?? d.Default(StateProfile.FromConfigValue(state)),
                         _ => "?!",
                         _ => null,
                     })
            {
                var agency = Guid.NewGuid();
                agencies.Add(agency);
                await StoreAsync(Region, agency, [
                    (ConfigurationKeys.AgencyState, state),
                    .. settings.Where(d => d.Key != ConfigurationKeys.AgencyState && value(d) is not null).Select(d => (d.Key, value(d)!)),
                ]);
            }

        await using var db = ContextIn(Region);
        var many = await AgencySettings.ReadEveryAgencyAsync(db, [.. settings.Select(d => d.Key)], anyJurisdiction: false, CancellationToken.None);

        foreach (var agency in agencies.Append(_neverSetUp))
        {
            var one = await AgencySettings.ReadAsync(db, agency, CancellationToken.None);
            Assert.Equal(one.State.Code, many.For(agency).State.Code);
            Assert.All(settings, d => Assert.Equal((d.Key, one.Effective(d.Key)), (d.Key, many.For(agency).Effective(d.Key))));
        }
    }

    /// <summary>
    /// A read of every jurisdiction's agencies names agencies and not their regions, and an agency with nothing stored has no
    /// row to tell its region by: asked with the agency alone, a setting the region may hold is refused, never answered as if
    /// its region had no value. Asked with the region too, or in a read of one jurisdiction, it has the region's.
    /// </summary>
    [Fact]
    public async Task A_setting_the_region_may_hold_needs_the_agencys_region_in_a_read_of_every_jurisdiction()
    {
        var regional = SettingsCatalog.All.Where(d => d.Purpose == SettingPurpose.Rule && d.Layers.HasFlag(SettingLayers.Region)).Select(d => d.Key).ToList();
        Assert.Contains(ConfigurationKeys.SessionIdleLockMinutes, regional);
        await using var db = ContextIn(Region);
        db.JurisdictionSettings.AddRange(
            new JurisdictionSetting(Region, ConfigurationKeys.SessionIdleLockMinutes, "15"),
            new JurisdictionSetting(OtherRegion, ConfigurationKeys.SessionIdleLockMinutes, "20"));
        await db.SaveChangesAsync();

        var all = await AgencySettings.ReadEveryAgencyAsync(db, regional, anyJurisdiction: true, CancellationToken.None);
        Assert.All(regional, key =>
        {
            var refused = Assert.Throws<InvalidOperationException>(() => all.For(_neverSetUp).Effective(key));
            Assert.Contains("which region", refused.Message, StringComparison.Ordinal);
        });
        Assert.Equal("15", all.For(Region, _neverSetUp).Effective(ConfigurationKeys.SessionIdleLockMinutes));
        Assert.Equal("20", all.For(OtherRegion, _neverSetUp).Effective(ConfigurationKeys.SessionIdleLockMinutes));
        Assert.Equal("30", all.For(Guid.NewGuid(), _neverSetUp).Effective(ConfigurationKeys.SessionIdleLockMinutes));

        var ours = await AgencySettings.ReadAgenciesAsync(db, [_neverSetUp], regional, anyJurisdiction: false, CancellationToken.None);
        Assert.Equal("15", ours.For(_neverSetUp).Effective(ConfigurationKeys.SessionIdleLockMinutes));
    }

    [Fact]
    public async Task What_a_read_did_not_name_is_refused_and_never_answered_with_a_default()
    {
        await StoreAsync(Region, _sheriff, (ConfigurationKeys.SessionIdleLockMinutes, "10"), (ConfigurationKeys.PasswordMinimumLength, "16"));

        await using var db = ContextIn(Region);
        var settings = await AgencySettings.ReadAgenciesAsync(
            db, [_sheriff], [ConfigurationKeys.SessionIdleLockMinutes], anyJurisdiction: false, CancellationToken.None);

        Assert.Equal(10, settings.For(_sheriff).EffectiveInt(ConfigurationKeys.SessionIdleLockMinutes));
        // The sheriff's 16 characters, asked of a read that did not fetch them: a default of 12 would pass for its choice.
        var notRead = Assert.Throws<InvalidOperationException>(() => settings.For(_sheriff).EffectiveInt(ConfigurationKeys.PasswordMinimumLength));
        Assert.Contains(ConfigurationKeys.PasswordMinimumLength, notRead.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => settings.For(_sheriff).StoredValue(ConfigurationKeys.PasswordMinimumLength));
        Assert.Throws<InvalidOperationException>(() => settings.For(_town));

        var none = await AgencySettings.ReadAgenciesAsync(db, [], [ConfigurationKeys.SessionIdleLockMinutes], anyJurisdiction: false, CancellationToken.None);
        Assert.Empty(none.AgencyIds);
        Assert.Throws<InvalidOperationException>(() => none.For(_sheriff));
        // A key no setting declares is refused before the table is asked.
        await Assert.ThrowsAnyAsync<Exception>(() => AgencySettings.ReadEveryAgencyAsync(db, ["NoSuchSetting"], anyJurisdiction: false, CancellationToken.None));
    }

    // ---- Sign-in ----

    /// <summary>
    /// A town officer who also works a second job for the sheriff is held to the stricter of the two, and the agency that
    /// chose nothing counts with the default. A value the setting's rules refuse, stored by hand, is not used.
    /// </summary>
    [Fact]
    public async Task The_session_limits_are_the_strictest_of_the_accounts_agencies_with_nobody_signed_in()
    {
        await StoreAsync(Region, _town, (ConfigurationKeys.AgencyState, "TX"));
        await StoreAsync(Region, _sheriff, (ConfigurationKeys.SessionIdleLockMinutes, "10"), (ConfigurationKeys.SessionAbsoluteLimitHours, "24"));
        await StoreAsync(OtherRegion, _otherRegionsCity, (ConfigurationKeys.SessionIdleLockMinutes, "20"), (ConfigurationKeys.SessionAbsoluteLimitHours, "8"));
        var limits = new AgencySessionLimits(_nobodySignedIn.GetRequiredService<IServiceScopeFactory>(), _clock);

        Assert.Equal((30, 12), await LimitsAsync(_town));
        Assert.Equal((10, 12), await LimitsAsync(_sheriff));
        Assert.Equal((10, 12), await LimitsAsync(_town, _sheriff));
        Assert.Equal((20, 8), await LimitsAsync(_otherRegionsCity));
        Assert.Equal((10, 8), await LimitsAsync(_otherRegionsCity, _sheriff, _neverSetUp));
        Assert.Equal((30, 12), await LimitsAsync(_neverSetUp));
        Assert.Equal((30, 12), await LimitsAsync());

        // The sheriff goes back to the default: not before the kept answer runs out, and then at once.
        await ResetAsync(Region, _sheriff, ConfigurationKeys.SessionIdleLockMinutes);
        Assert.Equal((10, 12), await LimitsAsync(_sheriff));
        _clock.Now += AgencySessionLimits.CacheLifetime;
        Assert.Equal((30, 12), await LimitsAsync(_sheriff));

        async Task<(int IdleMinutes, int AbsoluteHours)> LimitsAsync(params Guid[] agencies)
        {
            var inRegions = agencies.Select(a => new AgencyInRegion(a == _otherRegionsCity ? OtherRegion : Region, a)).ToList();
            return ((int)(await limits.IdleLockAsync(inRegions)).TotalMinutes, (int)(await limits.AbsoluteLimitAsync(inRegions)).TotalHours);
        }
    }

    [Fact]
    public async Task The_password_length_is_the_agencys_own_whatever_its_region_and_a_reset_one_is_the_default()
    {
        await StoreAsync(Region, _town, (ConfigurationKeys.AgencyState, "TX"));
        await StoreAsync(Region, _sheriff, (ConfigurationKeys.PasswordMinimumLength, "16"));
        await StoreAsync(OtherRegion, _otherRegionsCity, (ConfigurationKeys.PasswordMinimumLength, "20"));
        var rules = new AgencyAccountRules(_nobodySignedIn.GetRequiredService<IServiceScopeFactory>(), _clock);

        Assert.Equal(16, await rules.PasswordMinimumLengthAsync(_sheriff));
        Assert.Equal(20, await rules.PasswordMinimumLengthAsync(_otherRegionsCity));
        Assert.Equal(ConfigurationKeys.DefaultPasswordMinimumLength, await rules.PasswordMinimumLengthAsync(_town));
        Assert.Equal(ConfigurationKeys.DefaultPasswordMinimumLength, await rules.PasswordMinimumLengthAsync(_neverSetUp));

        await ResetAsync(Region, _sheriff, ConfigurationKeys.PasswordMinimumLength);
        _clock.Now += AgencyAccountRules.CacheLifetime;
        Assert.Equal(ConfigurationKeys.DefaultPasswordMinimumLength, await rules.PasswordMinimumLengthAsync(_sheriff));
    }

    [Fact]
    public async Task The_longest_password_age_is_the_agencys_own_whatever_its_region_and_one_out_of_bounds_is_the_default()
    {
        await StoreAsync(Region, _sheriff, (ConfigurationKeys.PasswordMaxAgeDays, "90"));
        await StoreAsync(Region, _town, (ConfigurationKeys.PasswordMaxAgeDays, "3650"));
        await StoreAsync(OtherRegion, _otherRegionsCity, (ConfigurationKeys.PasswordMaxAgeDays, "180"), (ConfigurationKeys.PasswordMinimumLength, "20"));
        var rules = new AgencyAccountRules(_nobodySignedIn.GetRequiredService<IServiceScopeFactory>(), _clock);

        Assert.Equal(90, await rules.PasswordMaxAgeDaysAsync(_sheriff));
        Assert.Equal((180, 20), (await rules.PasswordMaxAgeDaysAsync(_otherRegionsCity), await rules.PasswordMinimumLengthAsync(_otherRegionsCity)));
        Assert.Equal(ConfigurationKeys.DefaultPasswordMaxAgeDays, await rules.PasswordMaxAgeDaysAsync(_town));
        Assert.Equal(ConfigurationKeys.DefaultPasswordMaxAgeDays, await rules.PasswordMaxAgeDaysAsync(_neverSetUp));
        Assert.Equal(ConfigurationKeys.DefaultPasswordMaxAgeDays, await rules.PasswordMaxAgeDaysAsync(Guid.Empty));
    }

    // ---- The lock sweep ----

    /// <summary>
    /// The sweep frees a lock only when its own agency's time is up, in either region. After two minutes a one-minute
    /// agency's is freed, while a town on the default (ten minutes), an agency that went back to it and one whose stored
    /// value is no number keep theirs. After half an hour the default's is freed too, and an agency that gives its officers
    /// an hour keeps its own.
    /// </summary>
    [Fact]
    public async Task The_lock_sweep_takes_each_agencys_own_time_in_every_region_with_nobody_signed_in()
    {
        var wentBack = Guid.NewGuid();
        var unreadable = Guid.NewGuid();
        await StoreAsync(Region, _town, (ConfigurationKeys.AgencyState, "TX"));
        await StoreAsync(Region, _sheriff, (ConfigurationKeys.LockTimeoutSeconds, "60"));
        await StoreAsync(OtherRegion, _otherRegionsCity, (ConfigurationKeys.LockTimeoutSeconds, "60"));
        await StoreAsync(Region, wentBack, (ConfigurationKeys.LockTimeoutSeconds, "60"));
        await ResetAsync(Region, wentBack, ConfigurationKeys.LockTimeoutSeconds);
        await StoreAsync(Region, unreadable, (ConfigurationKeys.LockTimeoutSeconds, "ten minutes"));
        var anHour = Guid.NewGuid();
        await StoreAsync(Region, anHour, (ConfigurationKeys.LockTimeoutSeconds, "3600"));
        var number = 0;
        foreach (var (region, agency, minutesAgo) in new[]
                 {
                     (Region, _town, 2), (Region, _sheriff, 2), (OtherRegion, _otherRegionsCity, 2), (Region, wentBack, 2), (Region, unreadable, 2),
                     (Region, anHour, 30), (Region, _neverSetUp, 30),
                 })
            await LockedCitationAsync(region, agency, DateTime.UtcNow.AddMinutes(-minutesAgo), $"CT-{number++}");

        await _nobodySignedIn.GetRequiredService<LockCleanupService>().ReleaseExpiredLocksAsync(CancellationToken.None);

        await using var db = ContextIn(Region);
        var held = await db.Citations.IgnoreQueryFilters().Where(c => c.LockedAtUtc != null).Select(c => c.AgencyId).ToListAsync();
        Assert.Equal(new[] { _town, wentBack, unreadable, anHour }.Order(), held.Order());
    }

    /// <summary>
    /// A narrative locked five hours ago is past the default four, but not past the eight a large office gives a long report;
    /// the time is the agency's of the officer who is writing.
    /// </summary>
    [Fact]
    public async Task The_lock_sweep_leaves_a_long_narrative_to_an_agency_that_gives_it_longer_than_the_default()
    {
        await StoreAsync(Region, _sheriff, (ConfigurationKeys.NarrativeLockTimeoutSeconds, "28800"));
        await StoreAsync(Region, _town, (ConfigurationKeys.LockTimeoutSeconds, "86400"));
        await using (var db = ContextIn(Region))
        {
            foreach (var agency in new[] { _sheriff, _town })
            {
                var narrative = new Narrative(Region, "Homicide supplement", "The scene, room by room.");
                db.Narratives.Add(narrative);
                await db.SaveChangesAsync();
                await db.Narratives.IgnoreQueryFilters().Where(n => n.Id == narrative.Id).ExecuteUpdateAsync(s => s
                    .SetProperty(n => n.LockedByUserId, User)
                    .SetProperty(n => n.LockedByAgencyId, agency)
                    .SetProperty(n => n.LockedAtUtc, DateTime.UtcNow.AddHours(-5)));
            }
        }

        await _nobodySignedIn.GetRequiredService<LockCleanupService>().ReleaseExpiredLocksAsync(CancellationToken.None);

        // The town's record lock runs a day; its narratives have a time of their own, the default.
        await using var after = ContextIn(Region);
        var held = await after.Narratives.IgnoreQueryFilters().Where(n => n.LockedAtUtc != null).Select(n => n.LockedByAgencyId).ToListAsync();
        Assert.Equal([_sheriff], held);
    }

    // ---- The filing clock ----

    /// <summary>
    /// An arrest with no stored instant is read in its case's agency's own zone: 9:15 in the morning is an hour later on the
    /// clock of El Paso than on Dallas's.
    /// </summary>
    [Fact]
    public async Task The_filing_clocks_rebuild_reads_an_old_arrest_time_in_each_agencys_own_zone()
    {
        var dallas = Guid.NewGuid();
        var elPaso = Guid.NewGuid();
        await StoreAsync(Region, dallas, (ConfigurationKeys.TimeZoneId, "America/Chicago"));
        await StoreAsync(Region, elPaso, (ConfigurationKeys.TimeZoneId, "America/Denver"));
        var arrestedAt = new DateTime(2025, 1, 10, 9, 15, 0, DateTimeKind.Unspecified);
        var cases = new List<Case>();
        await using var db = ContextIn(Region);
        foreach (var agency in new[] { dallas, elPaso, _neverSetUp })
        {
            var incident = new IncidentFactory().Create(new CreateIncidentRequest
            {
                JurisdictionId = Region,
                AgencyId = agency,
                Details = new IncidentDetails { IncidentNum = $"25-{cases.Count}", LocalNum = "", Description = "Burglary", CFSNum = "" },
            });
            incident.Open(new UserModificationContext(User), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
            var arrest = new Arrest(Region, agency, nameId: null, arrestedAt, $"A25-{cases.Count}", primaryIncidentId: null);
            db.AddRange(incident, arrest, new IncidentArrestLink(Region, incident.Id, arrest.Id, User));
            cases.Add(CaseFactory.Open(incident, User, new DateTime(2025, 1, 11, 0, 0, 0, DateTimeKind.Utc)));
        }
        await db.SaveChangesAsync();
        await db.Arrests.IgnoreQueryFilters().ExecuteUpdateAsync(u => u.SetProperty(a => a.ArrestedAtUtc, (DateTime?)null));

        var states = await CaseFilingClock.ReadAsync(db, cases, Region, CancellationToken.None);

        Assert.Equal(
            [new DateTime(2025, 1, 10, 15, 15, 0), new DateTime(2025, 1, 10, 16, 15, 0), new DateTime(2025, 1, 10, 15, 15, 0)],
            cases.Select(c => states[c.Id].UnfiledArrestAtUtc!.Value));
    }

    // ---- Support ----

    private async Task<Guid> LockedCitationAsync(Guid jurisdiction, Guid agency, DateTime lockedAtUtc, string number)
    {
        await using var db = ContextIn(jurisdiction);
        var citation = new Citation(jurisdiction, agency, "Speeding", new DateTime(2026, 12, 1, 9, 0, 0), number);
        db.Citations.Add(citation);
        await db.SaveChangesAsync();
        await db.Citations.IgnoreQueryFilters().Where(c => c.Id == citation.Id).ExecuteUpdateAsync(s => s
            .SetProperty(c => c.LockedByUserId, User)
            .SetProperty(c => c.LockedAtUtc, lockedAtUtc));
        return citation.Id;
    }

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

    private SqliteTestAppDbContext ContextIn(Guid jurisdiction) =>
        new(_options, new TestTenantProvider(jurisdiction), new TestDomainEventDispatcher());

    public void Dispose()
    {
        _nobodySignedIn.Dispose();
        _connection.Dispose();
    }

    /// <summary>As <c>HttpTenantProvider</c> is with no request: it has no jurisdiction, agency or user to give.</summary>
    private sealed class NobodySignedIn : ITenantProvider
    {
        public Guid GetJurisdictionId() => throw new InvalidOperationException("Missing required claim: jurisdiction");
        public Guid GetAgencyId() => throw new InvalidOperationException("The request has no active agency.");
        public Guid GetUserId() => throw new InvalidOperationException("Missing required claim: user");
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class MovableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
