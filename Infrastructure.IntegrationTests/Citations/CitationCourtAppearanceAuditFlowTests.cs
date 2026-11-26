using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Citations;

/// <summary>
/// #219 (roadmap 1.4) end to end against in-memory SQLite: a change to a citation's court appearance time or to the
/// defendant's demand for an earlier hearing is written to the audit trail with both values, even when nothing else
/// on the citation changed in that save, and a save that changes neither writes no such row.
/// </summary>
public sealed class CitationCourtAppearanceAuditFlowTests : IDisposable
{
    private static readonly DateTime IssuedAt = DateTime.UtcNow.Date.AddDays(-1).AddHours(14);
    private static readonly DateTime FirstAppearance = IssuedAt.Date.AddDays(21).AddHours(9);
    private static readonly DateTime SecondAppearance = IssuedAt.Date.AddDays(28).AddHours(13).AddMinutes(30);

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _courtId = Guid.NewGuid();
    private readonly Guid _locationId = Guid.NewGuid();
    private readonly Guid _violationSourceTypeId = Guid.NewGuid();
    private readonly Guid _courtLocationId = Guid.NewGuid();

    public CitationCourtAppearanceAuditFlowTests()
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

    [Fact]
    public async Task ChangingOnlyTheCourtAppearance_IsAudited_WithBothTimes()
    {
        var citationId = await CreateCitationAsync();
        await Send(Save(citationId, FirstAppearance));

        await Send(Save(citationId, SecondAppearance));

        var rows = await AppearanceRowsAsync(citationId);
        Assert.Equal(2, rows.Count);
        Assert.Equal($"Court appearance set to {Format(FirstAppearance)}.", rows[0].Message);

        var changed = rows[1];
        Assert.Equal($"Court appearance changed from {Format(FirstAppearance)} to {Format(SecondAppearance)}.", changed.Message);
        Assert.Equal("Citation", changed.RecordType);
        Assert.Equal(_userId, changed.UserId);
        Assert.Equal(_agencyId, changed.AgencyId);
        Assert.Equal(_jurisdictionId, changed.JurisdictionId);
    }

    [Fact]
    public async Task SavingTheSameAppearanceAgain_WritesNoAppearanceRow()
    {
        var citationId = await CreateCitationAsync();
        await Send(Save(citationId, FirstAppearance));

        await Send(Save(citationId, FirstAppearance));

        Assert.Single(await AppearanceRowsAsync(citationId));
    }

    [Fact]
    public async Task TheDemandForAnEarlierHearing_IsAudited_WhenMadeAndWithdrawn()
    {
        // The agency's state defaults to Texas, whose law lets the demand lift the minimum days, so it is kept.
        var citationId = await CreateCitationAsync();
        await Send(Save(citationId, FirstAppearance));

        await Send(Save(citationId, FirstAppearance, demandedEarlierHearing: true));
        await Send(Save(citationId, FirstAppearance, demandedEarlierHearing: false));

        var rows = await AppearanceRowsAsync(citationId);
        Assert.Equal(3, rows.Count);
        Assert.Equal("Defendant demanded an earlier hearing (minimum days to appearance waived).", rows[1].Message);
        Assert.Equal("Defendant's demand for an earlier hearing no longer recorded (minimum days to appearance apply).", rows[2].Message);
    }

    [Fact]
    public async Task ClearingTheOffenseDetails_IsAudited_AsTheAppearanceRemoved()
    {
        var citationId = await CreateCitationAsync();
        await Send(Save(citationId, FirstAppearance));

        await Send(Save(citationId, FirstAppearance) with { OffenseDetails = null });

        var rows = await AppearanceRowsAsync(citationId);
        Assert.Equal(2, rows.Count);
        Assert.Equal($"Court appearance removed (was {Format(FirstAppearance)}).", rows[1].Message);
    }

    [Fact]
    public async Task TheEvent_IsSaved_WhenNothingElseOnTheCitationChanged()
    {
        // The save page always updates the citation too, so this saves the event by itself: raising it moves the
        // citation's mapped Version, which is what gets an otherwise unchanged citation and its event saved.
        var citationId = await CreateCitationAsync();

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var citation = await db.Citations.SingleAsync(c => c.Id == citationId);
            citation.RecordCourtAppearanceChange(null, FirstAppearance, false, false);
            await db.SaveChangesAsync();
        }

        var row = Assert.Single(await AppearanceRowsAsync(citationId));
        Assert.Equal($"Court appearance set to {Format(FirstAppearance)}.", row.Message);
    }

    private SaveCitationPageCommand Save(Guid citationId, DateTime appearance, bool demandedEarlierHearing = false) => new(
        CitationId: citationId,
        DefendantNameId: null,
        Description: "Open container of alcohol in a vehicle",
        IssueDate: IssuedAt,
        CourtId: _courtId,
        CitationNum: "CT-2026-000219",
        LocationId: _locationId,
        AtTimeOfName: new NameSnapshotInput(NameTypes.Person, "Doyle", "Kevin"),
        OfficerProfile: new CitationOfficerProfileInput(null, null, "M. Chen", "Police Officer", "231", "2B21"),
        OffenseDetails: new CitationOffenseDetailsInput(
            ViolationSourceTypeId: _violationSourceTypeId,
            ViolationSection: "PC 49.031",
            CourtAppearanceDateTime: appearance,
            CourtAppearanceLocationId: _courtLocationId,
            DefendantDemandedEarlierHearing: demandedEarlierHearing));

    private static string Format(DateTime wallClock) =>
        wallClock.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    private async Task<List<AuditLogReadModel>> AppearanceRowsAsync(Guid citationId)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.AuditLogReadModels.AsNoTracking()
            .Where(a => a.AggregateId == citationId && a.ActionType == "CourtAppearanceChanged")
            .OrderBy(a => a.AggregateVersion)
            .ToListAsync();
    }

    private async Task<Guid> CreateCitationAsync()
    {
        var recordNumber = await Send(new CreateCitationCommand("Open container of alcohol in a vehicle", IssuedAt, []));
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Citations.Where(c => c.RecordNumber == recordNumber).Select(c => c.Id).SingleAsync();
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
