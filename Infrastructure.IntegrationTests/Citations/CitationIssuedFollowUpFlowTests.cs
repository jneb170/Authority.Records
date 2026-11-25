using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Commands.IssueCitation;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Queries.GetCitationIssueWarnings;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Citations;

/// <summary>
/// Follow-ups to issue #124 for citations that were already issued (owner's answers on #196): an
/// appearance under the state's 10-day floor is a warning on the record, not a block, and an issued
/// citation that lacks what a citation must carry stays Issued.
/// </summary>
public sealed class CitationIssuedFollowUpFlowTests : IDisposable
{
    private static readonly DateTime IssuedAt = DateTime.UtcNow.Date.AddDays(-1).AddHours(14);

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();

    public CitationIssuedFollowUpFlowTests()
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
        services.AddApplication();

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    // ---- Under-floor warning ----------------------------------------------------------------

    [Fact]
    public async Task IssuedCitation_WithAnAppearanceUnderTheFloor_IsWarned_NotInvalid()
    {
        var citationId = await IssueCompleteAsync();
        await SetAppearanceAsync(citationId, IssuedAt.Date.AddDays(6).AddHours(9)); // issued before the floor existed

        var warning = Assert.Single((await Send(new GetCitationIssueWarningsQuery(citationId)))!);

        Assert.Equal(CitationIssueRequirements.AppearanceUnderStateFloor, warning.Code);
        Assert.Contains("6 days", warning.Message);
        Assert.Empty((await Send(new Modules.Records.Application.Citations.Queries.GetCitationIssueProblems.GetCitationIssueProblemsQuery(citationId)))!);
        Assert.True(await IsIssuedAsync(citationId));
    }

    [Fact]
    public async Task IssuedCitation_AtOrPastTheFloor_HasNoWarning()
    {
        var citationId = await IssueCompleteAsync();

        Assert.Empty((await Send(new GetCitationIssueWarningsQuery(citationId)))!);

        await SetAppearanceAsync(citationId, IssuedAt.Date.AddDays(10).AddHours(9));
        Assert.Empty((await Send(new GetCitationIssueWarningsQuery(citationId)))!);
    }

    [Fact]
    public async Task PendingCitation_GetsNoWarning_BecauseIssuingRefusesTheSameDate()
    {
        var citationId = await CreateCitationAsync();
        var save = CompleteSave(citationId);
        await Send(save with { OffenseDetails = save.OffenseDetails! with { CourtAppearanceDateTime = IssuedAt.Date.AddDays(6).AddHours(9) } });

        Assert.Empty((await Send(new GetCitationIssueWarningsQuery(citationId)))!);
    }

    [Fact]
    public async Task OutsideTexas_AnIssuedCitationHasNoFloorWarning()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        var citationId = await IssueCompleteAsync();
        await SetAppearanceAsync(citationId, IssuedAt.Date.AddDays(3).AddHours(9));

        Assert.Empty((await Send(new GetCitationIssueWarningsQuery(citationId)))!);
    }

    [Fact]
    public async Task Warnings_ForAnotherAgencysCitation_AreNull()
    {
        Assert.Null(await Send(new GetCitationIssueWarningsQuery(Guid.NewGuid())));
    }

    // ---- Helpers ------------------------------------------------------------------------------

    private SaveCitationPageCommand CompleteSave(Guid citationId) => new(
        CitationId: citationId,
        DefendantNameId: null,
        Description: "Open container of alcohol in a vehicle",
        IssueDate: IssuedAt,
        CourtId: Guid.NewGuid(),
        CitationNum: "CT-2026-000006",
        LocationId: Guid.NewGuid(),
        AtTimeOfName: new NameSnapshotInput(
            NameTypes.Person, "Doyle", "Kevin",
            PrimaryAddress: new NameSnapshotAddressDto(null, null, "930 E 15th St #118, Plano, TX 75074")),
        OfficerProfile: new CitationOfficerProfileInput(null, null, "M. Chen", "Police Officer", "231", "2B21"),
        OffenseDetails: new CitationOffenseDetailsInput(
            ViolationSourceTypeId: Guid.NewGuid(),
            ViolationSection: "PC 49.031",
            CourtAppearanceDateTime: IssuedAt.Date.AddDays(21).AddHours(9),
            CourtAppearanceLocationId: Guid.NewGuid()));

    private async Task<Guid> IssueCompleteAsync()
    {
        var citationId = await CreateCitationAsync();
        await Send(CompleteSave(citationId));
        await Send(new IssueCitationCommand(citationId));
        return citationId;
    }

    private async Task SetAppearanceAsync(Guid citationId, DateTime appearance)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.CitationOffenseDetails.IgnoreQueryFilters().Where(o => o.CitationId == citationId)
            .ExecuteUpdateAsync(u => u.SetProperty(o => o.CourtAppearanceDateTime, (DateTime?)appearance));
    }

    private async Task<Guid> CreateCitationAsync()
    {
        var recordNumber = await Send(new CreateCitationCommand("Open container of alcohol in a vehicle", IssuedAt, []));
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Citations.Where(c => c.RecordNumber == recordNumber).Select(c => c.Id).SingleAsync();
    }

    private async Task<bool> IsIssuedAsync(Guid citationId)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Citations.Where(c => c.Id == citationId).Select(c => c.IsIssued).SingleAsync();
    }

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
