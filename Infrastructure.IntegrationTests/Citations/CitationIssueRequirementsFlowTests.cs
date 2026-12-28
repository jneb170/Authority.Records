using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Citations.Commands.AcquireCitationLock;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Commands.IssueCitation;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Citations.Queries.GetCitationIssueProblems;
using Modules.Records.Application.Citations.Queries.GetCitationIssueWarnings;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Citations;

/// <summary>
/// Issue #124 end to end against in-memory SQLite: IssueCitationCommand refuses a citation that lacks
/// what a citation must carry, lists every missing element, follows the agency's
/// CitationIssueRequiredFields and CitationMinimumDaysToAppearance settings, and issues a complete one.
/// </summary>
public sealed class CitationIssueRequirementsFlowTests : IDisposable
{
    private static readonly DateTime IssuedAt = DateTime.UtcNow.Date.AddDays(-1).AddHours(14);

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly TestCitationChoices _choices;

    public CitationIssueRequirementsFlowTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<ITenantProvider>(_ => new FixedTenant(_jurisdictionId, _agencyId, _userId));
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(_userId));
        services.AddScoped<ICurrentUserContext, TestCurrentUser>();
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddScoped<IUserLookupService>(_ => new TestUserNames(new Dictionary<Guid, string>()));
        services.AddApplication();

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.EnsureCreated();
        _choices = TestCitationChoices.Seed(db, _jurisdictionId, _agencyId);
    }

    [Fact]
    public async Task Issue_BareCitation_IsRefused_AndListsEverythingMissing()
    {
        var citationId = await CreateCitationAsync();

        var ex = await Assert.ThrowsAsync<CitationNotReadyToIssueException>(() => Send(new IssueCitationCommand(citationId)));

        var codes = ex.Problems.Select(p => p.Code).ToList();
        Assert.Contains(CitationIssueRequirements.DefendantName, codes);
        Assert.Contains(CitationIssueRequirements.DefendantAddress, codes);
        Assert.Contains(CitationIssueRequirements.ViolationStatute, codes);
        Assert.Contains(CitationIssueRequirements.OffenseLocation, codes);
        Assert.Contains(CitationIssueRequirements.Officer, codes);
        Assert.Contains(CitationIssueRequirements.Court, codes);
        Assert.Contains(CitationIssueRequirements.CourtAddress, codes);
        Assert.Contains(CitationIssueRequirements.AppearanceDateTime, codes);
        Assert.DoesNotContain(CitationIssueRequirements.Offense, codes); // the description states it
        Assert.False(await IsIssuedAsync(citationId));
    }

    [Fact]
    public async Task Issue_CompleteCitation_IsIssued_AndTheQueryAgrees()
    {
        var citationId = await CreateCitationAsync();
        await Send(Versioned(CompleteSave(citationId)));

        Assert.Empty((await Send(new GetCitationIssueProblemsQuery(citationId)))!);

        await Send(new IssueCitationCommand(citationId));

        Assert.True(await IsIssuedAsync(citationId));
    }

    [Fact]
    public async Task Query_MatchesWhatIssueRefuses()
    {
        var citationId = await CreateCitationAsync();
        await Send(Versioned(CompleteSave(citationId) with { CourtId = null }));

        var problems = await Send(new GetCitationIssueProblemsQuery(citationId));
        var ex = await Assert.ThrowsAsync<CitationNotReadyToIssueException>(() => Send(new IssueCitationCommand(citationId)));

        Assert.Equal(CitationIssueRequirements.Court, Assert.Single(problems!).Code);
        Assert.Equal(problems!.Select(p => p.Code), ex.Problems.Select(p => p.Code));
    }

    [Fact]
    public async Task AgencySetting_None_DropsTheStatuteRequirement_ButNotTheLegalMinimum()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationIssueRequiredFields, CitationIssueRequirements.None));
        var citationId = await CreateCitationAsync();
        var save = CompleteSave(citationId);
        await Send(Versioned(save with { OffenseDetails = save.OffenseDetails! with { ViolationSourceTypeId = null, ViolationSection = null }, OfficerProfile = null }));

        var problems = await Send(new GetCitationIssueProblemsQuery(citationId));

        Assert.Equal(CitationIssueRequirements.Officer, Assert.Single(problems!).Code);
    }

    [Fact]
    public async Task AgencySetting_CanRequireMore()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationIssueRequiredFields, "ViolationStatute,OfficerIdentifier,VehiclePlate"));
        var citationId = await CreateCitationAsync();
        await Send(Versioned(CompleteSave(citationId)));

        var ex = await Assert.ThrowsAsync<CitationNotReadyToIssueException>(() => Send(new IssueCitationCommand(citationId)));

        Assert.Equal(CitationIssueRequirements.VehiclePlate, Assert.Single(ex.Problems).Code);
    }

    [Theory]
    [InlineData("TX")]
    [InlineData("CO")]
    public async Task AgencySetting_RaceOrEthnicity_NeedsTheStatesCategory_OrAStatedOneElsewhere(string state)
    {
        // The readiness projection (CitationIssueReadiness.FactsRows) reads the codes in the database, as
        // CitationRaceOrEthnicity.GivesCategory (Texas, whose citation prints one of five categories) or IsStated (a state
        // with no combined list) does in memory: held to it for every pair below.
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, state));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationIssueRequiredFields, "ViolationStatute,OfficerIdentifier,DefendantRaceOrEthnicity"));
        var texas = StateProfile.FromConfigValue(state).HasCitationRaceOrEthnicityList;
        Assert.Equal(state == "TX", texas);
        var races = new (string Code, string Label)[] { ("W", "White"), ("A", "Asian"), ("U", "Unknown"), ("O", "Other (agency's own)") };
        var ethnicities = new (string Code, string Label)[] { ("H", "Hispanic or Latino"), ("N", "Not Hispanic or Latino"), ("U", "Unknown") };
        var raceIds = new Dictionary<string, Guid>();
        var ethnicityIds = new Dictionary<string, Guid>();
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var order = 0;
            foreach (var (code, label) in races)
            {
                var item = new PicklistItem(_jurisdictionId, _agencyId, PicklistTypes.Race, code, label, sortOrder: ++order);
                db.PicklistItems.Add(item);
                raceIds[code] = item.Id;
            }
            foreach (var (code, label) in ethnicities)
            {
                var item = new PicklistItem(_jurisdictionId, _agencyId, PicklistTypes.Ethnicity, code, label, sortOrder: ++order);
                db.PicklistItems.Add(item);
                ethnicityIds[code] = item.Id;
            }
            await db.SaveChangesAsync();
        }

        var citationId = await CreateCitationAsync();
        var save = CompleteSave(citationId);
        async Task<List<string>> ProblemsWith(Guid? race, Guid? ethnicity)
        {
            await Send(Versioned(save with { AtTimeOfName = save.AtTimeOfName! with { RaceId = race, EthnicityId = ethnicity } }));
            return (await Send(new GetCitationIssueProblemsQuery(citationId)))!.Select(p => p.Code).ToList();
        }

        string?[] raceCodes = [null, .. races.Select(r => r.Code)];
        string?[] ethnicityCodes = [null, .. ethnicities.Select(e => e.Code)];
        var met = 0;
        foreach (var race in raceCodes)
        foreach (var ethnicity in ethnicityCodes)
        {
            var problems = await ProblemsWith(race is null ? null : raceIds[race], ethnicity is null ? null : ethnicityIds[ethnicity]);
            var meets = texas ? CitationRaceOrEthnicity.GivesCategory(race, ethnicity) : CitationRaceOrEthnicity.IsStated(race, ethnicity);
            var expected = meets ? [] : new List<string> { CitationIssueRequirements.DefendantRaceOrEthnicity };
            Assert.True(expected.SequenceEqual(problems), $"race {race ?? "none"}, ethnicity {ethnicity ?? "none"}: {string.Join(", ", problems)}");
            met += expected.Count == 0 ? 1 : 0;
        }
        // Texas: W and A with any ethnicity (8), and H with no race, U or O (3). Elsewhere: W, A and O with any ethnicity
        // (12), and H or N with no race or U (4).
        Assert.Equal(texas ? 11 : 16, met);

        await ProblemsWith(raceIds["W"], null);
        await Send(new IssueCitationCommand(citationId));
        Assert.True(await IsIssuedAsync(citationId));
    }

    [Fact]
    public async Task AppearanceSoonerThanTheAgencyMinimum_IsRefused()
    {
        var citationId = await CreateCitationAsync();
        var save = CompleteSave(citationId);
        await Send(Versioned(save with { OffenseDetails = save.OffenseDetails! with { CourtAppearanceDateTime = IssuedAt.Date.AddDays(5).AddHours(9) } }));

        var ex = await Assert.ThrowsAsync<CitationNotReadyToIssueException>(() => Send(new IssueCitationCommand(citationId)));
        Assert.Equal(CitationIssueRequirements.AppearanceTooSoon, Assert.Single(ex.Problems).Code);

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationMinimumDaysToAppearance, "30"));
        await Send(Versioned(save with { OffenseDetails = save.OffenseDetails! with { CourtAppearanceDateTime = IssuedAt.Date.AddDays(21).AddHours(9) } }));
        ex = await Assert.ThrowsAsync<CitationNotReadyToIssueException>(() => Send(new IssueCitationCommand(citationId)));
        Assert.Contains("30 days", Assert.Single(ex.Problems).Message);

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationMinimumDaysToAppearance, "14"));
        await Send(new IssueCitationCommand(citationId));
        Assert.True(await IsIssuedAsync(citationId));
    }

    [Fact]
    public async Task DefendantDemandedAnEarlierHearing_LetsTheCitationIssueWithASoonerAppearance()
    {
        var citationId = await CreateCitationAsync();
        var save = CompleteSave(citationId);
        var soon = save.OffenseDetails! with { CourtAppearanceDateTime = IssuedAt.Date.AddDays(3).AddHours(9) };
        await Send(Versioned(save with { OffenseDetails = soon }));

        var ex = await Assert.ThrowsAsync<CitationNotReadyToIssueException>(() => Send(new IssueCitationCommand(citationId)));
        Assert.Equal(CitationIssueRequirements.AppearanceTooSoon, Assert.Single(ex.Problems).Code);

        await Send(Versioned(save with { OffenseDetails = soon with { DefendantDemandedEarlierHearing = true } }));
        Assert.Empty((await Send(new GetCitationIssueProblemsQuery(citationId)))!);
        await Send(new IssueCitationCommand(citationId));

        Assert.True(await IsIssuedAsync(citationId));
        Assert.Empty((await Send(new GetCitationIssueWarningsQuery(citationId)))!);
        var stored = await Send(new GetCitationByIdQuery(citationId));
        Assert.True(stored!.OffenseDetails!.DefendantDemandedEarlierHearing);
    }

    [Fact]
    public async Task OutsideTexas_TheDemandDoesNotLiftTheAgencysMinimum()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationMinimumDaysToAppearance, "14"));
        var citationId = await CreateCitationAsync();
        var save = CompleteSave(citationId);
        await Send(Versioned(save with
        {
            OffenseDetails = save.OffenseDetails! with
            {
                CourtAppearanceDateTime = IssuedAt.Date.AddDays(3).AddHours(9),
                DefendantDemandedEarlierHearing = true,
            },
        }));

        var ex = await Assert.ThrowsAsync<CitationNotReadyToIssueException>(() => Send(new IssueCitationCommand(citationId)));
        Assert.Equal(CitationIssueRequirements.AppearanceTooSoon, Assert.Single(ex.Problems).Code);
        Assert.False(await IsIssuedAsync(citationId));

        // The server does not keep a demand its state's law gives no effect, so a later change of state cannot revive it.
        var stored = await Send(new GetCitationByIdQuery(citationId));
        Assert.False(stored!.OffenseDetails!.DefendantDemandedEarlierHearing);
    }

    [Fact]
    public async Task IssuedCitationUnderTheFloor_IsWarned_UntilTheDemandIsRecorded()
    {
        // Issued before the floor was enforced: the appearance is 3 days out, written straight to the row.
        var citationId = await CreateCitationAsync();
        await Send(Versioned(CompleteSave(citationId)));
        await Send(new IssueCitationCommand(citationId));
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.CitationOffenseDetails.Where(o => o.CitationId == citationId)
                .ExecuteUpdateAsync(u => u.SetProperty(o => o.CourtAppearanceDateTime, IssuedAt.Date.AddDays(3).AddHours(9)));
        }

        var warning = Assert.Single(await Send(new GetCitationIssueWarningsQuery(citationId)) ?? []);
        Assert.Equal(CitationIssueRequirements.AppearanceUnderStateFloor, warning.Code);
        Assert.Contains("record it on the citation", warning.Message);

        // Issued, so each save is a correction, which says why (the CitationCorrectionReason setting's default).
        var save = CompleteSave(citationId) with { CorrectionReason = "Defendant demanded an earlier hearing" };
        await Send(Versioned(save with
        {
            OffenseDetails = save.OffenseDetails! with
            {
                CourtAppearanceDateTime = IssuedAt.Date.AddDays(3).AddHours(9),
                DefendantDemandedEarlierHearing = true,
            },
        }));

        Assert.Empty(await Send(new GetCitationIssueWarningsQuery(citationId)) ?? []);
        Assert.True(await IsIssuedAsync(citationId));

        // Unticked again, the warning comes back.
        await Send(Versioned(save with
        {
            OffenseDetails = save.OffenseDetails! with { CourtAppearanceDateTime = IssuedAt.Date.AddDays(3).AddHours(9) },
        }));
        Assert.Equal(CitationIssueRequirements.AppearanceUnderStateFloor, Assert.Single(await Send(new GetCitationIssueWarningsQuery(citationId)) ?? []).Code);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("9")]
    public async Task MinimumDaysBelowTheTenDayTrafficFloor_IsRefused(string value)
    {
        var ex = await Assert.ThrowsAsync<FluentValidation.ValidationException>(
            () => Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationMinimumDaysToAppearance, value)));
        Assert.Contains("543.006", ex.Message);
    }

    [Fact]
    public async Task OutsideTexas_TheTenDayFloorDoesNotApply()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationMinimumDaysToAppearance, "3"));

        var citationId = await CreateCitationAsync();
        var save = CompleteSave(citationId);
        await Send(Versioned(save with { OffenseDetails = save.OffenseDetails! with { CourtAppearanceDateTime = IssuedAt.Date.AddDays(5).AddHours(9) } }));

        await Send(new IssueCitationCommand(citationId));
        Assert.True(await IsIssuedAsync(citationId));
    }

    [Fact]
    public async Task StoredMinimumDaysBelowTheFloor_StillRequiresTenDays()
    {
        // A value saved before the validator enforced the floor.
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.AgencyConfigurations.Add(new Modules.Records.Domain.Entities.AgencyConfiguration(
                _jurisdictionId, _agencyId, ConfigurationKeys.CitationMinimumDaysToAppearance, "0"));
            await db.SaveChangesAsync();
        }

        var citationId = await CreateCitationAsync();
        var save = CompleteSave(citationId);
        await Send(Versioned(save with { OffenseDetails = save.OffenseDetails! with { CourtAppearanceDateTime = IssuedAt.Date.AddDays(2).AddHours(9) } }));

        var ex = await Assert.ThrowsAsync<CitationNotReadyToIssueException>(() => Send(new IssueCitationCommand(citationId)));
        var problem = Assert.Single(ex.Problems);
        Assert.Equal(CitationIssueRequirements.AppearanceTooSoon, problem.Code);
        Assert.Contains("10 days", problem.Message);
    }

    [Fact]
    public async Task IssuedCitation_IsNotRecheckedAgainstSettingsTightenedAfterIssue()
    {
        var issuedId = await CreateCitationAsync();
        await Send(Versioned(CompleteSave(issuedId)));
        await Send(new IssueCitationCommand(issuedId));
        var draftId = await CreateCitationAsync();
        await Send(Versioned(CompleteSave(draftId) with { CitationNum = "CT-2026-000007" }));

        // Tighten both settings after the citation was handed to the defendant (its appearance is 21 days out).
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationIssueRequiredFields, "ViolationStatute,OfficerIdentifier,VehiclePlate,DefendantSignature"));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationMinimumDaysToAppearance, "30"));

        Assert.Empty((await Send(new GetCitationIssueProblemsQuery(issuedId)))!);

        // A draft with the same content is held to the new settings.
        var draftCodes = (await Send(new GetCitationIssueProblemsQuery(draftId)))!.Select(p => p.Code).ToList();
        Assert.Contains(CitationIssueRequirements.VehiclePlate, draftCodes);
        Assert.Contains(CitationIssueRequirements.DefendantSignature, draftCodes);
        Assert.Contains(CitationIssueRequirements.AppearanceTooSoon, draftCodes);
    }

    [Fact]
    public async Task IssuedCitation_StillReportsAMissingLegalElement()
    {
        var citationId = await CreateCitationAsync();
        await Send(Versioned(CompleteSave(citationId)));
        await Send(new IssueCitationCommand(citationId));

        // Simulates a citation issued before the rule existed: the court is gone from the record.
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Citations.IgnoreQueryFilters().Where(c => c.Id == citationId)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.CourtId, (Guid?)null));
        }

        var problem = Assert.Single((await Send(new GetCitationIssueProblemsQuery(citationId)))!);
        Assert.Equal(CitationIssueRequirements.Court, problem.Code);
    }

    [Theory]
    [InlineData(ConfigurationKeys.CitationIssueRequiredFields, "ShoeSize")]
    [InlineData(ConfigurationKeys.CitationIssueRequiredFields, "")]
    [InlineData(ConfigurationKeys.CitationMinimumDaysToAppearance, "61")]
    [InlineData(ConfigurationKeys.CitationMinimumDaysToAppearance, "-1")]
    [InlineData(ConfigurationKeys.CitationMinimumDaysToAppearance, "ten")]
    public async Task InvalidSettings_AreRefused(string key, string value)
    {
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new SetAgencyConfigurationCommand(key, value)));
    }

    private SaveCitationPageCommand CompleteSave(Guid citationId) => new(
        CitationId: citationId,
        DefendantNameId: null,
        Description: "Open container of alcohol in a vehicle",
        IssueDate: IssuedAt,
        CourtId: _choices.CourtId,
        CitationNum: "CT-2026-000006",
        LocationId: _choices.LocationId,
        AtTimeOfName: new NameSnapshotInput(
            NameTypes.Person, "Doyle", "Kevin",
            PrimaryAddress: new NameSnapshotAddressDto(null, null, "930 E 15th St #118, Plano, TX 75074")),
        OfficerProfile: new CitationOfficerProfileInput(null, null, "M. Chen", "Police Officer", "231", "2B21"),
        OffenseDetails: new CitationOffenseDetailsInput(
            ViolationSourceTypeId: _choices.ViolationSourceTypeId,
            ViolationSection: "PC 49.031",
            CourtAppearanceDateTime: IssuedAt.Date.AddDays(21).AddHours(9),
            CourtAppearanceLocationId: _choices.CourtLocationId));

    private async Task<Guid> CreateCitationAsync()
    {
        var recordNumber = await Send(new CreateCitationCommand("Open container of alcohol in a vehicle", IssuedAt, []));
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var id = await db.Citations.Where(c => c.RecordNumber == recordNumber).Select(c => c.Id).SingleAsync();

        // Issuing, and correcting an issued citation, need its lock, as on the page (1.25 slice C).
        await Send(new AcquireCitationLockCommand(id));
        return id;
    }

    private async Task<bool> IsIssuedAsync(Guid citationId)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Citations.Where(c => c.Id == citationId).Select(c => c.IsIssued).SingleAsync();
    }

    /// <summary>The save at its record's present version (<see cref="TestRecordVersions"/>).</summary>
    private T Versioned<T>(T command) where T : class => TestRecordVersions.Current(_provider, command);

    private async Task<T> Send<T>(IRequest<T> request)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    private async Task Send(IRequest request)
    {
        using var scope = _provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private sealed class FixedTenant(Guid jurisdiction, Guid agency, Guid user) : ITenantProvider
    {
        public Guid GetAgencyId() => agency;
        public Guid GetJurisdictionId() => jurisdiction;
        public Guid GetUserId() => user;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }
}
